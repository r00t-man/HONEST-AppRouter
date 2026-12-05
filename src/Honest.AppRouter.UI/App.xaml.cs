using System.Windows;
using System.Windows.Threading;
using Honest.AppRouter.Core.Models;
using Honest.AppRouter.Core.Services;
using Honest.AppRouter.UI.Services;
using Honest.AppRouter.UI.ViewModels;

namespace Honest.AppRouter.UI;

public partial class App : Application
{
    private const string MutexName = @"Global\HONEST.AppRouter.SingleInstance";

    private Mutex? _mutex;
    private AppCore? _core;
    private MainViewModel? _vm;
    private TrayService? _tray;
    private MainWindow? _window;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _mutex = new Mutex(true, MutexName, out var isFirstInstance);

        if (!isFirstInstance)
        {
            MessageBox.Show(
                "HONEST AppRouter уже запущен. Проверьте значок в системном трее.",
                "HONEST AppRouter",
                MessageBoxButton.OK,
                MessageBoxImage.Information);

            Shutdown();
            return;
        }

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            _core?.Log.Write(LogLevel.Critical, LogCategory.System,
                "Необработанное исключение.", args.ExceptionObject?.ToString());
        };

        try
        {
            _core = new AppCore();
            _vm = new MainViewModel(_core);

            _window = new MainWindow(_core, _vm);
            MainWindow = _window;

            _tray = new TrayService(_vm, () => _window.ShowFromTray(), () => _window.RequestExit(stopRouting: true));
            _window.AttachTray(_tray);

            _window.Show();

            await _vm.InitializeAsync();

            _tray.Refresh();

            // Служебный аргумент для проверки вёрстки: Honest.AppRouter.exe --page=profiles
            var pageArgument = e.Args.FirstOrDefault(a =>
                a.StartsWith("--page=", StringComparison.OrdinalIgnoreCase));

            if (pageArgument != null)
            {
                _vm.NavigateTo(pageArgument["--page=".Length..]);
            }

            // Обновление иконки трея при изменении состояния компонентов.
            _core.XrayManager.StateChanged += _ => Dispatcher.BeginInvoke(new Action(() => _tray?.Refresh()));
            _core.BridgeManager.StateChanged += _ => Dispatcher.BeginInvoke(new Action(() => _tray?.Refresh()));
        }
        catch (Exception ex)
        {
            try
            {
                var crashPath = System.IO.Path.Combine(
                    Honest.AppRouter.Infrastructure.AppPaths.Root, "crash.txt");
                System.IO.Directory.CreateDirectory(Honest.AppRouter.Infrastructure.AppPaths.Root);
                System.IO.File.WriteAllText(crashPath, ex.ToString());
            }
            catch
            {
                // диагностика не должна мешать сообщению
            }

            MessageBox.Show(
                $"Не удалось запустить приложение:\n\n{ex.Message}",
                "HONEST AppRouter",
                MessageBoxButton.OK,
                MessageBoxImage.Error);

            Shutdown(1);
        }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        _core?.Log.Write(LogLevel.Critical, LogCategory.System, "Ошибка интерфейса.", e.Exception.ToString());

        MessageBox.Show(
            $"Произошла ошибка интерфейса. Подробности записаны в журнал.\n\n{e.Exception.Message}",
            "HONEST AppRouter",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);

        e.Handled = true;
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        try
        {
            _tray?.Dispose();

            if (_core != null)
            {
                await _core.DisposeAsync();
            }

            _mutex?.ReleaseMutex();
            _mutex?.Dispose();
        }
        catch
        {
            // завершение не должно падать
        }

        base.OnExit(e);
    }
}
