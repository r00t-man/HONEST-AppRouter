using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using Honest.AppRouter.Core.Models;
using Honest.AppRouter.Core.Net;
using Honest.AppRouter.Core.Parsing;
using Honest.AppRouter.Core.Services;
using Honest.AppRouter.Infrastructure.Logging;
using Honest.AppRouter.Network;
using Honest.AppRouter.Security;
using Honest.AppRouter.UI.Mvvm;
using Honest.AppRouter.UI.Services;
using Honest.AppRouter.Xray;

namespace Honest.AppRouter.UI.ViewModels;

/// <summary>Строка распределения трафика.</summary>
public sealed class TrafficRow
{
    public string Name { get; init; } = string.Empty;

    public string Value { get; init; } = string.Empty;

    public double Share { get; init; }

    public double BarWidth => Math.Clamp(Share, 0, 1) * 200;
}

public sealed class OverviewVm : ObservableObject
{
    private readonly AppCore _core;
    private string _headline = "Маршрутизация выключена";
    private string _headlineDetail = "Запустите маршрутизацию, чтобы приложения пошли через выбранные маршруты.";
    private string _headlineTone = "neutral";
    private string _downRate = "—";
    private string _upRate = "—";
    private string _totalTraffic = "—";
    private string _connections = "0";
    private string _statsStatus = "Stats API недоступен";
    private List<double> _downSeries = new();
    private List<double> _upSeries = new();
    private DateTime _lastEventTimestamp = DateTime.MinValue;

    public OverviewVm(AppCore core)
    {
        _core = core;
    }

    public ObservableCollection<TrafficRow> TopProfiles { get; } = new();

    public ObservableCollection<LogEntry> RecentEvents { get; } = new();

    public string Headline
    {
        get => _headline;
        private set => Set(ref _headline, value);
    }

    public string HeadlineDetail
    {
        get => _headlineDetail;
        private set => Set(ref _headlineDetail, value);
    }

    public string HeadlineTone
    {
        get => _headlineTone;
        private set => Set(ref _headlineTone, value);
    }

    public string DownRate
    {
        get => _downRate;
        private set => Set(ref _downRate, value);
    }

    public string UpRate
    {
        get => _upRate;
        private set => Set(ref _upRate, value);
    }

    public string TotalTraffic
    {
        get => _totalTraffic;
        private set => Set(ref _totalTraffic, value);
    }

    public string Connections
    {
        get => _connections;
        private set => Set(ref _connections, value);
    }

    public string StatsStatus
    {
        get => _statsStatus;
        private set => Set(ref _statsStatus, value);
    }

    public List<double> DownSeries
    {
        get => _downSeries;
        private set => Set(ref _downSeries, value);
    }

    public List<double> UpSeries
    {
        get => _upSeries;
        private set => Set(ref _upSeries, value);
    }

    public string ProfilesCount => _core.Profiles.Count.ToString();

    public string ProfilesDetail => _core.Profiles.Count(p => p.IsReachable) + " проверено";

    public string ProxiesCount => _core.Proxies.Count(p => p.IsEnabled).ToString();

    public string ProxiesDetail => _core.Proxies.Count(p => p.State == ComponentState.Running) + " активно";

    public string AppsCount => _core.Apps.Count(a => a.IsEnabled && a.Action == RouteAction.Proxy).ToString();

    public string AppsDetail => _core.Apps.Count(a => a.IsEnabled && a.Action == RouteAction.Block) + " блокируется";

    public string RulesCount => _core.Rules.Count.ToString();

    public string RulesDetail => _core.Rules.Count(r => r.IsEnabled) + " включено";

    public string NodesHealth
    {
        get
        {
            var total = _core.Profiles.Count;
            if (total == 0)
            {
                return "Нет узлов";
            }

            var ok = _core.Profiles.Count(p => p.IsReachable);
            return $"{ok} из {total} доступны";
        }
    }

    public string TunnelVerification
    {
        get
        {
            var verified = _core.Profiles.Count(p => p.IsReachable && !string.IsNullOrEmpty(p.ExternalIp));
            if (_core.Profiles.Count == 0)
            {
                return "Профилей нет";
            }

            return verified == 0
                ? "Туннель не проверялся"
                : $"Подтверждено туннелем: {verified}";
        }
    }

    public string KillSwitchText => _core.KillSwitch.Probe() switch
    {
        KillSwitchState.Active => "Активен",
        KillSwitchState.Ready => "Доступен, не включён",
        KillSwitchState.RequiresElevation => "Недоступен без прав",
        _ => "Не поддерживается"
    };

    public string KillSwitchTone => _core.KillSwitch.Probe() switch
    {
        KillSwitchState.Active => "success",
        KillSwitchState.Ready => "info",
        _ => "warning"
    };

    public string WinDivertText => _core.WinDivertAvailable ? "доступен" : "недоступен";

    public string WinDivertTone => _core.WinDivertAvailable ? "success" : "warning";

    public void ApplySnapshot(XrayStatsSnapshot snapshot)
    {
        var sample = _core.Meter.Last;
        if (sample != null)
        {
            DownRate = TrafficMeter.FormatRate(sample.DownBytesPerSecond);
            UpRate = TrafficMeter.FormatRate(sample.UpBytesPerSecond);
            Connections = sample.Connections.ToString("0");
        }

        TotalTraffic = TrafficMeter.FormatBytes(snapshot.TotalDownlink + snapshot.TotalUplink);
        StatsStatus = "Stats API: OK";

        var samples = _core.Meter.Samples;
        DownSeries = samples.Select(s => s.DownBytesPerSecond).ToList();
        UpSeries = samples.Select(s => s.UpBytesPerSecond).ToList();

        TopProfiles.Clear();
        var total = Math.Max(1, snapshot.TotalDownlink + snapshot.TotalUplink);

        foreach (var pair in snapshot.Downlink.Concat(snapshot.Uplink)
                     .GroupBy(p => p.Key)
                     .Select(g => new { Tag = g.Key, Bytes = g.Sum(x => x.Value) })
                     .OrderByDescending(x => x.Bytes)
                     .Take(5))
        {
            var profileId = pair.Tag.StartsWith("out-", StringComparison.OrdinalIgnoreCase) ? pair.Tag[4..] : pair.Tag;
            var profile = _core.Profiles.FirstOrDefault(p => p.Id.Equals(profileId, StringComparison.OrdinalIgnoreCase));

            TopProfiles.Add(new TrafficRow
            {
                Name = profile?.Name ?? pair.Tag,
                Value = TrafficMeter.FormatBytes(pair.Bytes),
                Share = (double)pair.Bytes / total
            });
        }
    }

    public void ApplyNoData(string error)
    {
        StatsStatus = $"Stats API: нет данных ({error})";
    }

