using System.Text;
using Honest.AppRouter.Core.Models;
using Honest.AppRouter.Core.Net;
using Honest.AppRouter.Core.Services;
using Honest.AppRouter.Infrastructure;
using Honest.AppRouter.Network;

namespace Honest.AppRouter.Security;

/// <summary>Статус отдельной проверки.</summary>
public enum CheckStatus
{
    Pass,
    Warn,
    Fail,
    NotTested,
    Blocked
}

/// <summary>Одна диагностическая проверка.</summary>
public sealed class DiagnosticCheck
{
    public string Category { get; init; } = "SYSTEM";

    public string Name { get; init; } = string.Empty;

    public CheckStatus Status { get; set; } = CheckStatus.NotTested;

    public string Detail { get; set; } = string.Empty;

    public string Hint { get; set; } = string.Empty;

    public string StatusLabel => Status switch
    {
        CheckStatus.Pass => "PASS",
        CheckStatus.Warn => "WARN",
        CheckStatus.Fail => "FAIL",
        CheckStatus.Blocked => "BLOCKED",
        _ => "NOT TESTED"
    };

    /// <summary>Тон для бейджа в интерфейсе.</summary>
    public string Tone => Status switch
    {
        CheckStatus.Pass => "success",
        CheckStatus.Warn => "warning",
        CheckStatus.Fail => "error",
        CheckStatus.Blocked => "warning",
        _ => "neutral"
    };
}

/// <summary>Диагностический отчёт с автоматической очисткой секретов.</summary>
public sealed class DiagnosticReport
{
    public DateTime CreatedLocal { get; } = DateTime.Now;

    public TimeSpan Duration { get; set; }

    public List<DiagnosticCheck> Checks { get; } = new();

    public int PassCount => Checks.Count(c => c.Status == CheckStatus.Pass);

    public int WarnCount => Checks.Count(c => c.Status == CheckStatus.Warn);

    public int FailCount => Checks.Count(c => c.Status is CheckStatus.Fail);

    public int BlockedCount => Checks.Count(c => c.Status is CheckStatus.Blocked or CheckStatus.NotTested);

    public string ToMarkdown(Func<string, string>? scrub = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# HONEST AppRouter — диагностический отчёт");
        sb.AppendLine();
        sb.AppendLine($"- Создан: {CreatedLocal:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"- Длительность проверки: {Duration.TotalSeconds:0.0} с");
        sb.AppendLine($"- PASS: {PassCount} · WARN: {WarnCount} · FAIL: {FailCount} · BLOCKED/NOT TESTED: {BlockedCount}");
        sb.AppendLine();
        sb.AppendLine("| Категория | Проверка | Статус | Детали |");
        sb.AppendLine("|---|---|---|---|");

        foreach (var check in Checks)
        {
            var detail = scrub != null ? scrub(check.Detail) : check.Detail;
            sb.AppendLine($"| {check.Category} | {check.Name} | {check.StatusLabel} | {detail.Replace("|", "\\|")} |");
        }

        var hints = Checks.Where(c => c.Status is CheckStatus.Fail or CheckStatus.Blocked && !string.IsNullOrWhiteSpace(c.Hint)).ToList();
        if (hints.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("## Что делать");
            foreach (var check in hints)
            {
                sb.AppendLine($"- **{check.Name}**: {check.Hint}");
            }
        }

        return sb.ToString();
    }
}

/// <summary>Входные данные для диагностики.</summary>
public sealed class DiagnosticContext
{
    public AppSettings Settings { get; init; } = new();

    public List<VlessProfile> Profiles { get; init; } = new();

    public List<LocalProxy> Proxies { get; init; } = new();

    public string? XrayPath { get; init; }

    public string? ProxyBridgeCli { get; init; }

    public string? ConfigJson { get; init; }

    public bool CoreRunning { get; init; }

    public bool RoutingRunning { get; init; }
}

/// <summary>Набор проверок страницы «Диагностика».</summary>
public sealed class DiagnosticsRunner
{
    private readonly ILogService _log;
    private readonly ExternalIpClient _ipClient;
    private readonly KillSwitchService _killSwitch;

    public DiagnosticsRunner(ILogService log, ExternalIpClient ipClient, KillSwitchService killSwitch)
    {
        _log = log;
        _ipClient = ipClient;
        _killSwitch = killSwitch;
    }

