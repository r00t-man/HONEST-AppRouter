using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using System.Windows.Threading;
using Honest.AppRouter.Core.Models;
using Honest.AppRouter.Core.Net;
using Honest.AppRouter.Core.Parsing;
using Honest.AppRouter.Core.Services;
using Honest.AppRouter.Network;
using Honest.AppRouter.UI.Services;
using Honest.AppRouter.UI.Mvvm;
using Honest.AppRouter.Xray;

namespace Honest.AppRouter.UI.ViewModels;

/// <summary>Пункт бокового меню.</summary>
public sealed class NavEntry
{
    public string Key { get; init; } = string.Empty;

    public string Title { get; init; } = string.Empty;

    public string Subtitle { get; init; } = string.Empty;

    public string Glyph { get; init; } = "\uE80F";

    public bool IsHeader { get; init; }

    public bool IsBadgeVisible { get; init; }
}

/// <summary>Главная модель представления: навигация, шапка и команды приложения.</summary>
public sealed class MainViewModel : ObservableObject
{
    private readonly AppCore _core;
    private DispatcherTimer? _timer;
    private bool _tickBusy;
    private DateTime _lastStatsUtc = DateTime.MinValue;
    private string _notification = string.Empty;
    private DateTime _notificationUtc = DateTime.MinValue;
    private int _selectedIndex;

    public MainViewModel(AppCore core)
    {
        _core = core;

        Overview = new OverviewVm(core);
        ProfilesPage = new ProfilesVm(core, Notify);
        ProxiesPage = new ProxiesVm(core, Notify);
        AppsPage = new AppsVm(core, Notify, RefreshAll);
        RulesPage = new RulesVm(core, Notify);
        SubsPage = new SubsVm(core, Notify);
        MonitorPage = new MonitorVm(core);
        LogsPage = new LogsVm(core);
        SystemPage = new SystemVm(core, Notify);

        NavItems = new ObservableCollection<NavEntry>(new[]
        {
            new NavEntry { Key = "group-main", Title = "ОСНОВНОЕ", IsHeader = true },
            new NavEntry { Key = "overview", Title = "Обзор", Subtitle = "Состояние системы и трафик", Glyph = "\uE80F" },
            new NavEntry { Key = "profiles", Title = "VPN-профили", Subtitle = "Импорт и проверка подключений", Glyph = "\uE705" },
            new NavEntry { Key = "proxies", Title = "Локальные прокси", Subtitle = "SOCKS5 и HTTP inbound", Glyph = "\uE774" },
            new NavEntry { Key = "apps", Title = "Приложения", Subtitle = "Какое приложение куда идёт", Glyph = "\uE71D" },
            new NavEntry { Key = "rules", Title = "Правила маршрутизации", Subtitle = "Приоритеты, домены, порты", Glyph = "\uE71C" },

            new NavEntry { Key = "group-manage", Title = "УПРАВЛЕНИЕ", IsHeader = true },
            new NavEntry { Key = "subscriptions", Title = "Подписки", Subtitle = "Обновление и откат", Glyph = "\uE71B" },
            new NavEntry { Key = "balancing", Title = "Балансировка", Subtitle = "Группы и failover", Glyph = "\uE8AB" },
            new NavEntry { Key = "monitoring", Title = "Мониторинг", Subtitle = "Активные соединения", Glyph = "\uE9D9" },
            new NavEntry { Key = "logs", Title = "Журналы", Subtitle = "События и ошибки", Glyph = "\uE81C" },

            new NavEntry { Key = "group-system", Title = "СИСТЕМА", IsHeader = true },
            new NavEntry { Key = "security", Title = "Безопасность", Subtitle = "Fail-closed, DNS, утечки", Glyph = "\uE72E" },
            new NavEntry { Key = "settings", Title = "Настройки", Subtitle = "Ядро, проверки, журналы", Glyph = "\uE713" },
            new NavEntry { Key = "diagnostics", Title = "Диагностика", Subtitle = "Проверки и отчёт", Glyph = "\uE9D9" },
            new NavEntry { Key = "about", Title = "О программе", Subtitle = "Версии и лицензии", Glyph = "\uE946" }
        });

        SelectedIndex = 1;

        ToggleRoutingCommand = new AsyncRelayCommand(ToggleRoutingAsync);
        ToggleBridgeCommand = new AsyncRelayCommand(ToggleBridgeAsync);
        StartAllProfilesCommand = new AsyncRelayCommand(() => AllProfilesAsync(true));
        StopAllProfilesCommand = new AsyncRelayCommand(() => AllProfilesAsync(false));
        StartCoreCommand = new AsyncRelayCommand(StartCoreAsync);
        StopCoreCommand = new AsyncRelayCommand(StopCoreAsync);
        ToggleSidebarCommand = new RelayCommand(() => IsSidebarCollapsed = !IsSidebarCollapsed);
        RefreshCommand = new RelayCommand(RefreshAll);
        ShowLogsCommand = new RelayCommand(() => NavigateTo("logs"));
        ImportVlessCommand = new AsyncRelayCommand(ImportVlessAsync);
        ImportFromFileCommand = new AsyncRelayCommand(ImportFromFileAsync);
        CopyTextCommand = new RelayCommand(parameter => CopyText(parameter as string));
        OpenDataFolderCommand = new RelayCommand(OpenDataFolder);
        RestartElevatedCommand = new RelayCommand(RestartElevated);
        CopyVlessCommand = new RelayCommand(parameter => CopyText(parameter as VlessProfile is { } p ? VlessUriParser.ToUri(p) : null));
    }

