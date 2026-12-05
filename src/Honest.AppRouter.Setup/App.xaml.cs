using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Threading;
using System.Windows;

namespace Honest.AppRouter.Setup;

public partial class App : Application
{
    private static readonly string CrashLog = Path.Combine(Path.GetTempPath(), "har-cyber-crash.log");

    private static void LogCrash(string source, Exception? ex)
    {
        try
        {
            File.AppendAllText(CrashLog, $"[{DateTime.Now:HH:mm:ss}] {source}: {ex}\r\n\r\n");
        }
        catch
        {
            // журнал недоступен
        }
    }
    /// <summary>Тестовый режим: без UAC, установка в %TEMP% с /PRIVILEGESREQUIRED=lowest.</summary>
    public static bool TestMode => Environment.GetEnvironmentVariable("HAR_CYBER_TEST") == "1";

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += (_, args) =>
        {
            LogCrash("dispatcher", args.Exception);
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) => LogCrash("domain", args.ExceptionObject as Exception);

        // В сессиях без интерактивного рабочего стола (например, при автоматическом захвате
        // скриншотов) аппаратный рендер WPF недоступен — переключаемся на программный.
        if (Environment.GetEnvironmentVariable("HAR_CYBER_SOFTWARE") == "1"
            || (e.Args ?? Array.Empty<string>()).Any(a => a.Equals("--capture", StringComparison.OrdinalIgnoreCase)))
        {
            System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        }

        var args = e.Args ?? Array.Empty<string>();
        var elevatedMarker = args.Any(a => a.Equals("--elevated", StringComparison.OrdinalIgnoreCase));
        var silent = args.Any(a => a.Equals("/VERYSILENT", StringComparison.OrdinalIgnoreCase)
                                   || a.Equals("/SILENT", StringComparison.OrdinalIgnoreCase));

        var isAdmin = IsAdministrator();

        // Режим движка: пользователь запустил установщик со стандартными ключами Inno —
        // работаем без собственного интерфейса и пробрасываем аргументы ядру.
        if (silent)
        {
            if (!isAdmin && !TestMode)
            {
                RelaunchElevated(args.Where(a => !a.Equals("--elevated", StringComparison.OrdinalIgnoreCase)).ToArray(), engine: true);
                Shutdown(0);
                return;
            }

            var code = RunEngineAsync(args).GetAwaiter().GetResult();
            Shutdown(code);
            return;
        }

        if (!isAdmin && !elevatedMarker && !TestMode)
        {
            RelaunchElevated(new[] { "--elevated" }, engine: false);
            Shutdown(0);
            return;
        }

        var captureIndex = Array.FindIndex(args, a => a.Equals("--capture", StringComparison.OrdinalIgnoreCase));

        if (captureIndex >= 0 && captureIndex + 1 < args.Length)
        {
            var directory = args[captureIndex + 1];
            var captureWindow = new MainWindow(TestMode, standalone: true);
            MainWindow = captureWindow;

            captureWindow.Dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    await captureWindow.RunCaptureAsync(directory).ConfigureAwait(true);
                }
                catch (Exception ex)
                {
                    LogCrash("capture", ex);
                }
                finally
                {
                    Shutdown(0);
                }
            });

            return;
        }

        var previewIndex = Array.FindIndex(args, a => a.Equals("--preview", StringComparison.OrdinalIgnoreCase));

        if (previewIndex >= 0)
        {
            var previewPage = 0;

            if (previewIndex + 1 < args.Length)
            {
                int.TryParse(args[previewIndex + 1], out previewPage);
            }

            var previewWindow = new MainWindow(TestMode);
            MainWindow = previewWindow;
            previewWindow.Show();
            previewWindow.EnterPreview(previewPage);
            return;
        }

        var window = new MainWindow(TestMode);
        MainWindow = window;
        window.Show();
    }

    private static async System.Threading.Tasks.Task<int> RunEngineAsync(string[] args)
    {
        var runner = new SetupRunner();

        try
        {
            return await runner.RunRawAsync(args, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            runner.Cleanup();
        }
    }

    private void RelaunchElevated(string[] args, bool engine)
    {
        try
        {
            var info = new ProcessStartInfo
            {
                FileName = Environment.ProcessPath!,
                UseShellExecute = true,
                Verb = "runas"
            };

            foreach (var argument in args)
            {
                info.ArgumentList.Add(argument);
            }

            Process.Start(info);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                "Для установки требуются права администратора.\n\n" + ex.Message,
                "HONEST AppRouter Setup", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);
        return principal.IsInRole(WindowsBuiltInRole.Administrator);
    }
}