    public void Refresh()
    {
        if (_core.RoutingActive)
        {
            Headline = "Маршрутизация включена";
            HeadlineDetail = $"Перехват активен. Приложений под маршрутом: {AppsCount}.";
            HeadlineTone = "success";
        }
        else if (_core.XrayState == ComponentState.Running)
        {
            Headline = "Ядро запущено, перехват выключен";
            HeadlineDetail = "Локальные прокси доступны вручную, трафик приложений не перехватывается.";
            HeadlineTone = "info";
        }
        else if (_core.XrayState == ComponentState.Error)
        {
            Headline = "Ошибка сетевого ядра";
            HeadlineDetail = _core.XrayManager.LastError ?? "Проверьте журнал XRAY и конфигурацию профилей.";
            HeadlineTone = "error";
        }
        else
        {
            Headline = "Маршрутизация выключена";
            HeadlineDetail = _core.Profiles.Count == 0
                ? "Добавьте VPN-профиль или подписку, чтобы начать."
                : "Запустите маршрутизацию, чтобы приложения пошли через выбранные маршруты.";
            HeadlineTone = "neutral";
        }

        if (_core.XrayState != ComponentState.Running)
        {
            Connections = "0";
        }

        OnPropertyChanged(nameof(ProfilesCount));
        OnPropertyChanged(nameof(ProfilesDetail));
        OnPropertyChanged(nameof(ProxiesCount));
        OnPropertyChanged(nameof(ProxiesDetail));
        OnPropertyChanged(nameof(AppsCount));
        OnPropertyChanged(nameof(AppsDetail));
        OnPropertyChanged(nameof(RulesCount));
        OnPropertyChanged(nameof(RulesDetail));
        OnPropertyChanged(nameof(NodesHealth));
        OnPropertyChanged(nameof(TunnelVerification));
        OnPropertyChanged(nameof(KillSwitchText));
        OnPropertyChanged(nameof(KillSwitchTone));
        OnPropertyChanged(nameof(WinDivertText));
        OnPropertyChanged(nameof(WinDivertTone));

        // Перестраиваем список событий только когда в журнале действительно что-то появилось.
        var snapshot = _core.Log.Snapshot();
        var lastTimestamp = snapshot.Count == 0 ? DateTime.MinValue : snapshot[^1].TimestampLocal;

        if (lastTimestamp != _lastEventTimestamp || RecentEvents.Count == 0)
        {
            _lastEventTimestamp = lastTimestamp;
            RecentEvents.Clear();
            foreach (var entry in snapshot.TakeLast(5).Reverse())
            {
                RecentEvents.Add(entry);
            }
        }
    }
}

/// <summary>VPN-профили.</summary>
public sealed class ProfilesVm : ObservableObject
{
    private readonly AppCore _core;
    private readonly Action<string> _notify;
    private VlessProfile? _selected;

    public ProfilesVm(AppCore core, Action<string> notify)
    {
        _core = core;
        _notify = notify;
        TestCommand = new AsyncRelayCommand(TestSelectedAsync);
        RemoveCommand = new RelayCommand(RemoveSelected);
        DuplicateCommand = new RelayCommand(DuplicateSelected);
        AddProxiesCommand = new RelayCommand(AddProxiesForSelected);
        TestAllCommand = new AsyncRelayCommand(TestAllAsync);
        ExportCommand = new RelayCommand(ExportSelected);
        ClearErrorCommand = new RelayCommand(() => { if (Selected != null) { Selected.LastError = string.Empty; OnPropertyChanged(nameof(Selected)); } });
        StartProfileCommand = new AsyncRelayCommand(p => SetRunningAsync(p as VlessProfile, true));
        StopProfileCommand = new AsyncRelayCommand(p => SetRunningAsync(p as VlessProfile, false));
        RestartProfileCommand = new AsyncRelayCommand(p => RestartProfileAsync(p as VlessProfile));
        StartAllCommand = new AsyncRelayCommand(() => SetAllAsync(true));
        StopAllCommand = new AsyncRelayCommand(() => SetAllAsync(false));
        CancelTestsCommand = new RelayCommand(CancelTests);
    }

    private CancellationTokenSource? _testCts;
    private bool _isTesting;
    private string _progressText = string.Empty;

    public bool IsTesting
    {
        get => _isTesting;
        private set
        {
            if (Set(ref _isTesting, value))
            {
                OnPropertyChanged(nameof(CanCancelTests));
            }
        }
    }

    public bool CanCancelTests => IsTesting;

    public string ProgressText
    {
        get => _progressText;
        private set => Set(ref _progressText, value);
    }

    public ICommand StartProfileCommand { get; }

    public ICommand StopProfileCommand { get; }

    public ICommand RestartProfileCommand { get; }

    public ICommand StartAllCommand { get; }

    public ICommand StopAllCommand { get; }

    public ICommand CancelTestsCommand { get; }

    /// <summary>Отчёт последней проверки выбранного профиля (или null).</summary>
    public ProfileHealthReport? SelectedReport =>
        Selected != null && _core.LastReports.TryGetValue(Selected.Id, out var report) ? report : null;

    public string SelectedDiagnostics => SelectedReport?.DiagnosticsText ?? "Проверка ещё не выполнялась.";

    public string SelectedEndpoints
    {
        get
        {
            if (Selected == null)
            {
                return "—";
            }

            var socks = _core.Proxies.FirstOrDefault(p => p.ProfileId == Selected.Id && p.Kind == LocalProxyKind.Socks5);
            var http = _core.Proxies.FirstOrDefault(p => p.ProfileId == Selected.Id && p.Kind == LocalProxyKind.Http);
            return $"SOCKS5 {(socks == null ? "—" : socks.Endpoint)} · HTTP {(http == null ? "—" : http.Endpoint)}";
        }
    }

    public List<double> SelectedHistory => Selected?.HttpsHistory ?? new List<double>();
    /// <summary>Трафик выбранного профиля по данным Stats API (или «нет данных»).</summary>
    public string SelectedTrafficText => Selected == null ? "—" : _core.GetProfileTrafficText(Selected.Id);

    /// <summary>Скорость показывается только суммарно: Stats API не даёт мгновенную скорость по outbound.</summary>
    public string SelectedSpeedText => Selected == null
        ? "—"
        : _core.XrayState == ComponentState.Running && _core.LastStats is { Success: true }
            ? "нет данных по профилю"
            : "—";

    public string SelectedTcpText => Selected == null ? "—" : (Selected.TcpLatencyMs > 0 ? $"{Selected.TcpLatencyMs} мс" : "—");

    public string SelectedHttpsText => Selected?.HttpsLatencyMs is { } https ? $"{https:0} мс" : "—";

    public string SelectedTtfbText => Selected?.TtfbMs is { } ttfb ? $"{ttfb:0} мс" : "—";

    public string SelectedExternalIpText => Selected == null
        ? "—"
        : string.IsNullOrWhiteSpace(Selected.ExternalIp)
            ? "не определён"
            : string.IsNullOrWhiteSpace(Selected.ExitCountry)
                ? Selected.ExternalIp
                : $"{Selected.ExitCountry} · {Selected.ExternalIp}";

    public string SelectedDnsText
    {
        get
        {
            if (Selected == null)
            {
                return "—";
            }

            var report = SelectedReport;
            return report == null ? "—" : report.DnsText;
        }
    }

    public string SelectedFreshnessText => Selected == null ? "—" : $"{Selected.LastCheckText} · {Selected.FreshnessText}";

    public bool SelectedIsStale => Selected?.IsCheckStale ?? true;

    public string SelectedTunnelText => Selected == null ? "—" : Selected.LastStatus;

    public string SelectedTunnelTone => Selected == null ? "neutral" : Selected.LastStatusTone;

