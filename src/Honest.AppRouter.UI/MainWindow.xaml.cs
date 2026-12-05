using System.Windows;
using Honest.AppRouter.UI.Services;
using Honest.AppRouter.UI.ViewModels;

namespace Honest.AppRouter.UI;

public partial class MainWindow : Window
{
    private readonly AppCore _core;
    private readonly MainViewModel _vm;
    private TrayService? _tray;
    private bool _exitRequested;

    public MainWindow(AppCore core, MainViewModel vm)
    {
        _core = core;
        _vm = vm;

        InitializeComponent();
        DataContext = vm;

        SourceInitialized += (_, _) => WindowTheme.ApplyDarkTitleBar(this);
        Loaded += OnLoaded;
        Closing += OnClosing;
    }

    public void AttachTray(TrayService tray) => _tray = tray;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_core.Settings.StartMinimized)
        {
            WindowState = WindowState.Minimized;
            Hide();
        }
    }

    /// <summary>Показать окно из трея.</summary>
    public void ShowFromTray()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_exitRequested)
        {
            return;
        }

        var minimizeToTray = _core.Settings.MinimizeToTrayOnClose;

        if (_core.RoutingActive && _core.Settings.ConfirmExitWithActiveRouting)
        {
            var answer = MessageBox.Show(
                this,
                "Маршрутизация включена. Свернуть приложение в трей, не останавливая перехват?\n\n" +
                "«Да» — свернуть в трей.\n«Нет» — остановить маршрутизацию и выйти.",
                "HONEST AppRouter",
                MessageBoxButton.YesNoCancel,
                MessageBoxImage.Question);

            if (answer == MessageBoxResult.Cancel)
            {
                e.Cancel = true;
                return;
            }

            if (answer == MessageBoxResult.Yes)
            {
                e.Cancel = true;
                Hide();
                _tray?.ShowBalloon("HONEST AppRouter", "Приложение свёрнуто в трей, маршрутизация продолжает работать.");
                return;
            }

            _exitRequested = true;
            e.Cancel = true;
            RequestExit(stopRouting: true);
            return;
        }

        if (minimizeToTray)
        {
            e.Cancel = true;
            Hide();
            _tray?.ShowBalloon("HONEST AppRouter", "Приложение продолжает работать в трее.");
            return;
        }

        _exitRequested = true;
    }

    /// <summary>Корректный выход: остановка компонентов, удаление временных файлов.</summary>
    public async void RequestExit(bool stopRouting)
    {
        try
        {
            if (stopRouting)
            {
                await _core.StopRoutingAsync();
                await _core.StopCoreAsync();
            }
        }
        catch
        {
            // выход должен состояться в любом случае
        }
        finally
        {
            _tray?.Dispose();
            _exitRequested = true;
            System.Windows.Application.Current.Shutdown();
        }
    }
}
