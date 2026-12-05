using Honest.AppRouter.Core.Models;
using Honest.AppRouter.Core.Services;
using Honest.AppRouter.Infrastructure;

namespace Honest.AppRouter.Security;

/// <summary>Состояние независимого механизма блокировки.</summary>
public enum KillSwitchState
{
    Unsupported,
    RequiresElevation,
    Ready,
    Active,
    Error
}

/// <summary>
/// Kill Switch на правилах Windows Firewall.
///
/// Семантика, на которой основана реализация: блокирующие правила брандмауэра Windows имеют
/// приоритет над разрешающими, поэтому схема «разрешить loopback + запретить всё» невозможна.
/// Вместо неё для каждого защищаемого приложения создаются запрещающие правила на весь IPv4,
/// кроме 127.0.0.0/8, и на весь IPv6. Прокси 127.0.0.1 остаётся доступным, внешние соединения
/// приложения блокируются до восстановления маршрута.
///
/// Требуются права администратора; при их отсутствии механизм честно помечается как недоступный.
/// </summary>
public sealed class KillSwitchService
{
    private const string RulePrefix = "HONEST-AppRouter-KS";

    private readonly ILogService _log;

    public KillSwitchService(ILogService log)
    {
        _log = log;
    }

    public KillSwitchState State { get; private set; } = KillSwitchState.Unsupported;

    public List<string> ProtectedApplications { get; } = new();

    public string LastMessage { get; private set; } = string.Empty;

    /// <summary>Проверка возможности применения без внесения изменений.</summary>
    public KillSwitchState Probe()
    {
        if (!OperatingSystem.IsWindows())
        {
            State = KillSwitchState.Unsupported;
            LastMessage = "Механизм реализован только для Windows.";
            return State;
        }

        if (!SecurityEnvironment.IsElevatedNow())
        {
            State = KillSwitchState.RequiresElevation;
            LastMessage = "Нужны права администратора для правил брандмауэра.";
            return State;
        }

        State = KillSwitchState.Ready;
        LastMessage = "Механизм доступен: правила брандмауэра для выбранных приложений.";
        return State;
    }

    /// <summary>Включает блокировку для указанных процессов (полный путь или имя).</summary>
    public async Task<bool> EngageAsync(IEnumerable<AppRoute> protectedApps, CancellationToken cancellationToken = default)
    {
        Probe();

        if (State != KillSwitchState.Ready)
        {
            _log.Warn(LogCategory.Security, "Kill Switch не включён.", LastMessage);
            return false;
        }

        var created = new List<string>();
        ProtectedApplications.Clear();

        try
        {
            foreach (var app in protectedApps.Where(a => a.IsEnabled && a.Action == RouteAction.Proxy))
            {
                var target = !string.IsNullOrWhiteSpace(app.ExecutablePath) ? app.ExecutablePath : app.ProcessName;
                if (string.IsNullOrWhiteSpace(target))
                {
                    continue;
                }

                var ruleName = $"{RulePrefix}-{app.Id}-v4";
                var ok4 = await AddBlockRuleAsync(ruleName, target, "1.0.0.0-126.255.255.255,128.0.0.0-255.255.255.255", cancellationToken)
                    .ConfigureAwait(false);

                var ruleName6 = $"{RulePrefix}-{app.Id}-v6";
                var ok6 = await AddBlockRuleAsync(ruleName6, target, "::/0", cancellationToken).ConfigureAwait(false);

                if (ok4 || ok6)
                {
                    created.Add(ruleName);
                    if (ok6) created.Add(ruleName6);
                    ProtectedApplications.Add(app.DisplayName);
                }
                else
                {
                    await RollbackAsync(created, cancellationToken).ConfigureAwait(false);
                    State = KillSwitchState.Error;
                    LastMessage = $"Не удалось создать правило для «{app.DisplayName}». Изменения отменены.";
                    _log.Error(LogCategory.Security, LastMessage);
                    return false;
                }
            }

            if (ProtectedApplications.Count == 0)
            {
                State = KillSwitchState.Ready;
                LastMessage = "Нет приложений с маршрутом PROXY — блокировать нечего.";
                return false;
            }

            State = KillSwitchState.Active;
            LastMessage = $"Блокировка активна для {ProtectedApplications.Count} приложений.";
            _log.Info(LogCategory.Security, LastMessage);
            return true;
        }
        catch (Exception ex)
        {
            await RollbackAsync(created, cancellationToken).ConfigureAwait(false);
            State = KillSwitchState.Error;
            LastMessage = ex.Message;
            _log.Error(LogCategory.Security, "Ошибка включения Kill Switch.", ex.Message);
            return false;
        }
    }

    public async Task DisableAsync(IEnumerable<AppRoute> apps, CancellationToken cancellationToken = default)
    {
        foreach (var app in apps)
        {
            foreach (var suffix in new[] { "-v4", "-v6" })
            {
                var name = $"{RulePrefix}-{app.Id}{suffix}";
                await ProcessRunner.RunAsync(
                    "netsh.exe",
                    new[] { "advfirewall", "firewall", "delete", "rule", $"name={name}" },
                    8000,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
            }
        }

        ProtectedApplications.Clear();
        State = KillSwitchState.Ready;
        LastMessage = "Правила блокировки удалены.";
        _log.Info(LogCategory.Security, LastMessage);
    }

    private static async Task<bool> AddBlockRuleAsync(
        string name,
        string program,
        string remoteAddresses,
        CancellationToken cancellationToken)
    {
        // Сначала убираем возможный дубликат правила с тем же именем.
        await ProcessRunner.RunAsync(
            "netsh.exe",
            new[] { "advfirewall", "firewall", "delete", "rule", $"name={name}" },
            6000,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        var result = await ProcessRunner.RunAsync(
            "netsh.exe",
            new[]
            {
                "advfirewall", "firewall", "add", "rule",
                $"name={name}",
                "dir=out",
                "action=block",
                $"program={program}",
                $"remoteip={remoteAddresses}",
                "enable=yes",
                "profile=any"
            },
            10000,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        return result.Success;
    }

    private async Task RollbackAsync(IEnumerable<string> ruleNames, CancellationToken cancellationToken)
    {
        foreach (var name in ruleNames)
        {
            await ProcessRunner.RunAsync(
                "netsh.exe",
                new[] { "advfirewall", "firewall", "delete", "rule", $"name={name}" },
                6000,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }
    }
}