    public ObservableCollection<VlessProfile> Items => _core.Profiles;

    public VlessProfile? Selected
    {
        get => _selected;
        set
        {
            if (Set(ref _selected, value))
            {
                OnPropertyChanged(nameof(HasSelection));
                OnPropertyChanged(nameof(SelectedProxies));
                OnPropertyChanged(nameof(SelectedMaskedUuid));
                OnPropertyChanged(nameof(SelectedReport));
                OnPropertyChanged(nameof(SelectedDiagnostics));
                OnPropertyChanged(nameof(SelectedEndpoints));
                OnPropertyChanged(nameof(SelectedHistory));
            }
        }
    }

    public bool HasSelection => Selected != null;

    public string SelectedMaskedUuid => Selected == null
        ? string.Empty
        : _core.Settings.HideSecretsInUi
            ? "••••••••" + (Selected.Uuid.Length > 4 ? Selected.Uuid[^4..] : string.Empty)
            : Selected.Uuid;

    public IEnumerable<LocalProxy> SelectedProxies =>
        Selected == null ? Enumerable.Empty<LocalProxy>() : _core.Proxies.Where(p => p.ProfileId == Selected.Id).ToList();

    public string EmptyStateText => _core.Profiles.Count == 0
        ? "Профилей пока нет. Импортируйте VLESS-ссылку или подключите подписку."
        : string.Empty;

    public ICommand TestCommand { get; }

    public ICommand RemoveCommand { get; }

    public ICommand DuplicateCommand { get; }

    public ICommand AddProxiesCommand { get; }

    public ICommand TestAllCommand { get; }

    public ICommand ExportCommand { get; }

    public ICommand ClearErrorCommand { get; }

    private async Task TestSelectedAsync()
    {
        if (Selected == null)
        {
            return;
        }

        var target = Selected;
        _testCts = new CancellationTokenSource();
        IsTesting = true;
        ProgressText = $"Проверка «{target.DisplayName}»…";

        try
        {
            var report = await _core.TestProfileAsync(target, _testCts.Token).ConfigureAwait(true);

            ProgressText = string.Empty;
            _notify($"{target.DisplayName}: {report.StatusText} · HTTPS {report.HttpsText} · {report.ExternalIpText}");
            Refresh();
            OnPropertyChanged(nameof(Selected));
            OnPropertyChanged(nameof(SelectedReport));
            OnPropertyChanged(nameof(SelectedDiagnostics));
            OnPropertyChanged(nameof(SelectedHistory));
        }
        catch (OperationCanceledException)
        {
            _notify("Проверка отменена.");
        }
        finally
        {
            IsTesting = false;
            _testCts?.Dispose();
            _testCts = null;
        }
    }

    private async Task TestAllAsync()
    {
        if (_core.Profiles.Count == 0)
        {
            _notify("Нет профилей для проверки.");
            return;
        }

        var targets = _core.Profiles.ToList();
        _testCts = new CancellationTokenSource();
        IsTesting = true;

        var verified = 0;
        var completed = 0;
        using var throttle = new SemaphoreSlim(3, 3);

        try
        {
            var tasks = targets.Select(async profile =>
            {
                await throttle.WaitAsync(_testCts.Token).ConfigureAwait(true);

                try
                {
                    ProgressText = $"Проверка {Volatile.Read(ref completed) + 1} из {targets.Count}: {profile.DisplayName}…";
                    var report = await _core.TestProfileAsync(profile, _testCts.Token).ConfigureAwait(true);

                    if (report.IsVerified)
                    {
                        Interlocked.Increment(ref verified);
                    }

                    Refresh();
                    return report;
                }
                catch (OperationCanceledException)
                {
                    return null;
                }
                finally
                {
                    Interlocked.Increment(ref completed);
                    throttle.Release();
                }
            }).ToList();

            await Task.WhenAll(tasks).ConfigureAwait(true);

            ProgressText = string.Empty;
            _notify($"Проверка завершена: туннель подтверждён у {verified} из {targets.Count} профилей.");
        }
        catch (OperationCanceledException)
        {
            _notify("Проверка всех профилей отменена.");
        }
        finally
        {
            IsTesting = false;
            _testCts?.Dispose();
            _testCts = null;
            Refresh();
        }
    }

    private void CancelTests()
    {
        try
        {
            _testCts?.Cancel();
            _notify("Отмена проверок…");
        }
        catch
        {
            // уже завершено
        }
    }

    private async Task SetRunningAsync(VlessProfile? profile, bool running)
    {
        if (profile == null)
        {
            profile = Selected;
        }

        if (profile == null)
        {
            return;
        }

        _notify(running ? $"Запуск «{profile.DisplayName}»…" : $"Остановка «{profile.DisplayName}»…");
        var result = await _core.SetProfileRunningAsync(profile, running).ConfigureAwait(true);
        _notify(result.Message);
        Refresh();
    }

    private async Task RestartProfileAsync(VlessProfile? profile)
    {
        profile ??= Selected;

        if (profile == null)
        {
            return;
        }

        _notify($"Перезапуск «{profile.DisplayName}»…");
        var result = await _core.RestartProfileAsync(profile).ConfigureAwait(true);
        _notify(result.Message);
        Refresh();
    }

    private async Task SetAllAsync(bool running)
    {
        var result = await _core.SetAllProfilesRunningAsync(running).ConfigureAwait(true);
        _notify(result.Message);
        Refresh();
    }

    private void RemoveSelected()
    {
        if (Selected == null)
        {
            return;
        }

        var name = Selected.Name;
        _core.RemoveProfile(Selected);
        Selected = null;
        _notify($"Профиль «{name}» удалён.");
        Refresh();
    }

    private void DuplicateSelected()
    {
        if (Selected == null)
        {
            return;
        }

        var copy = Selected.Clone();
        copy.Name = Selected.Name + " (копия)";
        _core.Profiles.Add(copy);
        _core.EnsureProxy(copy, LocalProxyKind.Socks5);
        _core.EnsureProxy(copy, LocalProxyKind.Http);
        _core.Save();
        _notify($"Создана копия профиля «{Selected.Name}».");
        Refresh();
    }

    private void AddProxiesForSelected()
    {
        if (Selected == null)
        {
            return;
        }

        var socks = _core.EnsureProxy(Selected, LocalProxyKind.Socks5);
        var http = _core.EnsureProxy(Selected, LocalProxyKind.Http);
        _core.Save();
        _notify($"Локальные прокси: SOCKS5 {socks.Endpoint}, HTTP {http.Endpoint}.");
        Refresh();
        OnPropertyChanged(nameof(SelectedProxies));
    }

    private void ExportSelected()
    {
        if (Selected == null)
        {
            return;
        }

        try
        {
            var uri = VlessUriParser.ToUri(Selected);
            System.Windows.Clipboard.SetText(uri);
            _notify("VLESS-ссылка скопирована в буфер обмена.");
        }
        catch (Exception ex)
        {
            _notify($"Не удалось скопировать: {ex.Message}");
        }
    }

