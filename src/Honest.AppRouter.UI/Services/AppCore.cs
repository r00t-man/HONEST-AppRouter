using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using Honest.AppRouter.Core.Generation;
using Honest.AppRouter.Core.Models;
using Honest.AppRouter.Core.Net;
using Honest.AppRouter.Core.Parsing;
using Honest.AppRouter.Core.Services;
using Honest.AppRouter.Infrastructure;
using Honest.AppRouter.Infrastructure.Logging;
using Honest.AppRouter.Infrastructure.Security;
using Honest.AppRouter.Infrastructure.Storage;
using Honest.AppRouter.Network;
using Honest.AppRouter.ProxyBridge;
using Honest.AppRouter.Security;
using Honest.AppRouter.Xray;
using Honest.AppRouter.UI.Mvvm;

namespace Honest.AppRouter.UI.Services;

/// <summary>Результат пользовательской операции.</summary>
public sealed class OperationResult
{
    public bool Success { get; init; }

    public string Message { get; init; } = string.Empty;

    public List<string> Warnings { get; } = new();

    public static OperationResult Ok(string message) => new() { Success = true, Message = message };

    public static OperationResult Fail(string message) => new() { Success = false, Message = message };
}

/// <summary>
/// Композиционный корень приложения: состояние, менеджеры компонентов и операции,
/// которые ими управляют. Модели представления работают только через этот класс.
/// </summary>
public sealed class AppCore : ObservableObject, IAsyncDisposable
{
    public AppCore()
    {
        AppPaths.EnsureCreated();

        Log = new LogService();
        Secrets = new DpapiSecretProtector();
        Store = new AppDataStore(Secrets, Log);

        XrayManager = new XrayProcessManager(Log);
        BridgeManager = new ProxyBridgeManager(Log);
        StatsClient = new XrayStatsClient(Log);
        Health = new HealthCheckManager(Log, IpClient);
        Fetcher = new SubscriptionFetcher(Log);
        KillSwitch = new KillSwitchService(Log);
        Diagnostics = new DiagnosticsRunner(Log, IpClient, KillSwitch);

        XrayManager.StateChanged += _ => RaiseAllProperties();
        BridgeManager.StateChanged += _ => RaiseAllProperties();
    }

    // --- Инфраструктура ---
    public LogService Log { get; }

    public DpapiSecretProtector Secrets { get; }

    public AppDataStore Store { get; }

    public AppDatabase Db { get; private set; } = new();

    // --- Компоненты ---
    public XrayProcessManager XrayManager { get; }

    public ProxyBridgeManager BridgeManager { get; }

    public XrayStatsClient StatsClient { get; }

    public TrafficMeter Meter { get; } = new();

    public ExternalIpClient IpClient { get; } = new();

    public HealthCheckManager Health { get; }

    public SubscriptionFetcher Fetcher { get; }

    public KillSwitchService KillSwitch { get; }

    public DiagnosticsRunner Diagnostics { get; }

    // --- Данные ---
    public ObservableCollection<VlessProfile> Profiles { get; } = new();

    public ObservableCollection<LocalProxy> Proxies { get; } = new();

    public ObservableCollection<AppRoute> Apps { get; } = new();

    public ObservableCollection<RouteRule> Rules { get; } = new();

    public ObservableCollection<Subscription> Subscriptions { get; } = new();

    public ObservableCollection<ProxyGroup> Groups { get; } = new();

    public AppSettings Settings => Db.Settings;

    // --- Окружение ---
    public string? XrayPath { get; private set; }

    public string? BridgeCliPath { get; private set; }

    public string XrayVersion { get; private set; } = "не определена";

    public string BridgeVersion { get; private set; } = "не установлен";

    public bool IsElevated => SecurityEnvironment.IsElevatedNow();

    public bool WinDivertAvailable { get; private set; }

    public DateTime StartedAtLocal { get; } = DateTime.Now;

    public ComponentState XrayState => XrayManager.State;

    public ComponentState BridgeState => BridgeManager.State;

    public bool RoutingActive => BridgeManager.State == ComponentState.Running;

    public string XrayStateText => XrayState switch
    {
        ComponentState.Running => "запущен",
        ComponentState.Starting => "запускается",
        ComponentState.Stopping => "останавливается",
        ComponentState.Error => "ошибка",
        ComponentState.Unsupported => "не поддерживается",
        _ => "остановлен"
    };