    public async Task<DiagnosticReport> RunAsync(DiagnosticContext context, CancellationToken cancellationToken = default)
    {
        var report = new DiagnosticReport();
        var started = DateTime.UtcNow;
        _log.Info(LogCategory.HealthCheck, "Запущена диагностика системы.");

        // --- 1. Права и окружение ---
        var elevated = SecurityEnvironment.IsElevatedNow();
        report.Checks.Add(new DiagnosticCheck
        {
            Category = "SECURITY",
            Name = "Права администратора",
            Status = elevated ? CheckStatus.Pass : CheckStatus.Warn,
            Detail = elevated ? "Процесс запущен с повышенными правами." : "Обычные права пользователя.",
            Hint = elevated
                ? string.Empty
                : "Перехват трафика (WinDivert) и Kill Switch требуют администратора. GUI может работать без них."
        });

        report.Checks.Add(new DiagnosticCheck
        {
            Category = "SYSTEM",
            Name = "Операционная система",
            Status = Environment.Is64BitOperatingSystem ? CheckStatus.Pass : CheckStatus.Fail,
            Detail = $"{Environment.OSVersion.VersionString}, x64: {Environment.Is64BitOperatingSystem}, .NET {Environment.Version}"
        });

        // --- 2. Xray-core ---
        if (context.XrayPath == null || !File.Exists(context.XrayPath))
        {
            report.Checks.Add(new DiagnosticCheck
            {
                Category = "XRAY",
                Name = "Xray-core",
                Status = CheckStatus.Fail,
                Detail = "Исполняемый файл не найден.",
                Hint = "Поместите xray.exe в vendor/xray или укажите путь в Настройках."
            });
        }
        else
        {
            var version = await XrayLocatorSafeVersionAsync(context.XrayPath, cancellationToken).ConfigureAwait(false);
            report.Checks.Add(new DiagnosticCheck
            {
                Category = "XRAY",
                Name = "Xray-core",
                Status = string.IsNullOrWhiteSpace(version) ? CheckStatus.Warn : CheckStatus.Pass,
                Detail = $"{context.XrayPath} · версия: {version ?? "не определена"}"
            });
        }

        // --- 3. Конфигурация Xray ---
        if (context.ConfigJson == null)
        {
            report.Checks.Add(new DiagnosticCheck
            {
                Category = "XRAY",
                Name = "Конфигурация Xray",
                Status = CheckStatus.NotTested,
                Detail = "Конфигурация ещё не сгенерирована.",
                Hint = "Добавьте профиль и локальный прокси."
            });
        }
        else if (context.XrayPath != null)
        {
            var temp = Path.Combine(AppPaths.RuntimeDirectory, $"diag-{Guid.NewGuid():N}.json");
            try
            {
                Directory.CreateDirectory(AppPaths.RuntimeDirectory);
                await File.WriteAllTextAsync(temp, context.ConfigJson, cancellationToken).ConfigureAwait(false);
                var result = await ProcessRunner
                    .RunAsync(context.XrayPath, new[] { "run", "-test", "-c", temp }, 15000, cancellationToken: cancellationToken)
                    .ConfigureAwait(false);

                report.Checks.Add(new DiagnosticCheck
                {
                    Category = "XRAY",
                    Name = "Конфигурация Xray",
                    Status = result.ExitCode == 0 ? CheckStatus.Pass : CheckStatus.Fail,
                    Detail = result.ExitCode == 0
                        ? "Проверка «xray run -test» пройдена."
                        : Truncate(result.Combined, 400),
                    Hint = result.ExitCode == 0 ? string.Empty : "Проверьте профили и занятость портов."
                });
            }
            finally
            {
                try
                {
                    if (File.Exists(temp)) File.Delete(temp);
                }
                catch
                {
                    // не критично
                }
            }
        }

        // --- 4. ProxyBridge и WinDivert ---
        if (context.ProxyBridgeCli == null || !File.Exists(context.ProxyBridgeCli))
        {
            report.Checks.Add(new DiagnosticCheck
            {
                Category = "PROXYBRIDGE",
                Name = "ProxyBridge CLI",
                Status = CheckStatus.Fail,
                Detail = "ProxyBridge_CLI.exe не найден (C:\\Program Files\\ProxyBridge или vendor/proxybridge).",
                Hint = "Установите ProxyBridge с официальной страницы релизов. Автоматическая установка не выполняется."
            });

            report.Checks.Add(new DiagnosticCheck
            {
                Category = "PROXYBRIDGE",
                Name = "WinDivert",
                Status = CheckStatus.NotTested,
                Detail = "Проверка невозможна без ProxyBridge."
            });
        }
        else
        {
            var hasWinDivert = ProxyBridge.ProxyBridgeLocator.HasWinDivert(context.ProxyBridgeCli);
            var version = await ProxyBridgeVersionSafeAsync(context.ProxyBridgeCli, cancellationToken).ConfigureAwait(false);

            report.Checks.Add(new DiagnosticCheck
            {
                Category = "PROXYBRIDGE",
                Name = "ProxyBridge CLI",
                Status = CheckStatus.Pass,
                Detail = $"{context.ProxyBridgeCli} · версия: {version ?? "не определена"}"
            });

            report.Checks.Add(new DiagnosticCheck
            {
                Category = "PROXYBRIDGE",
                Name = "WinDivert",
                Status = hasWinDivert ? CheckStatus.Pass : CheckStatus.Fail,
                Detail = hasWinDivert
                    ? "WinDivert.dll и драйвер найдены рядом с CLI."
                    : "Файлы WinDivert не найдены рядом с CLI.",
                Hint = hasWinDivert ? string.Empty : "Переустановите ProxyBridge официальным установщиком."
            });

            report.Checks.Add(new DiagnosticCheck
            {
                Category = "PROXYBRIDGE",
                Name = "Права для перехвата",
                Status = elevated ? CheckStatus.Pass : CheckStatus.Blocked,
                Detail = elevated
                    ? "Готово к запуску перехвата."
                    : "Перехват не запускался: требуются права администратора.",
                Hint = elevated ? string.Empty : "Запустите HONEST AppRouter от имени администратора."
            });
        }

        // --- 5. Локальные прокси ---
        if (context.Proxies.Count == 0)
        {
            report.Checks.Add(new DiagnosticCheck
            {
                Category = "ROUTING",
                Name = "Локальные прокси",
                Status = CheckStatus.NotTested,
                Detail = "Прокси не созданы."
            });
        }
        else
        {
            foreach (var proxy in context.Proxies)
            {
                var listening = PortAllocator.IsPortInUse(proxy.Port);
                report.Checks.Add(new DiagnosticCheck
                {
                    Category = "ROUTING",
                    Name = $"Прокси {proxy.SchemeLabel} {proxy.Endpoint}",
                    Status = listening ? CheckStatus.Pass : CheckStatus.Warn,
                    Detail = listening
                        ? "Порт слушается."
                        : "Порт не слушается (ядро остановлено или прокси отключён).",
                    Hint = listening ? string.Empty : "Запустите маршрутизацию."
                });
            }
        }

        // --- 6. Порты ---
        var conflicts = context.Proxies.Where(p => p.IsEnabled && PortAllocator.IsPortInUse(p.Port)).Select(p => p.Port).ToList();
        report.Checks.Add(new DiagnosticCheck
        {
            Category = "ROUTING",
            Name = "Свободные порты",
            Status = CheckStatus.Pass,
            Detail = conflicts.Count == 0
                ? "Конфликтов не обнаружено."
                : $"Порты в работе: {string.Join(", ", conflicts)}"
        });

        // --- 7. DNS / IPv6 ---
        var environment = SecurityEnvironment.Capture(context.ProxyBridgeCli);

        report.Checks.Add(new DiagnosticCheck
        {
            Category = "NETWORK",
            Name = "Системные DNS",
            Status = environment.DnsServers.Count > 0 ? CheckStatus.Pass : CheckStatus.Warn,
            Detail = environment.DnsServers.Count > 0 ? string.Join(", ", environment.DnsServers) : "DNS-серверы не обнаружены."
        });

        report.Checks.Add(new DiagnosticCheck
        {
            Category = "NETWORK",
            Name = "DNS over HTTPS (Windows)",
            Status = environment.DnsOverHttpsEnabled ? CheckStatus.Warn : CheckStatus.Pass,
            Detail = environment.DnsOverHttpsEnabled
                ? "Системный DoH включён: имена резолвятся мимо привычного DNS-пути."
                : "Системный DoH не включён."
        });

        report.Checks.Add(new DiagnosticCheck
        {
            Category = "NETWORK",
            Name = "IPv6",
            Status = environment.Ipv6Enabled ? CheckStatus.Warn : CheckStatus.Pass,
            Detail = environment.Ipv6Enabled
                ? $"IPv6 активен, DNS: {string.Join(", ", environment.Ipv6DnsServers.DefaultIfEmpty("нет"))}. Возможен обход туннеля по IPv6."
                : "IPv6 на активных интерфейсах не обнаружен.",
            Hint = environment.Ipv6Enabled
                ? "Учитывайте: ProxyBridge не проксирует IPv6-назначения. Проверьте утечки отдельно."
                : string.Empty
        });

        // --- 8. Внешний IP ---
        var directIp = await _ipClient.GetDirectAsync(context.Settings.ExternalIpEndpoint, cancellationToken).ConfigureAwait(false);
        report.Checks.Add(new DiagnosticCheck
        {
            Category = "NETWORK",
            Name = "Внешний IP (напрямую)",
            Status = directIp.Success ? CheckStatus.Pass : CheckStatus.Warn,
            Detail = directIp.Success ? $"{directIp.Ip} ({directIp.Elapsed.TotalMilliseconds:0} мс)" : directIp.Error
        });

        // --- 9. Другие VPN/перехватчики ---
        var otherClients = FindOtherVpnClients();
        report.Checks.Add(new DiagnosticCheck
        {
            Category = "ROUTING",
            Name = "Другие VPN-клиенты",
            Status = otherClients.Count == 0 ? CheckStatus.Pass : CheckStatus.Warn,
            Detail = otherClients.Count == 0
                ? "Активных сторонних VPN-клиентов не обнаружено."
                : string.Join(", ", otherClients),
            Hint = otherClients.Count == 0
                ? string.Empty
                : "Два перехватчика одновременно конфликтуют. Приложение не останавливает чужие клиенты."
        });

        // --- 10. Kill Switch ---
        var killSwitchState = _killSwitch.Probe();
        report.Checks.Add(new DiagnosticCheck
        {
            Category = "SECURITY",
            Name = "Kill Switch",
            Status = killSwitchState switch
            {
                KillSwitchState.Ready => CheckStatus.Pass,
                KillSwitchState.Active => CheckStatus.Pass,
                KillSwitchState.RequiresElevation => CheckStatus.Blocked,
                _ => CheckStatus.NotTested
            },
            Detail = _killSwitch.LastMessage,
            Hint = killSwitchState == KillSwitchState.RequiresElevation
                ? "Запустите приложение от администратора, чтобы применять правила брандмауэра."
                : string.Empty
        });

        // --- 11. Хранение секретов ---
        report.Checks.Add(new DiagnosticCheck
        {
            Category = "SECURITY",
            Name = "Защита секретов (DPAPI)",
            Status = environment.DpapiAvailable ? CheckStatus.Pass : CheckStatus.Fail,
            Detail = environment.DpapiAvailable
                ? "Секреты шифруются DPAPI в профиле пользователя."
                : "DPAPI недоступен."
        });

        report.Duration = DateTime.UtcNow - started;
        _log.Info(LogCategory.HealthCheck,
            $"Диагностика завершена за {report.Duration.TotalSeconds:0.0} с: PASS {report.PassCount}, FAIL {report.FailCount}, BLOCKED {report.BlockedCount}.");

        return report;
    }