    public void Refresh()
    {
        if (Selected == null && _core.Profiles.Count > 0)
        {
            Selected = _core.Profiles[0];
        }

        OnPropertyChanged(nameof(Items));
        OnPropertyChanged(nameof(EmptyStateText));
        OnPropertyChanged(nameof(SelectedProxies));
        OnPropertyChanged(nameof(SelectedReport));
        OnPropertyChanged(nameof(SelectedDiagnostics));
        OnPropertyChanged(nameof(SelectedEndpoints));
        OnPropertyChanged(nameof(SelectedHistory));
        System.Windows.Data.CollectionViewSource.GetDefaultView(_core.Profiles)?.Refresh();
    }
}

/// <summary>Локальные прокси.</summary>
public sealed class ProxiesVm : ObservableObject
{
    private readonly AppCore _core;
    private readonly Action<string> _notify;
    private LocalProxy? _selected;

    public ProxiesVm(AppCore core, Action<string> notify)
    {
        _core = core;
        _notify = notify;
        CopyEndpointCommand = new RelayCommand(p => Copy(p, false));
        CopyUrlCommand = new RelayCommand(p => Copy(p, true));
        ToggleEnabledCommand = new RelayCommand(ToggleEnabled);
        DeleteCommand = new RelayCommand(Delete);
    }

    public ObservableCollection<LocalProxy> Items => _core.Proxies;

    public LocalProxy? Selected
    {
        get => _selected;
        set => Set(ref _selected, value);
    }

    public ICommand CopyEndpointCommand { get; }

    public ICommand CopyUrlCommand { get; }

    public ICommand ToggleEnabledCommand { get; }

    public ICommand DeleteCommand { get; }

    public string CurlHint(Socks5SampleKind kind) => kind switch
    {
        Socks5SampleKind.Curl => "curl --socks5-hostname {0} https://api.ipify.org",
        Socks5SampleKind.PowerShell => "$env:HTTPS_PROXY=\"{0}\"; Invoke-WebRequest https://api.ipify.org",
        _ => "HTTP_PROXY={0}; HTTPS_PROXY={0}"
    };

    public string SampleCommands
    {
        get
        {
            var socks = _core.Proxies.FirstOrDefault(p => p.Kind == LocalProxyKind.Socks5);
            var http = _core.Proxies.FirstOrDefault(p => p.Kind == LocalProxyKind.Http);

            if (socks == null)
            {
                return "Локальных прокси ещё нет.";
            }

            var lines = new List<string>
            {
                $"curl --socks5-hostname {socks.Endpoint} https://api.ipify.org",
                "$env:ALL_PROXY=\"socks5://" + socks.Endpoint + "\""
            };

            if (http != null)
            {
                lines.Add($"$env:HTTP_PROXY=\"http://{http.Endpoint}\"");
                lines.Add($"$env:HTTPS_PROXY=\"http://{http.Endpoint}\"");
            }

            return string.Join(Environment.NewLine, lines);
        }
    }

    private void Copy(object? parameter, bool asUrl)
    {
        if (parameter is not LocalProxy proxy)
        {
            return;
        }

        try
        {
            System.Windows.Clipboard.SetText(asUrl ? proxy.Url : proxy.Endpoint);
            _notify($"Скопировано: {(asUrl ? proxy.Url : proxy.Endpoint)}");
        }
        catch (Exception ex)
        {
            _notify(ex.Message);
        }
    }

    private void ToggleEnabled()
    {
        if (Selected == null)
        {
            return;
        }

        Selected.IsEnabled = !Selected.IsEnabled;
        _core.Save();
        Refresh();
    }

    private void Delete()
    {
        if (Selected == null)
        {
            return;
        }

        _core.Proxies.Remove(Selected);
        _core.Save();
        _notify("Локальный прокси удалён.");
        Refresh();
    }

    public void Refresh()
    {
        OnPropertyChanged(nameof(Items));
        OnPropertyChanged(nameof(SampleCommands));
        System.Windows.Data.CollectionViewSource.GetDefaultView(_core.Proxies)?.Refresh();
    }
}

public enum Socks5SampleKind
{
    Curl,
    PowerShell,
    Environment
}

/// <summary>Вариант маршрута для приложения.</summary>
public sealed class RouteTargetOption
{
    public string Id { get; init; } = string.Empty;

    public string Label { get; init; } = string.Empty;

    public RouteTargetKind Kind { get; init; }

    public RouteAction Action { get; init; }

    public override string ToString() => Label;
}

/// <summary>Строка таблицы приложений.</summary>
public sealed class AppRowVm : ObservableObject
{
    private readonly AppCore _core;
    private readonly Action<string> _notify;
    private readonly Action _refresh;
    private RouteTargetOption? _selectedTarget;
    private bool _applying;

    public AppRowVm(AppRoute route, AppCore core, Action<string> notify, Action refresh)
    {
        Route = route;
        _core = core;
        _notify = notify;
        _refresh = refresh;
        _applying = true;
        _selectedTarget = null;
        _applying = false;
    }

    public AppRoute Route { get; }

    public string Name => Route.DisplayName;

    public string ProcessName => Route.ProcessName;

    public string PathText => string.IsNullOrWhiteSpace(Route.ExecutablePath) ? "—" : Route.ExecutablePath;

    public string ActionText => Route.Action switch
    {
        RouteAction.Proxy => "PROXY",
        RouteAction.Block => "BLOCK",
        _ => "DIRECT"
    };

    public string ActionTone => Route.Action switch
    {
        RouteAction.Proxy => "success",
        RouteAction.Block => "error",
        _ => "neutral"
    };

    public RouteTargetOption? SelectedTarget
    {
        get => _selectedTarget;
        set
        {
            if (!Set(ref _selectedTarget, value) || _applying || value == null)
            {
                return;
            }

            Route.TargetKind = value.Kind;
            Route.TargetId = value.Id;
            Route.Action = value.Action;
            Route.IsEnabled = value.Action != RouteAction.Direct || value.Kind != RouteTargetKind.Direct;
            _core.Save();
            OnPropertyChanged(nameof(ActionText));
            OnPropertyChanged(nameof(ActionTone));
            _notify($"«{Name}» → {value.Label}");
            _refresh();
        }
    }

    public void SyncSelection(IEnumerable<RouteTargetOption> options)
    {
        _applying = true;
        var match = options.FirstOrDefault(o =>
            o.Kind == Route.TargetKind &&
            string.Equals(o.Id, Route.TargetId ?? string.Empty, StringComparison.OrdinalIgnoreCase))
            ?? options.First();

        _selectedTarget = match;
        OnPropertyChanged(nameof(SelectedTarget));
        _applying = false;
    }
}

/// <summary>Приложения.</summary>
public sealed class AppsVm : ObservableObject
{
    private readonly AppCore _core;
    private readonly Action<string> _notify;
    private readonly Action _refresh;

    public AppsVm(AppCore core, Action<string> notify, Action refresh)
    {
        _core = core;
        _notify = notify;
        _refresh = refresh;
        AddCommand = new RelayCommand(AddFromFile);
        AddProcessCommand = new RelayCommand(AddFromProcess);
        RemoveCommand = new RelayCommand(p => Remove((p as AppRowVm)?.Route));
        OpenFolderCommand = new RelayCommand(p => RevealInExplorer((p as AppRowVm)?.Route));
        RefreshTargets();
    }

    public ObservableCollection<AppRowVm> Rows { get; } = new();

    public ObservableCollection<RouteTargetOption> Targets { get; } = new();

