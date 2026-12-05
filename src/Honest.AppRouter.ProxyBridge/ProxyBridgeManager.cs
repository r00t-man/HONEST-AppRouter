using System.Collections.Concurrent;
using System.Diagnostics;
using Honest.AppRouter.Core.Models;
using Honest.AppRouter.Core.Services;
using Honest.AppRouter.Infrastructure;
using Honest.AppRouter.Infrastructure.Security;

namespace Honest.AppRouter.ProxyBridge;

/// <summary>Результат применения профиля ProxyBridge.</summary>
public sealed class ProxyBridgeStartResult
{
    public bool Success { get; set; }

    public bool RequiresElevation { get; set; }

    public string Message { get; set; } = string.Empty;

    public string ProfilePath { get; set; } = string.Empty;

    public int ProcessId { get; set; }
}

/// <summary>
/// Запуск ProxyBridge_CLI.exe с .pbprofile. Перехват трафика требует прав администратора
/// (драйвер WinDivert), поэтому при их отсутствии менеджер честно возвращает RequiresElevation
/// и не имитирует работу.
/// </summary>
public sealed class ProxyBridgeManager : IAsyncDisposable
{
    private readonly ILogService _log;
    private readonly ConcurrentQueue<string> _output = new();
    private Process? _process;
    private string? _profilePath;

    public ProxyBridgeManager(ILogService log)
    {
        _log = log;
    }

    public ComponentState State { get; private set; } = ComponentState.Stopped;

    public string? ExecutablePath { get; private set; }

    public string? LastError { get; private set; }

    public DateTime? StartedAtUtc { get; private set; }

    public event Action<ComponentState>? StateChanged;

    public IReadOnlyList<string> RecentOutput => _output.ToArray();

    public TimeSpan Uptime => StartedAtUtc.HasValue && State == ComponentState.Running
        ? DateTime.UtcNow - StartedAtUtc.Value
        : TimeSpan.Zero;

    public static bool IsElevated
    {
        get
        {
            try
            {
                using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
                var principal = new System.Security.Principal.WindowsPrincipal(identity);
                return principal.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
            }
            catch
            {
                return false;
            }
        }
    }