    public AppCore Core => _core;

    public OverviewVm Overview { get; }

    public ProfilesVm ProfilesPage { get; }

    public ProxiesVm ProxiesPage { get; }

    public AppsVm AppsPage { get; }

    public RulesVm RulesPage { get; }

    public SubsVm SubsPage { get; }

    public MonitorVm MonitorPage { get; }

    public LogsVm LogsPage { get; }

    public SystemVm SystemPage { get; }

    public ObservableCollection<NavEntry> NavItems { get; }

    // --- Навигация ---
    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            if (!Set(ref _selectedIndex, value))
            {
                return;
            }

            OnPropertyChanged(nameof(PageTitle));
            OnPropertyChanged(nameof(PageSubtitle));
            OnPropertyChanged(nameof(CurrentPageKey));
            OnPropertyChanged(nameof(CurrentNavItem));
            _core.Log.Write(LogLevel.Debug, LogCategory.System, $"Открыт раздел «{PageTitle}».");
        }
    }

    public NavEntry? CurrentNavItem =>
        SelectedIndex >= 0 && SelectedIndex < NavItems.Count ? NavItems[SelectedIndex] : null;

    public string PageTitle => CurrentNavItem?.Title ?? "HONEST AppRouter";

    public string PageSubtitle => CurrentNavItem?.Subtitle ?? string.Empty;

    public string CurrentPageKey => CurrentNavItem?.Key ?? "overview";

    private bool _isSidebarCollapsed;

    public bool IsSidebarCollapsed
    {
        get => _isSidebarCollapsed;
        set
        {
            if (Set(ref _isSidebarCollapsed, value))
            {
                OnPropertyChanged(nameof(SidebarToggleGlyph));
                _core.Settings.SidebarState = value ? "collapsed" : "expanded";
                _core.Save();
            }
        }
    }

    public string SidebarToggleGlyph => IsSidebarCollapsed ? "\uE76C" : "\uE76B";

    // --- Шапка ---
    public string XrayBadgeText => $"Xray-core: {_core.XrayStateText}";

    public string XrayBadgeTone => _core.XrayStateTone;

    public string BridgeBadgeText => $"ProxyBridge: {_core.BridgeStateText}";

    public string BridgeBadgeTone => _core.BridgeStateTone;

    public string SystemBadgeText => RoutingActive
        ? "Маршрутизация включена"
        : _core.XrayState == ComponentState.Running
            ? "Ядро готово, перехват выключен"
            : "Маршрутизация выключена";

    public string SystemBadgeTone => RoutingActive ? "success" : _core.XrayState == ComponentState.Running ? "info" : "neutral";

    public bool RoutingActive => _core.RoutingActive;

    public bool CoreRunning => _core.XrayState == ComponentState.Running;

    public string RoutingButtonText => RoutingActive ? "Остановить маршрутизацию" : "Запустить маршрутизацию";

    public string ElevationBadgeText => _core.IsElevated ? "Права администратора" : "Требуются права администратора";

    public string ElevationBadgeTone => _core.IsElevated ? "success" : "warning";

    public bool NeedsElevation => !_core.IsElevated;

    public string UptimeText
    {
        get
        {
            var uptime = _core.XrayManager.Uptime;
            if (uptime == TimeSpan.Zero)
            {
                return "не запущено";
            }

            return $"{(int)uptime.TotalHours:00}:{uptime.Minutes:00}:{uptime.Seconds:00}";
        }
    }

    public string FooterVersion => "HONEST AppRouter v0.2.0-alpha";

    public string FooterXray => $"Xray-core {_core.XrayVersion}";

    public string FooterBridge => $"ProxyBridge {_core.BridgeVersion}";

    public string FooterCoreState => _core.XrayStateText;

    public string Notification
    {
        get => _notification;
        private set
        {
            if (Set(ref _notification, value))
            {
                OnPropertyChanged(nameof(HasNotification));
            }
        }
    }

    public bool HasNotification => !string.IsNullOrWhiteSpace(Notification);

    /// <summary>Сообщение в строку уведомлений (вызывается страницами).</summary>
    public void Notify(string message)
    {
        Notification = message;
        _notificationUtc = DateTime.Now;
    }

    // --- Команды ---
    public ICommand ToggleBridgeCommand { get; }

    public ICommand StartAllProfilesCommand { get; }

    public ICommand StopAllProfilesCommand { get; }

    public string BridgeButtonText => _core.BridgeState == ComponentState.Running
        ? "Остановить перехват"
        : "Включить перехват приложений";

    public string ProfilesSummary => $"Профилей: {_core.Profiles.Count} · прокси включено: {_core.Proxies.Count(p => p.IsEnabled)}";
    public ICommand ToggleRoutingCommand { get; }

    public ICommand StartCoreCommand { get; }

    public ICommand StopCoreCommand { get; }

    public ICommand ToggleSidebarCommand { get; }

    public ICommand RefreshCommand { get; }

    public ICommand ShowLogsCommand { get; }

    public ICommand ImportVlessCommand { get; }

    public ICommand ImportFromFileCommand { get; }

    public ICommand CopyTextCommand { get; }

    public ICommand CopyVlessCommand { get; }

    public ICommand OpenDataFolderCommand { get; }

    public ICommand RestartElevatedCommand { get; }

    // --- Жизненный цикл ---
    public async Task InitializeAsync()
    {
        Notification = "Инициализация…";
        await _core.InitializeAsync().ConfigureAwait(true);

        if (_core.Settings.SidebarState == "collapsed")
        {
            _isSidebarCollapsed = true;
        }

        LogsPage.AttachFilter();
        RefreshAll();

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += async (_, _) => await TickAsync().ConfigureAwait(true);
        _timer.Start();

        Notification = _core.XrayPath == null
            ? "Xray-core не найден — укажите путь в настройках"
            : $"Готово. Xray-core {_core.XrayVersion}";
        _notificationUtc = DateTime.Now;
    }

    private async Task TickAsync()
    {
        if (_tickBusy)
        {
            return;
        }

        _tickBusy = true;

        try
        {
            // Статистика ядра — не чаще раза в 1.5 с, чтобы не плодить процессы.
            if (_core.XrayState == ComponentState.Running &&
                _core.XrayPath != null &&
                (DateTime.UtcNow - _lastStatsUtc).TotalSeconds >= 1.5)
            {
                _lastStatsUtc = DateTime.UtcNow;
                var snapshot = await _core.StatsClient
                    .QueryAsync(_core.XrayPath, _core.Settings.XrayApiPort)
                    .ConfigureAwait(true);

                _core.LastStats = snapshot;

                if (snapshot.Success)
                {
                    var connections = await Task.Run(() => ProcessNetworkTable.CountEstablishedByProcess())
                        .ConfigureAwait(true);

                    _core.Meter.Add(
                        snapshot.TotalDownlink,
                        snapshot.TotalUplink,
                        connections.Values.Sum());

                    Overview.ApplySnapshot(snapshot);
                }
                else
                {
                    Overview.ApplyNoData(snapshot.Error);
                }
            }

            Overview.Refresh();
            MonitorPage.Refresh();
            OnPropertyChanged(nameof(UptimeText));
            OnPropertyChanged(nameof(RoutingActive));
            OnPropertyChanged(nameof(CoreRunning));
            OnPropertyChanged(nameof(RoutingButtonText));
            OnPropertyChanged(nameof(SystemBadgeText));
            OnPropertyChanged(nameof(SystemBadgeTone));
            OnPropertyChanged(nameof(XrayBadgeText));
            OnPropertyChanged(nameof(XrayBadgeTone));
            OnPropertyChanged(nameof(BridgeBadgeText));
            OnPropertyChanged(nameof(BridgeBadgeTone));
            OnPropertyChanged(nameof(FooterCoreState));
        }
        catch (Exception ex)
        {
            _core.Log.Error(LogCategory.System, "Ошибка фонового обновления.", ex.Message);
        }
        finally
        {
            _tickBusy = false;
        }
    }

    public void RefreshAll()
    {
        Overview.Refresh();
        ProfilesPage.Refresh();
        ProxiesPage.Refresh();
        AppsPage.Refresh();
        RulesPage.Refresh();
        SubsPage.Refresh();
        MonitorPage.Refresh();
        SystemPage.Refresh();

        OnPropertyChanged(nameof(XrayBadgeText));
        OnPropertyChanged(nameof(XrayBadgeTone));
        OnPropertyChanged(nameof(BridgeBadgeText));
        OnPropertyChanged(nameof(BridgeBadgeTone));
        OnPropertyChanged(nameof(SystemBadgeText));
        OnPropertyChanged(nameof(SystemBadgeTone));
        OnPropertyChanged(nameof(RoutingActive));
        OnPropertyChanged(nameof(RoutingButtonText));
        OnPropertyChanged(nameof(ElevationBadgeText));
        OnPropertyChanged(nameof(ElevationBadgeTone));
        OnPropertyChanged(nameof(NeedsElevation));
        OnPropertyChanged(nameof(FooterXray));
        OnPropertyChanged(nameof(FooterBridge));
    }

    public void NavigateTo(string key)
    {
        var index = NavItems.ToList().FindIndex(n => n.Key == key);
        if (index >= 0)
        {
            SelectedIndex = index;
        }
    }

    private async Task ToggleRoutingAsync()
    {
        OperationResult result;

        if (RoutingActive)
        {
            await _core.StopRoutingAsync().ConfigureAwait(true);
            result = OperationResult.Ok("Маршрутизация остановлена.");
        }
        else
        {
            result = await _core.StartRoutingAsync().ConfigureAwait(true);
        }

        Notification = result.Message;
        ShowWarnings(result);
        RefreshAll();
    }

    private async Task ToggleBridgeAsync()
    {
        if (_core.BridgeState == ComponentState.Running)
        {
            await _core.StopRoutingAsync().ConfigureAwait(true);
            Notify("Перехват трафика приложений остановлен.");
        }
        else
        {
            var result = await _core.StartRoutingAsync().ConfigureAwait(true);
            Notify(result.Message);
        }

        RefreshAll();
    }

    private async Task AllProfilesAsync(bool running)
    {
        var result = await _core.SetAllProfilesRunningAsync(running).ConfigureAwait(true);
        Notify(result.Message);
        RefreshAll();
    }
    private async Task StartCoreAsync()
    {
        var result = await _core.StartCoreAsync().ConfigureAwait(true);
        Notification = result.Message;
        RefreshAll();
    }

    private async Task StopCoreAsync()
    {
        await _core.StopCoreAsync().ConfigureAwait(true);
        Notification = "Сетевое ядро остановлено.";
        RefreshAll();
    }

    private async Task ImportVlessAsync()
    {
        var dialog = new Dialogs.ImportVlessDialog { Owner = System.Windows.Application.Current.MainWindow };
        var ok = dialog.ShowDialog();

        if (ok != true)
        {
            await Task.CompletedTask;
            return;
        }

        var result = _core.ImportVless(dialog.LinksText, dialog.CreateProxies);
        Notify(result.Message);
        ShowWarnings(result);
        RefreshAll();
        NavigateTo("profiles");
    }

    private async Task ImportFromFileAsync()
    {
        using var dialog = new System.Windows.Forms.OpenFileDialog
        {
            Title = "Импорт списка VLESS-ссылок",
            Filter = "Текстовые файлы (*.txt)|*.txt|Все файлы (*.*)|*.*"
        };

        if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK)
        {
            return;
        }

        string text;
        try
        {
            text = await File.ReadAllTextAsync(dialog.FileName).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Notification = $"Не удалось прочитать файл: {ex.Message}";
            return;
        }

        var result = _core.ImportVless(text, createProxies: true);
        Notification = result.Message;
        ShowWarnings(result);
        RefreshAll();
        NavigateTo("profiles");
    }

    private void ShowWarnings(OperationResult result)
    {
        if (result.Warnings.Count == 0)
        {
            return;
        }

        foreach (var warning in result.Warnings.Take(20))
        {
            _core.Log.Warn(LogCategory.System, warning);
        }

        Notification = $"{result.Message} Предупреждений: {result.Warnings.Count} (см. журнал).";
    }

    private void CopyText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        try
        {
            System.Windows.Clipboard.SetText(text);
            Notification = $"Скопировано: {text}";
        }
        catch (Exception ex)
        {
            Notification = $"Буфер обмена недоступен: {ex.Message}";
        }
    }

    private void OpenDataFolder()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = Infrastructure.AppPaths.Root,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            Notification = ex.Message;
        }
    }

    private void RestartElevated()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (exe == null)
            {
                return;
            }

            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = exe,
                UseShellExecute = true,
                Verb = "runas"
            });

            System.Windows.Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            Notification = $"Повышение прав отклонено: {ex.Message}";
        }
    }
}