    public ICommand AddCommand { get; }

    public ICommand AddProcessCommand { get; }

    public ICommand RemoveCommand { get; }

    public ICommand OpenFolderCommand { get; }

    public ObservableCollection<RunningProcessInfo> RunningProcesses { get; } = new();

    public string EmptyStateText => _core.Apps.Count == 0
        ? "Приложений нет. Добавьте .exe или выберите запущенный процесс — по умолчанию маршрут DIRECT."
        : string.Empty;

    public void RefreshTargets()
    {
        Targets.Clear();
        Targets.Add(new RouteTargetOption { Id = "", Label = "DIRECT — напрямую", Kind = RouteTargetKind.Direct, Action = RouteAction.Direct });
        Targets.Add(new RouteTargetOption { Id = "", Label = "BLOCK — блокировать", Kind = RouteTargetKind.Block, Action = RouteAction.Block });

        foreach (var profile in _core.Profiles)
        {
            Targets.Add(new RouteTargetOption
            {
                Id = profile.Id,
                Label = $"VPN: {profile.Name}",
                Kind = RouteTargetKind.Profile,
                Action = RouteAction.Proxy
            });
        }

        foreach (var group in _core.Groups)
        {
            Targets.Add(new RouteTargetOption
            {
                Id = group.Id,
                Label = $"Группа: {group.Name}",
                Kind = RouteTargetKind.Group,
                Action = RouteAction.Proxy
            });
        }
    }

    public void Refresh()
    {
        RefreshTargets();
        Rows.Clear();

        foreach (var route in _core.Apps)
        {
            var row = new AppRowVm(route, _core, _notify, _refresh);
            row.SyncSelection(Targets);
            Rows.Add(row);
        }

        OnPropertyChanged(nameof(EmptyStateText));
        OnPropertyChanged(nameof(Targets));
    }

    public void AddRunningProcess(RunningProcessInfo info)
    {
        _core.AddApplication(info.DisplayName, info.ProcessName, info.Path);
        _notify($"Добавлено приложение «{info.DisplayName}».");
        _refresh();
    }

    private void AddFromProcess()
    {
        var dialog = new Dialogs.ProcessPickerDialog { Owner = System.Windows.Application.Current.MainWindow };
        if (dialog.ShowDialog() == true && dialog.SelectedProcess != null)
        {
            AddRunningProcess(dialog.SelectedProcess);
        }
    }

    private void AddFromFile()
    {
        using var dialog = new System.Windows.Forms.OpenFileDialog
        {
            Title = "Выберите исполняемый файл приложения",
            Filter = "Исполняемые файлы (*.exe)|*.exe|Все файлы (*.*)|*.*",
            CheckFileExists = true
        };

        if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK)
        {
            return;
        }

        var path = dialog.FileName;
        var name = System.IO.Path.GetFileNameWithoutExtension(path);
        _core.AddApplication(name, System.IO.Path.GetFileName(path), path);
        _notify($"Добавлено приложение «{name}».");
        _refresh();
    }

    private void Remove(AppRoute? route)
    {
        if (route == null)
        {
            return;
        }

        _core.RemoveApplication(route);
        _notify($"Приложение «{route.DisplayName}» удалено из списка.");
        _refresh();
    }

    private void RevealInExplorer(AppRoute? route)
    {
        if (route == null || string.IsNullOrWhiteSpace(route.ExecutablePath))
        {
            return;
        }

        try
        {
            System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{route.ExecutablePath}\"");
        }
        catch (Exception ex)
        {
            _notify(ex.Message);
        }
    }
}

/// <summary>Правила маршрутизации.</summary>
public sealed class RulesVm : ObservableObject
{
    private readonly AppCore _core;
    private readonly Action<string> _notify;
    private RouteRule? _selected;

    public RulesVm(AppCore core, Action<string> notify)
    {
        _core = core;
        _notify = notify;
        AddCommand = new RelayCommand(Add);
        RemoveCommand = new RelayCommand(Remove);
        DuplicateCommand = new RelayCommand(Duplicate);
        SaveCommand = new RelayCommand(Save);
        MoveUpCommand = new RelayCommand(() => Move(-1));
        MoveDownCommand = new RelayCommand(() => Move(1));
    }

    public ObservableCollection<RouteRule> Items => _core.Rules;

    public RouteRule? Selected
    {
        get => _selected;
        set
        {
            if (Set(ref _selected, value))
            {
                OnPropertyChanged(nameof(HasSelection));
                OnPropertyChanged(nameof(SelectedProtocol));
                OnPropertyChanged(nameof(SelectedTarget));
            }
        }
    }

    public bool HasSelection => Selected != null;

    public ObservableCollection<RouteTargetOption> Targets { get; } = new();

    public List<string> Protocols { get; } = new() { "TCP", "UDP", "TCP + UDP" };

    /// <summary>Протокол выбранного правила (строкой для ComboBox).</summary>
    public string SelectedProtocol
    {
        get => Selected?.Protocol switch
        {
            RuleProtocol.Tcp => "TCP",
            RuleProtocol.Udp => "UDP",
            _ => "TCP + UDP"
        };
        set
        {
            if (Selected == null || string.IsNullOrWhiteSpace(value))
            {
                return;
            }

            Selected.Protocol = value switch
            {
                "TCP" => RuleProtocol.Tcp,
                "UDP" => RuleProtocol.Udp,
                _ => RuleProtocol.Both
            };

            _core.Save();
            OnPropertyChanged();
        }
    }

    /// <summary>Цель выбранного правила.</summary>
    public RouteTargetOption? SelectedTarget
    {
        get
        {
            if (Selected == null)
            {
                return null;
            }

            return Targets.FirstOrDefault(t =>
                       t.Kind == RouteTargetKind.LocalProxy &&
                       string.Equals(t.Id, Selected.TargetId ?? string.Empty, StringComparison.OrdinalIgnoreCase))
                   ?? Targets.FirstOrDefault(t => t.Action == Selected.Action && t.Id == string.Empty)
                   ?? Targets.FirstOrDefault();
        }
        set
        {
            if (Selected == null || value == null)
            {
                return;
            }

            Selected.TargetId = value.Id;
            Selected.Action = value.Action;
            _core.Save();
            OnPropertyChanged();
            Refresh();
        }
    }

    public ICommand AddCommand { get; }

    public ICommand RemoveCommand { get; }

    public ICommand DuplicateCommand { get; }

    public ICommand SaveCommand { get; }

    public ICommand MoveUpCommand { get; }

    public ICommand MoveDownCommand { get; }

    public string ConflictSummary
    {
        get
        {
            var duplicates = _core.Rules
                .GroupBy(r => $"{r.ProcessName}|{r.Addresses}|{r.Domains}|{r.Ports}".ToLowerInvariant())
                .Where(g => g.Count() > 1)
                .Select(g => g.First().Name)
                .ToList();

            return duplicates.Count == 0
                ? "Конфликтов не обнаружено"
                : "Возможные конфликты: " + string.Join(", ", duplicates);
        }
    }

    private void Add()
    {
        var rule = new RouteRule
        {
            Name = $"Правило {_core.Rules.Count + 1}",
            Priority = (_core.Rules.Count + 1) * 10,
            ProcessName = "*",
            Action = RouteAction.Direct
        };

        _core.Rules.Add(rule);
        Selected = rule;
        _notify("Правило добавлено. Задайте процесс, адреса и действие.");
    }