    private static async Task<string?> XrayLocatorSafeVersionAsync(string path, CancellationToken cancellationToken)
    {
        var result = await ProcessRunner.RunAsync(path, new[] { "version" }, 8000, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        return result.Success
            ? result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim()
            : null;
    }

    private static async Task<string?> ProxyBridgeVersionSafeAsync(string path, CancellationToken cancellationToken)
    {
        var result = await ProcessRunner.RunAsync(path, new[] { "--version" }, 8000, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        return result.Success
            ? result.Combined.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim()
            : null;
    }

    private static List<string> FindOtherVpnClients()
    {
        var names = new[]
        {
            "happ", "happd", "v2ray", "v2rayN", "sing-box", "clash", "clash-verge", "nekoray",
            "hiddify", "proxifier", "warp-svc", "wireguard", "openvpn", "xray"
        };

        var found = new List<string>();

        foreach (var process in System.Diagnostics.Process.GetProcesses())
        {
            try
            {
                var name = process.ProcessName.ToLowerInvariant();

                // Собственный xray AppRouter тоже называется xray — отличаем по пути.
                if (name == "xray")
                {
                    string? path = null;
                    try
                    {
                        path = process.MainModule?.FileName;
                    }
                    catch
                    {
                        // доступ к чужому процессу может быть закрыт
                    }

                    if (path != null &&
                        (path.Contains("AppRouter", StringComparison.OrdinalIgnoreCase) ||
                         path.Contains(@"\honest-approuter\", StringComparison.OrdinalIgnoreCase)))
                    {
                        continue;
                    }

                    found.Add($"xray.exe (PID {process.Id}{(path != null ? ", " + path : string.Empty)})");
                    continue;
                }

                if (names.Contains(name))
                {
                    found.Add($"{process.ProcessName}.exe (PID {process.Id})");
                }
            }
            catch
            {
                // процесс завершился
            }
        }

        return found.Distinct().ToList();
    }

    private static string Truncate(string text, int max) =>
        text.Length <= max ? text : text[..max] + "…";
}