    public string BridgeStateText => BridgeState switch
    {
        ComponentState.Running => "активен",
        ComponentState.Starting => "запускается",
        ComponentState.Stopping => "останавливается",
        ComponentState.Error => "ошибка",
        ComponentState.Unsupported => "не установлен",
        _ => "остановлен"
    };

    public string XrayStateTone => XrayState switch
    {
        ComponentState.Running => "success",
        ComponentState.Error => "error",
        ComponentState.Starting or ComponentState.Stopping => "warning",
        _ => "neutral"
    };

    public string BridgeStateTone => BridgeState switch
    {
        ComponentState.Running => "success",
        ComponentState.Error => "error",
        ComponentState.Unsupported => "warning",
        _ => "neutral"
    };

    // --- Инициализация ---
    public async Task InitializeAsync()
    {
        Db = Store.Load();

        // Портативная сборка должна использовать ядро, лежащее рядом с EXE, а не устаревший
        // путь из каталога bin\Debug предыдущей отладочной сборки.
        var appLocalXray = Path.Combine(AppContext.BaseDirectory, "xray", "xray.exe");
        var configured = Settings.XrayExecutablePath ?? string.Empty;
        var looksLikeDevPath =
            configured.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}Debug", StringComparison.OrdinalIgnoreCase) ||
            configured.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}Release", StringComparison.OrdinalIgnoreCase);

        if (File.Exists(appLocalXray) && (configured.Length == 0 || !File.Exists(configured) || looksLikeDevPath))
        {
            Settings.XrayExecutablePath = appLocalXray;
        }
        else
        {
            Settings.XrayExecutablePath = XrayLocator.Find(configured, refresh: true) ?? string.Empty;
        }

        XrayPath = string.IsNullOrEmpty(Settings.XrayExecutablePath) ? null : Settings.XrayExecutablePath;
        BridgeCliPath = ProxyBridgeLocator.FindCli(Settings.ProxyBridgeExecutablePath);
        Settings.ProxyBridgeExecutablePath = BridgeCliPath ?? string.Empty;

        Log.MinimumLevel = Enum.TryParse<LogLevel>(Settings.LogLevel, out var level) ? level : LogLevel.Info;
        Log.WriteToDisk = Settings.LogToDisk;

        Log.Info(LogCategory.System, $"{AppPaths.ProductName} v0.1.0-alpha запускается.");
        Log.Info(LogCategory.System, $"Каталог данных: {AppPaths.Root}");

        if (XrayPath != null)
        {
            var version = await XrayLocator.GetVersionAsync(XrayPath).ConfigureAwait(true);
            XrayVersion = version ?? "не определена";
            Log.Info(LogCategory.Xray, $"Xray-core найден: {XrayPath} (версия {XrayVersion}).");
        }
        else
        {
            Log.Error(LogCategory.Xray, "Xray-core не найден. Укажите путь в настройках.");
        }

        if (BridgeCliPath != null)
        {
            var version = await BridgeManager.GetVersionAsync(BridgeCliPath).ConfigureAwait(true);
            BridgeVersion = version ?? "не определена";
            WinDivertAvailable = ProxyBridgeLocator.HasWinDivert(BridgeCliPath);
            Log.Info(LogCategory.ProxyBridge, $"ProxyBridge найден: {BridgeCliPath} (версия {BridgeVersion}).");
        }
        else
        {
            Log.Warn(LogCategory.ProxyBridge,
                "ProxyBridge не найден. Перехват трафика недоступен: установите его официальным установщиком.");
        }

        if (Settings.XrayApiPort == 0)
        {
            Settings.XrayApiPort = PortAllocator.FindFree(10810);
        }

        RebindCollections();
        Save();

        if (!IsElevated)
        {
            Log.Warn(LogCategory.Security,
                "Приложение запущено без прав администратора: перехват трафика и Kill Switch недоступны.");
        }

        RaiseAllProperties();
    }

    private void RebindCollections()
    {
        Replace(Profiles, Db.Profiles);
        Replace(Proxies, Db.Proxies);
        Replace(Apps, Db.Apps);
        Replace(Rules, Db.Rules);
        Replace(Subscriptions, Db.Subscriptions);
        Replace(Groups, Db.Groups);
    }

    private static void Replace<T>(ObservableCollection<T> target, IEnumerable<T> items)
    {
        target.Clear();
        foreach (var item in items)
        {
            target.Add(item);
        }
    }

    /// <summary>Синхронизирует коллекции с базой и сохраняет на диск.</summary>
    public void Save()
    {
        Db.Profiles = Profiles.ToList();
        Db.Proxies = Proxies.ToList();
        Db.Apps = Apps.ToList();
        Db.Rules = Rules.ToList();
        Db.Subscriptions = Subscriptions.ToList();
        Db.Groups = Groups.ToList();
        Store.Save(Db);
    }

    // --- Конфигурация ---
    public XrayConfigResult BuildXrayConfig()
    {
        var options = new XrayConfigOptions
        {
            ApiPort = Settings.XrayApiPort == 0 ? 10810 : Settings.XrayApiPort,
            LogLevel = Settings.LogLevel == "Debug" ? "info" : "warning",
            EnableStats = true,
            RouteDnsThroughProxy = Settings.RouteDnsThroughProxy,
            BlockQuicWhenUnsupported = Settings.BlockQuicUdpWhenUnsupported
        };

        return XrayConfigGenerator.Generate(Profiles, Proxies, options);
    }

    public ProxyBridgeProfileResult BuildProxyBridgeProfile()
    {
        return ProxyBridgeProfileGenerator.Generate(Apps, Rules, Profiles, Proxies, Groups, trafficLogging: true);
    }

    // --- Управление ядром ---
    public async Task<OperationResult> StartCoreAsync()
    {
        if (XrayPath == null)
        {
            return OperationResult.Fail("Xray-core не найден. Укажите путь в настройках.");
        }

        if (Proxies.Count(p => p.IsEnabled) == 0)
        {
            return OperationResult.Fail("Нет активных локальных прокси. Сначала добавьте VPN-профиль.");
        }

        var config = BuildXrayConfig();
        if (!config.IsValid)
        {
            return OperationResult.Fail(string.Join(" ", config.Errors));
        }

        var ports = Proxies.Where(p => p.IsEnabled).Select(p => p.Port).ToList();
        var result = await XrayManager.StartAsync(config.Json, XrayPath, ports).ConfigureAwait(true);

        if (result.Success)
        {
            foreach (var proxy in Proxies)
            {
                proxy.State = result.ReadyPorts.Contains(proxy.Port) ? ComponentState.Running : ComponentState.Error;
            }

            Save();
            RaiseAllProperties();
            return OperationResult.Ok(result.Message);
        }

        return OperationResult.Fail(result.Message);
    }

    public async Task StopCoreAsync()
    {
        await XrayManager.StopAsync().ConfigureAwait(true);

        foreach (var proxy in Proxies)
        {
            proxy.State = ComponentState.Stopped;
        }

        Meter.Reset();
        RaiseAllProperties();
    }

    public async Task<OperationResult> StartRoutingAsync()
    {
        if (XrayState != ComponentState.Running)
        {
            var core = await StartCoreAsync().ConfigureAwait(true);
            if (!core.Success)
            {
                return core;
            }
        }

        if (BridgeCliPath == null)
        {
            return OperationResult.Fail(
                "ProxyBridge не установлен. Локальные прокси работают, но перехват трафика приложений недоступен.");
        }

        if (!IsElevated)
        {
            return OperationResult.Fail(
                "Для перехвата трафика требуются права администратора. Локальные прокси уже работают — их можно использовать вручную.");
        }

        var profile = BuildProxyBridgeProfile();
        if (profile.Errors.Count > 0)
        {
            return OperationResult.Fail(string.Join(" ", profile.Errors));
        }

        var result = await BridgeManager.StartAsync(profile.Json, BridgeCliPath).ConfigureAwait(true);
        RaiseAllProperties();

        if (!result.Success)
        {
            return OperationResult.Fail(result.Message);
        }

        // Пока работает перехват WinDivert, правила Kill Switch должны быть сняты:
        // firewall блокирует connect() до того, как пакет доходит до WinDivert,
        // из-за чего проксируемое приложение получило бы WSAEACCES.
        try
        {
            if (KillSwitch.State == KillSwitchState.Active)
            {
                await KillSwitch.DisableAsync(Apps).ConfigureAwait(true);
                Log.Info(LogCategory.Security,
                    "Правила Kill Switch сняты на время работы перехвата: fail-closed обеспечивают BLOCK-правила ProxyBridge.");
            }
        }
        catch (Exception ex)
        {
            Log.Warn(LogCategory.Security, "Не удалось снять правила Kill Switch.", ex.Message);
        }

        var outcome = OperationResult.Ok(result.Message);
        foreach (var warning in profile.Warnings)
        {
            outcome.Warnings.Add(warning);
        }

        return outcome;
    }

    public async Task StopRoutingAsync()
    {
        await BridgeManager.StopAsync().ConfigureAwait(true);

        // Перехват выключен — если защита запрошена пользователем, закрываем прямой выход
        // для приложений с маршрутом PROXY. Это и есть окно, когда firewall не мешает WinDivert.
        if (Settings.KillSwitchRequested)
        {
            var protectedApps = Apps.Where(a => a.IsEnabled && a.Action == RouteAction.Proxy).ToList();

            if (protectedApps.Count > 0)
            {
                var engaged = await KillSwitch.EngageAsync(protectedApps).ConfigureAwait(true);
                Log.Info(LogCategory.Security, engaged
                    ? $"Kill Switch активен для {protectedApps.Count} приложений (перехват выключен)."
                    : $"Kill Switch не включён: {KillSwitch.LastMessage}");
            }
        }

        RaiseAllProperties();
    }

    // --- Профили ---
    public OperationResult ImportVless(string text, bool createProxies)
    {
        var parsed = VlessUriParser.ParseMany(text);

        if (parsed.Count == 0)
        {
            return OperationResult.Fail("В вставленном тексте нет ни одной ссылки vless://.");
        }

        var added = 0;
        var skipped = 0;
        var outcome = OperationResult.Ok(string.Empty);

        foreach (var item in parsed)
        {
            if (!item.Success || item.Profile == null)
            {
                outcome.Warnings.Add(item.Summary);
                skipped++;
                continue;
            }

            if (Profiles.Any(p => p.Id == item.Profile.Id))
            {
                skipped++;
                continue;
            }

            var profile = item.Profile;
            Profiles.Add(profile);
            added++;

            foreach (var warning in item.Warnings)
            {
                outcome.Warnings.Add($"{profile.Name}: {warning}");
            }

            if (createProxies)
            {
                EnsureProxy(profile, LocalProxyKind.Socks5);
                EnsureProxy(profile, LocalProxyKind.Http);
            }

            Log.Info(LogCategory.System,
                $"Импортирован профиль «{profile.Name}» ({profile.ProtocolLabel}) → {profile.Endpoint}.");
        }

        Save();
        RaiseAllProperties();

        return new OperationResult
        {
            Success = added > 0,
            Message = added > 0
                ? $"Добавлено профилей: {added}{(skipped > 0 ? $", пропущено: {skipped}" : string.Empty)}."
                : "Новые профили не добавлены: все ссылки уже есть или некорректны."
        }.WithWarnings(outcome.Warnings);
    }

    /// <summary>Создаёт локальный прокси для профиля, если его ещё нет.</summary>
    public LocalProxy EnsureProxy(VlessProfile profile, LocalProxyKind kind)
    {
        var existing = Proxies.FirstOrDefault(p => p.ProfileId == profile.Id && p.Kind == kind);
        if (existing != null)
        {
            return existing;
        }

        var basePort = kind == LocalProxyKind.Socks5 ? 10801 : 11801;
        var used = Proxies.Select(p => p.Port).ToHashSet();
        var port = basePort;

        while (used.Contains(port) || PortAllocator.IsPortInUse(port) || port == Settings.XrayApiPort)
        {
            port++;

            if (port > basePort + 400)
            {
                port = PortAllocator.FindFree(basePort);
                break;
            }
        }

        var proxy = new LocalProxy
        {
            ProfileId = profile.Id,
            Kind = kind,
            Port = port,
            IsEnabled = true
        };

        Proxies.Add(proxy);
        return proxy;
    }

    public void RemoveProfile(VlessProfile profile)
    {
        Profiles.Remove(profile);
        foreach (var proxy in Proxies.Where(p => p.ProfileId == profile.Id).ToList())
        {
            Proxies.Remove(proxy);
        }

        Log.Info(LogCategory.System, $"Профиль «{profile.Name}» удалён.");
        Save();
        RaiseAllProperties();
    }

    public async Task<ProfileHealthReport> TestProfileAsync(VlessProfile profile, CancellationToken cancellationToken = default)
    {
        var report = await ProbeProfileAsync(profile, cancellationToken).ConfigureAwait(true);
        ApplyHealthReport(profile, report);
        return report;
    }

    /// <summary>Изолированная проверка: отдельный временный экземпляр Xray на свободных портах.</summary>
    public async Task<ProfileHealthReport> ProbeProfileAsync(VlessProfile profile, CancellationToken cancellationToken = default)
    {
        if (XrayPath == null || !File.Exists(XrayPath))
        {
            return new ProfileHealthReport
            {
                ProfileId = profile.Id,
                Tunnel = TunnelVerdict.ConfigError,
                Error = "Xray-core не найден: укажите путь в настройках.",
                FinishedUtc = DateTime.UtcNow
            };
        }

        var options = new ProbeOptions
        {
            Attempts = 3,
            TimeoutMs = Math.Max(5000, Settings.HealthCheckTimeoutSeconds * 1000),
            OverallTimeoutMs = Math.Max(30000, Settings.HealthCheckTimeoutSeconds * 1000 * 4)
        };

        var probe = new IsolatedProfileProbe(Log);
        var report = await probe.ProbeAsync(profile, XrayPath, options, cancellationToken).ConfigureAwait(true);

        LastReports[profile.Id] = report;
        return report;
    }

    /// <summary>Последний снимок счётчиков Xray Stats API (для трафика по профилям).</summary>
    public XrayStatsSnapshot? LastStats { get; set; }

    /// <summary>Суммарный трафик профиля по данным Stats API (или «нет данных»).</summary>
    public string GetProfileTrafficText(string profileId)
    {
        if (LastStats is not { Success: true })
        {
            return "нет данных";
        }

        var tag = $"out-{profileId}";
        var down = LastStats.Downlink.TryGetValue(tag, out var d) ? d : 0;
        var up = LastStats.Uplink.TryGetValue(tag, out var u) ? u : 0;

        return down + up == 0
            ? "0 Б"
            : $"↓ {Network.TrafficMeter.FormatBytes(down)} · ↑ {Network.TrafficMeter.FormatBytes(up)}";
    }
    /// <summary>Последний полный отчёт проверки (для панели подробностей).</summary>
    public Dictionary<string, ProfileHealthReport> LastReports { get; } = new(StringComparer.OrdinalIgnoreCase);

    public void ApplyHealthReport(VlessProfile profile, ProfileHealthReport report)
    {
        profile.TcpLatencyMs = report.Tcp == PhaseResult.Pass ? (int)Math.Round(report.TcpMs) : 0;
        profile.TcpReachable = report.Tcp == PhaseResult.Pass;
        profile.HttpsLatencyMs = report.HttpsMs;
        profile.TtfbMs = report.TtfbMs;
        profile.ExternalIp = report.ExternalIp;
        profile.ExitCountry = report.ExitCountry;
        profile.ExitCountryCode = report.ExitCountryCode;
        profile.TunnelVerified = report.IsVerified;
        profile.InterceptionSuspected = report.InterceptionSuspected;
        profile.LastStatus = report.StatusText;
        profile.LastStatusTone = report.StatusTone;
        profile.LastError = report.Error;
        profile.LastCheckUtc = report.FinishedUtc;

        if (report.HttpsMs.HasValue && report.HttpsMs.Value > 0)
        {
            profile.HttpsHistory.Add(Math.Round(report.HttpsMs.Value, 1));
            while (profile.HttpsHistory.Count > 24)
            {
                profile.HttpsHistory.RemoveAt(0);
            }
        }

        LastReports[profile.Id] = report;
        Save();
        RaiseAllProperties();
    }

    // --- Управление отдельными профилями ---

    /// <summary>Включает или выключает локальные прокси профиля и применяет конфигурацию к ядру.</summary>
    public async Task<OperationResult> SetProfileRunningAsync(VlessProfile profile, bool running, CancellationToken cancellationToken = default)
    {
        if (running)
        {
            EnsureProxy(profile, LocalProxyKind.Socks5);
            EnsureProxy(profile, LocalProxyKind.Http);
        }

        foreach (var proxy in Proxies.Where(p => p.ProfileId == profile.Id))
        {
            proxy.IsEnabled = running;
        }

        Save();
        var result = await ApplyCoreAsync(cancellationToken).ConfigureAwait(true);

        if (!result.Success)
        {
            return result;
        }

        if (running)
        {
            var endpoints = Proxies
                .Where(p => p.ProfileId == profile.Id && p.IsEnabled)
                .Select(p => $"{p.SchemeLabel} {p.Endpoint}");

            return OperationResult.Ok($"Профиль «{profile.DisplayName}» включён: {string.Join(", ", endpoints)}.");
        }

        return OperationResult.Ok($"Профиль «{profile.DisplayName}» остановлен, порты освобождены.");
    }

    public async Task<OperationResult> RestartProfileAsync(VlessProfile profile, CancellationToken cancellationToken = default)
    {
        foreach (var proxy in Proxies.Where(p => p.ProfileId == profile.Id))
        {
            proxy.IsEnabled = true;
        }

        var result = await ApplyCoreAsync(cancellationToken, forceRestart: true).ConfigureAwait(true);
        RaiseAllProperties();
        return result.Success
            ? OperationResult.Ok($"Профиль «{profile.DisplayName}» перезапущен.")
            : result;
    }

    /// <summary>Включает или выключает все профили разом.</summary>
    public async Task<OperationResult> SetAllProfilesRunningAsync(bool running, CancellationToken cancellationToken = default)
    {
        if (running)
        {
            foreach (var profile in Profiles)
            {
                EnsureProxy(profile, LocalProxyKind.Socks5);
                EnsureProxy(profile, LocalProxyKind.Http);
            }
        }

        foreach (var proxy in Proxies)
        {
            proxy.IsEnabled = running;
        }

        Save();

        if (!running)
        {
            await StopRoutingAsync().ConfigureAwait(true);
            await StopCoreAsync().ConfigureAwait(true);
            return OperationResult.Ok("Все VPN-профили и локальные прокси остановлены.");
        }

        var result = await ApplyCoreAsync(cancellationToken, forceRestart: false).ConfigureAwait(true);
        return result.Success
            ? OperationResult.Ok($"Запущено профилей: {Profiles.Count}, локальных прокси: {Proxies.Count(p => p.IsEnabled)}.")
            : result;
    }

    /// <summary>
    /// Применяет конфигурацию к ядру: если ядро запущено — перезапускает его
    /// (единый управляемый экземпляр), иначе запускает по необходимости.
    /// </summary>
    private async Task<OperationResult> ApplyCoreAsync(CancellationToken cancellationToken, bool forceRestart = true)
    {
        var enabled = Proxies.Count(p => p.IsEnabled);

        if (XrayState != ComponentState.Running)
        {
            return enabled == 0
                ? OperationResult.Ok("Локальные прокси выключены; ядро не запускалось.")
                : await StartCoreAsync().ConfigureAwait(true);
        }

        if (!forceRestart)
        {
            return OperationResult.Ok("Ядро уже работает.");
        }

        if (enabled == 0)
        {
            await StopCoreAsync().ConfigureAwait(true);
            return OperationResult.Ok("Все локальные прокси выключены, ядро остановлено.");
        }

        await StopCoreAsync().ConfigureAwait(true);
        await Task.Delay(150, cancellationToken).ConfigureAwait(true);
        return await StartCoreAsync().ConfigureAwait(true);
    }

    // --- Приложения ---
    public AppRoute AddApplication(string displayName, string processName, string executablePath)
    {
        var existing = Apps.FirstOrDefault(a =>
            string.Equals(a.ExecutablePath, executablePath, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(a.ProcessName, processName, StringComparison.OrdinalIgnoreCase));

        if (existing != null)
        {
            return existing;
        }

        var app = new AppRoute
        {
            DisplayName = displayName,
            ProcessName = processName,
            ExecutablePath = executablePath,
            Action = RouteAction.Direct,
            TargetKind = RouteTargetKind.Direct
        };

        Apps.Add(app);
        Log.Info(LogCategory.Routing, $"Добавлено приложение «{displayName}» ({processName}), маршрут: DIRECT.");
        Save();
        RaiseAllProperties();
        return app;
    }

    public void RemoveApplication(AppRoute app)
    {
        Apps.Remove(app);
        Save();
        RaiseAllProperties();
    }

    public void SetApplicationTarget(AppRoute app, RouteTargetKind kind, string targetId, RouteAction action)
    {
        app.TargetKind = kind;
        app.TargetId = targetId;
        app.Action = action;
        Save();
        RaiseAllProperties();
    }

    // --- Подписки ---
    public async Task<OperationResult> RefreshSubscriptionAsync(Subscription subscription)
    {
        if (string.IsNullOrWhiteSpace(subscription.Url) && !string.IsNullOrEmpty(subscription.UrlProtected))
        {
            subscription.Url = Secrets.Unprotect(subscription.UrlProtected) ?? string.Empty;
        }

        subscription.LastAttemptUtc = DateTime.UtcNow;
        var fetch = await Fetcher.FetchAsync(subscription).ConfigureAwait(true);

        if (!fetch.Success || fetch.Decoded == null)
        {
            subscription.LastError = fetch.Error;

            if (Settings.SubscriptionKeepPreviousOnError)
            {
                Log.Warn(LogCategory.Subscription,
                    $"Подписка «{subscription.Name}» не обновлена, сохранена предыдущая конфигурация.", fetch.Error);
                Save();
                RaiseAllProperties();
                return new OperationResult
                {
                    Success = false,
                    Message = $"Обновление не удалось: {fetch.Error}. Оставлена предыдущая рабочая конфигурация."
                };
            }

            Save();
            return OperationResult.Fail(fetch.Error);
        }

        var apply = Fetcher.Apply(Profiles, subscription.Id, subscription.Group, fetch.Decoded.Profiles);

        Profiles.Clear();
        foreach (var profile in apply.Profiles)
        {
            Profiles.Add(profile);
        }

        // Прокси для новых узлов создаются автоматически, существующие порты не меняются.
        foreach (var profile in apply.Profiles.Where(p => p.SubscriptionId == subscription.Id))
        {
            if (Proxies.All(p => p.ProfileId != profile.Id))
            {
                EnsureProxy(profile, LocalProxyKind.Socks5);
            }
        }

        subscription.LastUpdateUtc = DateTime.UtcNow;
        subscription.NodeCount = apply.Profiles.Count(p => p.SubscriptionId == subscription.Id);
        subscription.AddedLastUpdate = apply.Added;
        subscription.RemovedLastUpdate = apply.Removed;
        subscription.ContentLength = fetch.ContentLength;
        subscription.LastError = string.Empty;

        Save();
        RaiseAllProperties();

        var result = new OperationResult
        {
            Success = true,
            Message = $"Подписка «{subscription.Name}»: узлов {subscription.NodeCount}, добавлено {apply.Added}, удалено {apply.Removed}."
        };

        foreach (var warning in apply.Warnings)
        {
            result.Warnings.Add(warning);
        }

        Log.Info(LogCategory.Subscription, result.Message);
        return result;
    }

    public async Task<OperationResult> AddSubscriptionAsync(string name, string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return OperationResult.Fail("URL подписки должен начинаться с http:// или https://");
        }

        var subscription = new Subscription
        {
            Name = string.IsNullOrWhiteSpace(name) ? uri.Host : name.Trim(),
            Url = url.Trim(),
            AutoUpdateMinutes = Settings.SubscriptionUpdateMinutes
        };

        Subscriptions.Add(subscription);
        Save();

        return await RefreshSubscriptionAsync(subscription).ConfigureAwait(true);
    }

    // --- Диагностика ---
    public Task<DiagnosticReport> RunDiagnosticsAsync()
    {
        var config = Proxies.Count > 0 ? BuildXrayConfig() : null;

        var context = new DiagnosticContext
        {
            Settings = Settings,
            Profiles = Profiles.ToList(),
            Proxies = Proxies.ToList(),
            XrayPath = XrayPath,
            ProxyBridgeCli = BridgeCliPath,
            ConfigJson = config is { IsValid: true } ? config.Json : null,
            CoreRunning = XrayState == ComponentState.Running,
            RoutingRunning = RoutingActive
        };

        return Diagnostics.RunAsync(context);
    }

    public async ValueTask DisposeAsync()
    {
        Save();
        await BridgeManager.DisposeAsync().ConfigureAwait(false);
        await XrayManager.DisposeAsync().ConfigureAwait(false);
        XrayManager.CleanupRuntimeFiles();
        Log.Info(LogCategory.System, "Приложение завершает работу.");
        Log.Dispose();
    }
}

internal static class OperationResultExtensions
{
    public static OperationResult WithWarnings(this OperationResult result, IEnumerable<string> warnings)
    {
        foreach (var warning in warnings)
        {
            result.Warnings.Add(warning);
        }

        return result;
    }
}