    private void Remove()
    {
        if (Selected == null)
        {
            return;
        }

        _core.Rules.Remove(Selected);
        Selected = null;
        _core.Save();
        Refresh();
    }

    private void Duplicate()
    {
        if (Selected == null)
        {
            return;
        }

        var copy = new RouteRule
        {
            Name = Selected.Name + " (копия)",
            Priority = Selected.Priority + 1,
            ProcessName = Selected.ProcessName,
            ExecutablePath = Selected.ExecutablePath,
            Domains = Selected.Domains,
            Addresses = Selected.Addresses,
            Ports = Selected.Ports,
            Protocol = Selected.Protocol,
            Action = Selected.Action,
            TargetId = Selected.TargetId,
            LocalhostViaProxy = Selected.LocalhostViaProxy,
            IsEnabled = Selected.IsEnabled
        };

        _core.Rules.Add(copy);
        Selected = copy;
        _core.Save();
        Refresh();
    }

    private void Save()
    {
        _core.Save();
        _notify("Правила сохранены.");
        Refresh();
    }

    private void Move(int delta)
    {
        if (Selected == null)
        {
            return;
        }

        var index = _core.Rules.IndexOf(Selected);
        var target = index + delta;

        if (index < 0 || target < 0 || target >= _core.Rules.Count)
        {
            return;
        }

        _core.Rules.Move(index, target);

        var ordered = _core.Rules.OrderBy(r => r.Priority).ToList();
        for (var i = 0; i < ordered.Count; i++)
        {
            ordered[i].Priority = (i + 1) * 10;
        }

        _core.Save();
        Refresh();
    }

    public void Refresh()
    {
        Targets.Clear();
        Targets.Add(new RouteTargetOption { Id = "", Label = "DIRECT", Kind = RouteTargetKind.Direct, Action = RouteAction.Direct });
        Targets.Add(new RouteTargetOption { Id = "", Label = "BLOCK", Kind = RouteTargetKind.Block, Action = RouteAction.Block });

        foreach (var proxy in _core.Proxies)
        {
            var profile = _core.Profiles.FirstOrDefault(p => p.Id == proxy.ProfileId);
            Targets.Add(new RouteTargetOption
            {
                Id = proxy.Id,
                Label = $"{proxy.SchemeLabel} {proxy.Endpoint} · {profile?.Name ?? proxy.ProfileId}",
                Kind = RouteTargetKind.LocalProxy,
                Action = RouteAction.Proxy
            });
        }

        OnPropertyChanged(nameof(Items));
        OnPropertyChanged(nameof(ConflictSummary));
        OnPropertyChanged(nameof(HasSelection));
        System.Windows.Data.CollectionViewSource.GetDefaultView(_core.Rules)?.Refresh();
    }
}

/// <summary>Подписки и группы балансировки.</summary>
public sealed class SubsVm : ObservableObject
{
    private readonly AppCore _core;
    private readonly Action<string> _notify;

    public SubsVm(AppCore core, Action<string> notify)
    {
        _core = core;
        _notify = notify;
        AddCommand = new AsyncRelayCommand(AddAsync);
        RefreshCommand = new AsyncRelayCommand(RefreshOneAsync);
        RefreshAllCommand = new AsyncRelayCommand(RefreshAllAsync);
        RemoveCommand = new RelayCommand(Remove);
        AddGroupCommand = new RelayCommand(AddGroup);
        RemoveGroupCommand = new RelayCommand(RemoveGroup);
    }

    public ObservableCollection<Subscription> Items => _core.Subscriptions;

    public ObservableCollection<ProxyGroup> Groups => _core.Groups;

    public ICommand AddCommand { get; }

    public ICommand RefreshCommand { get; }

    public ICommand RefreshAllCommand { get; }

    public ICommand RemoveCommand { get; }

    public ICommand AddGroupCommand { get; }

    public ICommand RemoveGroupCommand { get; }

    public string EmptyStateText => _core.Subscriptions.Count == 0
        ? "Подписок нет. Вставьте ссылку — профили обновятся автоматически."
        : string.Empty;

    public string MembershipHint
    {
        get
        {
            if (_core.Groups.Count == 0)
            {
                return "Групп нет.";
            }

            return string.Join(", ", _core.Groups.Select(g =>
                $"{g.Name}: {g.ProfileIds.Count(p => _core.Profiles.Any(x => x.Id == p))} узлов"));
        }
    }

    private async Task AddAsync()
    {
        var dialog = new Dialogs.SubscriptionDialog { Owner = System.Windows.Application.Current.MainWindow };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        var result = await _core.AddSubscriptionAsync(dialog.SubscriptionName, dialog.SubscriptionUrl).ConfigureAwait(true);
        _notify(result.Message);
        Refresh();
    }

    private async Task RefreshOneAsync()
    {
        var subscription = _core.Subscriptions.FirstOrDefault();
        if (subscription == null)
        {
            _notify("Подписок нет.");
            return;
        }

        var result = await _core.RefreshSubscriptionAsync(subscription).ConfigureAwait(true);
        _notify(result.Message);
        Refresh();
    }

    private async Task RefreshAllAsync()
    {
        if (_core.Subscriptions.Count == 0)
        {
            _notify("Подписок нет.");
            return;
        }

        foreach (var subscription in _core.Subscriptions.ToList())
        {
            var result = await _core.RefreshSubscriptionAsync(subscription).ConfigureAwait(true);
            _notify(result.Message);
        }

        Refresh();
    }

    private void Remove()
    {
        var subscription = _core.Subscriptions.FirstOrDefault();
        if (subscription == null)
        {
            return;
        }

        _core.Subscriptions.Remove(subscription);
        _core.Save();
        Refresh();
    }

    private void AddGroup()
    {
        var group = new ProxyGroup
        {
            Name = $"AUTO {_core.Groups.Count + 1}",
            Strategy = BalancingStrategy.LowestLatency
        };

        group.ProfileIds.AddRange(_core.Profiles.Take(3).Select(p => p.Id));
        _core.Groups.Add(group);
        _core.Save();
        _notify($"Группа «{group.Name}» создана.");
        Refresh();
    }

    private void RemoveGroup()
    {
        if (_core.Groups.Count == 0)
        {
            return;
        }

        _core.Groups.RemoveAt(_core.Groups.Count - 1);
        _core.Save();
        Refresh();
    }

    public void Refresh()
    {
        OnPropertyChanged(nameof(Items));
        OnPropertyChanged(nameof(Groups));
        OnPropertyChanged(nameof(EmptyStateText));
        OnPropertyChanged(nameof(MembershipHint));
        System.Windows.Data.CollectionViewSource.GetDefaultView(_core.Subscriptions)?.Refresh();
    }
}

/// <summary>Мониторинг активных соединений.</summary>
public sealed class MonitorVm : ObservableObject
{
    private readonly AppCore _core;
    private DateTime _lastRefreshUtc = DateTime.MinValue;

    public MonitorVm(AppCore core)
    {
        _core = core;
    }

    public ObservableCollection<TcpConnectionRow> Connections { get; } = new();