    public async Task<string?> GetVersionAsync(string cliPath, CancellationToken cancellationToken = default)
    {
        var result = await ProcessRunner
            .RunAsync(cliPath, new[] { "--version" }, 8000, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        if (!result.Success)
        {
            return null;
        }

        // В выводе есть ASCII-баннер: ищем именно номер версии вида V4.3.0.
        var match = System.Text.RegularExpressions.Regex.Match(
            result.Combined,
            @"\bV?\d+\.\d+(\.\d+)?\b");

        return match.Success ? "V" + match.Value.TrimStart('V', 'v') : null;
    }

    public async Task<ProxyBridgeStartResult> StartAsync(
        string profileJson,
        string cliPath,
        CancellationToken cancellationToken = default)
    {
        var result = new ProxyBridgeStartResult();

        if (_process is { HasExited: false })
        {
            result.Success = true;
            result.Message = "ProxyBridge уже запущен.";
            result.ProcessId = _process.Id;
            return result;
        }

        if (!File.Exists(cliPath))
        {
            LastError = "ProxyBridge_CLI.exe не найден.";
            SetState(ComponentState.Unsupported);
            result.Message = LastError;
            _log.Error(LogCategory.ProxyBridge, LastError);
            return result;
        }

        if (!IsElevated)
        {
            LastError = "Для перехвата трафика нужны права администратора (драйвер WinDivert).";
            SetState(ComponentState.Error);
            result.RequiresElevation = true;
            result.Message = LastError;
            _log.Warn(LogCategory.ProxyBridge, LastError);
            return result;
        }

        try
        {
            Directory.CreateDirectory(AppPaths.RuntimeDirectory);
            _profilePath = Path.Combine(AppPaths.RuntimeDirectory, $"routing-{Guid.NewGuid():N}.pbprofile");
            await File.WriteAllTextAsync(_profilePath, profileJson, cancellationToken).ConfigureAwait(false);
            await FileAcl.RestrictToCurrentUserAsync(_profilePath, cancellationToken).ConfigureAwait(false);
            result.ProfilePath = _profilePath;

            var startInfo = new ProcessStartInfo
            {
                FileName = cliPath,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(cliPath) ?? AppPaths.Root
            };

            startInfo.ArgumentList.Add("--profile");
            startInfo.ArgumentList.Add(_profilePath);
            startInfo.ArgumentList.Add("--verbose");
            startInfo.ArgumentList.Add("3");

            var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
            process.OutputDataReceived += (_, e) => OnOutput(e.Data);
            process.ErrorDataReceived += (_, e) => OnOutput(e.Data);
            process.Exited += (_, _) => OnExited();

            if (!process.Start())
            {
                throw new InvalidOperationException("Не удалось запустить ProxyBridge_CLI.exe.");
            }

            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            _process = process;
            ExecutablePath = cliPath;
            result.ProcessId = process.Id;

            SetState(ComponentState.Starting);

            // Даём процессу шанс упасть сразу (например, драйвер не загрузился).
            await Task.Delay(1200, cancellationToken).ConfigureAwait(false);

            if (process.HasExited)
            {
                var tail = string.Join(Environment.NewLine, RecentOutput.TakeLast(6));
                LastError = $"ProxyBridge завершился с кодом {process.ExitCode}.";
                if (tail.Contains("admin", StringComparison.OrdinalIgnoreCase) ||
                    tail.Contains("elevat", StringComparison.OrdinalIgnoreCase) ||
                    tail.Contains("access", StringComparison.OrdinalIgnoreCase))
                {
                    result.RequiresElevation = true;
                    LastError = "ProxyBridge требует запуска от администратора.";
                }

                SetState(ComponentState.Error);
                result.Message = LastError;
                _log.Error(LogCategory.ProxyBridge, LastError, tail);
                return result;
            }

            StartedAtUtc = DateTime.UtcNow;
            LastError = null;
            SetState(ComponentState.Running);
            result.Success = true;
            result.Message = $"Маршрутизация ProxyBridge запущена (PID {process.Id}).";
            _log.Info(LogCategory.ProxyBridge, result.Message);
            return result;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            SetState(ComponentState.Error);
            result.Message = ex.Message;
            _log.Error(LogCategory.ProxyBridge, "Ошибка запуска ProxyBridge.", ex.Message);
            return result;
        }
    }

    public async Task StopAsync()
    {
        SetState(ComponentState.Stopping);

        try
        {
            if (_process is { HasExited: false })
            {
                _log.Info(LogCategory.ProxyBridge, $"Остановка ProxyBridge (PID {_process.Id}).");
                _process.Kill(entireProcessTree: true);
                await _process.WaitForExitAsync(new CancellationTokenSource(5000).Token).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _log.Warn(LogCategory.ProxyBridge, "Не удалось остановить ProxyBridge штатно.", ex.Message);
        }
        finally
        {
            _process?.Dispose();
            _process = null;
            StartedAtUtc = null;

            if (_profilePath != null)
            {
                try
                {
                    if (File.Exists(_profilePath)) File.Delete(_profilePath);
                }
                catch
                {
                    // удалим при следующем запуске
                }

                _profilePath = null;
            }

            SetState(ComponentState.Stopped);
        }
    }

    private void OnOutput(string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return;
        }

        _output.Enqueue(line);
        while (_output.Count > 500)
        {
            _output.TryDequeue(out _);
        }

        var level = line.Contains("error", StringComparison.OrdinalIgnoreCase) ||
                    line.Contains("fail", StringComparison.OrdinalIgnoreCase) ||
                    line.Contains("block", StringComparison.OrdinalIgnoreCase)
            ? LogLevel.Warning
            : LogLevel.Debug;

        _log.Write(level, LogCategory.ProxyBridge, line);
    }

    private void OnExited()
    {
        if (State is ComponentState.Stopping or ComponentState.Stopped)
        {
            return;
        }

        LastError = "ProxyBridge завершился.";
        SetState(ComponentState.Error);
        _log.Error(LogCategory.ProxyBridge, LastError);
    }

    private void SetState(ComponentState state)
    {
        if (State == state)
        {
            return;
        }

        State = state;
        StateChanged?.Invoke(state);
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
    }
}