    public string FilterText { get; set; } = string.Empty;

    public string ConnectionCount => Connections.Count.ToString();

    public string Summary =>
        _core.XrayState == ComponentState.Running
            ? $"{Connections.Count} соединений активно"
            : "Сетевое ядро остановлено — статистика недоступна";

    public void Refresh()
    {
        if ((DateTime.UtcNow - _lastRefreshUtc).TotalSeconds < 2)
        {
            return;
        }

        _lastRefreshUtc = DateTime.UtcNow;

        var rows = ProcessNetworkTable.GetConnections()
            .Where(r => r.StateText == "Established" && !r.IsLoopback)
            .Where(r => string.IsNullOrWhiteSpace(FilterText) ||
                        r.ProcessName.Contains(FilterText, StringComparison.OrdinalIgnoreCase) ||
                        r.RemoteAddress.Contains(FilterText, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(r => r.Pid)
            .Take(200)
            .ToList();

        Connections.Clear();
        foreach (var row in rows)
        {
            Connections.Add(row);
        }

        OnPropertyChanged(nameof(ConnectionCount));
        OnPropertyChanged(nameof(Summary));
    }
}

/// <summary>Журналы.</summary>
public sealed class LogsVm : ObservableObject
{
    private readonly AppCore _core;
    private string _search = string.Empty;
    private bool _showDebug;
    private bool _showInfo = true;
    private bool _showWarn = true;
    private bool _showError = true;
    private bool _attached;

    public LogsVm(AppCore core)
    {
        _core = core;
        ClearCommand = new RelayCommand(() => { _core.Log.Clear(); Rebuild(); });
        ExportCommand = new RelayCommand(Export);
        RefreshCommand = new RelayCommand(Rebuild);
    }

    public ObservableCollection<LogEntry> Entries { get; } = new();

    public string Search
    {
        get => _search;
        set
        {
            if (Set(ref _search, value))
            {
                Rebuild();
            }
        }
    }

    public bool ShowDebug
    {
        get => _showDebug;
        set
        {
            if (Set(ref _showDebug, value))
            {
                Rebuild();
            }
        }
    }

    public bool ShowInfo
    {
        get => _showInfo;
        set
        {
            if (Set(ref _showInfo, value))
            {
                Rebuild();
            }
        }
    }

    public bool ShowWarn
    {
        get => _showWarn;
        set
        {
            if (Set(ref _showWarn, value))
            {
                Rebuild();
            }
        }
    }

    public bool ShowError
    {
        get => _showError;
        set
        {
            if (Set(ref _showError, value))
            {
                Rebuild();
            }
        }
    }

    public string StatusLine => $"Записей: {Entries.Count} из {_core.Log.Snapshot().Count}";

    public ICommand ClearCommand { get; }

    public ICommand ExportCommand { get; }

    public ICommand RefreshCommand { get; }

    public void AttachFilter()
    {
        if (_attached)
        {
            return;
        }

        _attached = true;
        _core.Log.EntryAdded += OnEntryAdded;
        Rebuild();
    }

    private void OnEntryAdded(LogEntry entry)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;

        if (dispatcher == null)
        {
            return;
        }

        dispatcher.BeginInvoke(new Action(() =>
        {
            if (Matches(entry))
            {
                Entries.Add(entry);

                while (Entries.Count > 2000)
                {
                    Entries.RemoveAt(0);
                }

                OnPropertyChanged(nameof(StatusLine));
            }
        }));
    }

    private bool Matches(LogEntry entry)
    {
        var levelOk = entry.Level switch
        {
            LogLevel.Debug => ShowDebug,
            LogLevel.Info => ShowInfo,
            LogLevel.Warning => ShowWarn,
            LogLevel.Error or LogLevel.Critical => ShowError,
            _ => true
        };

        if (!levelOk)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(Search))
        {
            return true;
        }

        return entry.Message.Contains(Search, StringComparison.OrdinalIgnoreCase) ||
               entry.Category.ToString().Contains(Search, StringComparison.OrdinalIgnoreCase) ||
               (entry.Detail?.Contains(Search, StringComparison.OrdinalIgnoreCase) ?? false);
    }

    public void Rebuild()
    {
        Entries.Clear();
        foreach (var entry in _core.Log.Snapshot().Where(Matches))
        {
            Entries.Add(entry);
        }

        OnPropertyChanged(nameof(StatusLine));
    }

    private void Export()
    {
        try
        {
            var path = Path.Combine(
                Infrastructure.AppPaths.ReportsDirectory,
                $"logs-{DateTime.Now:yyyyMMdd-HHmmss}.log");

            File.WriteAllText(path, LogService.Format(_core.Log.Snapshot()));
            System.Windows.Clipboard.SetText(path);
            _core.Log.Info(LogCategory.System, $"Журнал экспортирован: {path}");
        }
        catch (Exception ex)
        {
            _core.Log.Error(LogCategory.System, "Не удалось экспортировать журнал.", ex.Message);
        }
    }
}

/// <summary>Безопасность, настройки, диагностика, «О программе».</summary>
public sealed class SystemVm : ObservableObject
{
    private readonly AppCore _core;
    private readonly Action<string> _notify;
    private DiagnosticReport? _report;
    private SecurityEnvironment? _environment;
    private bool _isRunningDiagnostics;

    public SystemVm(AppCore core, Action<string> notify)
    {
        _core = core;
        _notify = notify;
        RunDiagnosticsCommand = new AsyncRelayCommand(RunDiagnosticsAsync);
        ExportReportCommand = new RelayCommand(ExportReport);
        SaveSettingsCommand = new RelayCommand(SaveSettings);
        EngageKillSwitchCommand = new AsyncRelayCommand(EngageKillSwitchAsync);
        DisengageKillSwitchCommand = new AsyncRelayCommand(DisengageKillSwitchAsync);
        TestElevationCommand = new RelayCommand(PreviewElevation);
    }

    public AppSettings Settings => _core.Settings;

    public ObservableCollection<DiagnosticCheck> Checks { get; } = new();

    public DiagnosticReport? Report
    {
        get => _report;
        private set => Set(ref _report, value);
    }

    public bool IsRunningDiagnostics
    {
        get => _isRunningDiagnostics;
        private set => Set(ref _isRunningDiagnostics, value);
    }

    public string ReportSummary => Report == null
        ? "Диагностика ещё не запускалась."
        : $"PASS {Report.PassCount} · WARN {Report.WarnCount} · FAIL {Report.FailCount} · BLOCKED {Report.BlockedCount}";

    public string KillSwitchStateText => _core.KillSwitch.State switch
    {
        KillSwitchState.Active => "Активен",
        KillSwitchState.Ready => "Доступен",
        KillSwitchState.RequiresElevation => "Недоступен (нужны права администратора)",
        KillSwitchState.Error => "Ошибка применения",
        _ => "Не поддерживается"
    };

    public string KillSwitchTone => _core.KillSwitch.State switch
    {
        KillSwitchState.Active => "success",
        KillSwitchState.Ready => "info",
        KillSwitchState.RequiresElevation => "warning",
        KillSwitchState.Error => "error",
        _ => "neutral"
    };

    public string KillSwitchDetail => _core.KillSwitch.LastMessage;

    public string StorageSecurity => _core.Secrets.IsAvailable
        ? $"DPAPI доступен · каталог {Infrastructure.AppPaths.Root}"
        : "DPAPI недоступен — секреты не сохраняются";

    public string RuntimeSecurity =>
        $"Временные конфиги: {Infrastructure.AppPaths.RuntimeDirectory} (ACL: только текущий пользователь)";

    public string LoopbackPolicy =>
        _core.Proxies.All(p => p.ListenAddress is "127.0.0.1" or "::1")
            ? "Все прокси слушают только loopback"
            : "ВНИМАНИЕ: есть прокси не на 127.0.0.1";

    public string LoopbackTone => _core.Proxies.All(p => p.ListenAddress is "127.0.0.1" or "::1") ? "success" : "error";

    public string DirectFallbackPolicy => _core.Settings.AllowDirectFallback
        ? "Разрешён (не рекомендуется)"
        : "Запрещён: неизвестный маршрут не уходит напрямую";

    public string DirectFallbackTone => _core.Settings.AllowDirectFallback ? "warning" : "success";

    public string EnvironmentSummary
    {
        get
        {
            // Снимок окружения собирается в фоне: чтение состояния брандмауэра через netsh
            // не должно блокировать поток интерфейса.
            if (_environment == null)
            {
                return "Сбор сведений об окружении…";
            }

            var env = _environment;
            return $"Windows: {env.WindowsVersion}\nПользователь: {env.UserName}\n" +
                   $"Права администратора: {(env.IsElevated ? "да" : "нет")}\n" +
                   $"Брандмауэр: {env.FirewallSummary}\n" +
                   $"DNS: {string.Join(", ", env.DnsServers.DefaultIfEmpty("нет"))}\n" +
                   $"IPv6: {(env.Ipv6Enabled ? "включён" : "выключен")}\n" +
                   $"DoH (Windows): {(env.DnsOverHttpsEnabled ? "включён" : "выключен")}\n" +
                   $"WinDivert: {(env.WinDivertPresent ? "найден" : "не найден")}";
        }
    }

    /// <summary>Асинхронная загрузка снимка окружения (брандмауэр, DNS, IPv6).</summary>
    public async Task LoadEnvironmentAsync()
    {
        var cli = _core.BridgeCliPath;
        _environment = await Task.Run(() => SecurityEnvironment.Capture(cli)).ConfigureAwait(true);
        OnPropertyChanged(nameof(EnvironmentSummary));
        OnPropertyChanged(nameof(WindowsVersionText));
    }

    public string AppVersion => "0.2.0-alpha";

    public string XrayVersion => _core.XrayVersion;

    public string XrayPath => _core.XrayPath ?? "не найден";

    public string BridgeVersion => _core.BridgeVersion;

    public string BridgePath => _core.BridgeCliPath ?? "не найден";

    public string DataPath => Infrastructure.AppPaths.Root;

    /// <summary>Версия Windows для раздела «О программе» (без блокирующего чтения netsh).</summary>
    public string WindowsVersionText => _environment?.WindowsVersion ?? Environment.OSVersion.VersionString;

    public string LogPath => Infrastructure.AppPaths.LogsDirectory;

    public ObservableCollection<string> RecentReports { get; } = new();

    public ICommand RunDiagnosticsCommand { get; }

    public ICommand ExportReportCommand { get; }

    public ICommand SaveSettingsCommand { get; }

    public ICommand EngageKillSwitchCommand { get; }

    public ICommand DisengageKillSwitchCommand { get; }

    public ICommand TestElevationCommand { get; }

    private void PreviewElevation()
    {
        _notify(_core.IsElevated
            ? "Приложение уже запущено с правами администратора."
            : "Перехват трафика, Kill Switch и правила брандмауэра требуют прав администратора.");
    }

    private async Task RunDiagnosticsAsync()
    {
        IsRunningDiagnostics = true;
        _notify("Диагностика выполняется…");

        try
        {
            Report = await _core.RunDiagnosticsAsync().ConfigureAwait(true);
            await LoadEnvironmentAsync().ConfigureAwait(true);
            Checks.Clear();

            foreach (var check in Report.Checks)
            {
                Checks.Add(check);
            }

            OnPropertyChanged(nameof(ReportSummary));
            _notify($"Диагностика завершена. {ReportSummary}");
        }
        finally
        {
            IsRunningDiagnostics = false;
        }
    }

    private void ExportReport()
    {
        if (Report == null)
        {
            _notify("Сначала запустите диагностику.");
            return;
        }

        try
        {
            var markdown = Report.ToMarkdown(_core.Settings.ScrubSecretsFromReports ? _core.Secrets.Scrub : null);
            var path = Path.Combine(
                Infrastructure.AppPaths.ReportsDirectory,
                $"diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.md");

            File.WriteAllText(path, markdown);
            RecentReports.Add(path);
            _notify($"Отчёт сохранён: {path}");
            _core.Log.Info(LogCategory.HealthCheck, $"Диагностический отчёт сохранён: {path}");
        }
        catch (Exception ex)
        {
            _notify($"Не удалось сохранить отчёт: {ex.Message}");
        }
    }

    private void SaveSettings()
    {
        _core.Save();
        _notify("Настройки сохранены.");
    }

    private async Task EngageKillSwitchAsync()
    {
        var apps = _core.Apps.Where(a => a.Action == RouteAction.Proxy).ToList();

        if (apps.Count == 0)
        {
            _notify("Нет приложений с маршрутом PROXY — блокировать нечего.");
            return;
        }

        var ok = await _core.KillSwitch.EngageAsync(apps).ConfigureAwait(true);
        _notify(_core.KillSwitch.LastMessage);
        Refresh();
    }

    private async Task DisengageKillSwitchAsync()
    {
        await _core.KillSwitch.DisableAsync(_core.Apps).ConfigureAwait(true);
        _notify(_core.KillSwitch.LastMessage);
        Refresh();
    }

    public void Refresh()
    {
        _core.KillSwitch.Probe();

        OnPropertyChanged(nameof(Settings));
        OnPropertyChanged(nameof(KillSwitchStateText));
        OnPropertyChanged(nameof(KillSwitchTone));
        OnPropertyChanged(nameof(KillSwitchDetail));
        OnPropertyChanged(nameof(StorageSecurity));
        OnPropertyChanged(nameof(RuntimeSecurity));
        OnPropertyChanged(nameof(LoopbackPolicy));
        OnPropertyChanged(nameof(LoopbackTone));
        OnPropertyChanged(nameof(DirectFallbackPolicy));
        OnPropertyChanged(nameof(DirectFallbackTone));
        OnPropertyChanged(nameof(EnvironmentSummary));
        OnPropertyChanged(nameof(XrayVersion));
        OnPropertyChanged(nameof(XrayPath));
        OnPropertyChanged(nameof(BridgeVersion));
        OnPropertyChanged(nameof(BridgePath));
        OnPropertyChanged(nameof(ReportSummary));
    }
}

/// <summary>Информация о запущенном процессе для выбора приложения.</summary>
public sealed class RunningProcessInfo
{
    public string DisplayName { get; init; } = string.Empty;

    public string ProcessName { get; init; } = string.Empty;

    public string Path { get; init; } = string.Empty;

    public override string ToString() => DisplayName;
}
