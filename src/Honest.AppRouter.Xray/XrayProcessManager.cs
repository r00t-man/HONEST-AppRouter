using System.Collections.Concurrent;
using System.Diagnostics;
using Honest.AppRouter.Core.Models;
using Honest.AppRouter.Core.Services;
using Honest.AppRouter.Infrastructure;
using Honest.AppRouter.Infrastructure.Security;

namespace Honest.AppRouter.Xray;

/// <summary>Результат проверки конфигурации штатными средствами Xray.</summary>
public sealed class XrayValidation
{
    public bool Success { get; set; }

    public string Output { get; set; } = string.Empty;

    public string Error { get; set; } = string.Empty;
}

/// <summary>Результат запуска ядра.</summary>
public sealed class XrayStartResult
{
    public bool Success { get; set; }

    public string Message { get; set; } = string.Empty;

    public string ConfigPath { get; set; } = string.Empty;

    public int ProcessId { get; set; }

    public List<int> ReadyPorts { get; } = new();
}

/// <summary>
/// Управляет процессом Xray-core: запись конфигурации с ограниченным ACL, проверка
/// штатным «xray run -test», запуск, ожидание готовности inbound-портов и корректная остановка.
/// </summary>
public sealed class XrayProcessManager : IAsyncDisposable
{
    private readonly ILogService _log;
    private readonly ConcurrentQueue<string> _output = new();
    private Process? _process;
    private string? _configPath;

    public XrayProcessManager(ILogService log)
    {
        _log = log;
    }

    public ComponentState State { get; private set; } = ComponentState.Stopped;

    public int? ProcessId => _process is { HasExited: false } ? _process.Id : null;

    public string? ExecutablePath { get; private set; }

    public string? LastError { get; private set; }

    public DateTime? StartedAtUtc { get; private set; }

    public event Action<ComponentState>? StateChanged;

    /// <summary>Последние строки вывода ядра (для журнала XRAY).</summary>
    public IReadOnlyList<string> RecentOutput => _output.ToArray();

    public TimeSpan Uptime => StartedAtUtc.HasValue && State == ComponentState.Running
        ? DateTime.UtcNow - StartedAtUtc.Value
        : TimeSpan.Zero;

    public async Task<XrayValidation> ValidateAsync(string json, string executablePath, CancellationToken cancellationToken = default)
    {
        var result = new XrayValidation();
        var tempPath = Path.Combine(AppPaths.RuntimeDirectory, $"validate-{Guid.NewGuid():N}.json");

        try
        {
            Directory.CreateDirectory(AppPaths.RuntimeDirectory);
            await File.WriteAllTextAsync(tempPath, json, cancellationToken).ConfigureAwait(false);
            await FileAcl.RestrictToCurrentUserAsync(tempPath, cancellationToken).ConfigureAwait(false);

            var run = await ProcessRunner
                .RunAsync(executablePath, new[] { "run", "-test", "-c", tempPath }, 15000, cancellationToken: cancellationToken)
                .ConfigureAwait(false);

            result.Output = run.StandardOutput;
            result.Error = string.IsNullOrWhiteSpace(run.StandardError) ? run.StandardOutput : run.StandardError;

            // Xray печатает "Configuration OK." при успехе и ненулевой код при ошибке.
            result.Success = run.ExitCode == 0 &&
                             (result.Output.Contains("Configuration OK", StringComparison.OrdinalIgnoreCase) ||
                              result.Output.Contains("OK", StringComparison.OrdinalIgnoreCase) ||
                              string.IsNullOrWhiteSpace(result.Output));
        }
        catch (Exception ex)
        {
            result.Success = false;
            result.Error = ex.Message;
        }
        finally
        {
            TryDelete(tempPath);
        }

        return result;
    }

    public async Task<XrayStartResult> StartAsync(
        string json,
        string executablePath,
        IReadOnlyCollection<int> expectedPorts,
        CancellationToken cancellationToken = default)
    {
        var result = new XrayStartResult();

        if (_process is { HasExited: false })
        {
            result.Success = true;
            result.Message = "Ядро уже запущено.";
            result.ProcessId = _process.Id;
            return result;
        }

        if (!File.Exists(executablePath))
        {
            SetState(ComponentState.Error);
            LastError = "Исполняемый файл Xray-core не найден.";
            result.Message = LastError;
            _log.Error(LogCategory.Xray, LastError);
            return result;
        }

        var validation = await ValidateAsync(json, executablePath, cancellationToken).ConfigureAwait(false);
        if (!validation.Success)
        {
            SetState(ComponentState.Error);
            LastError = $"Конфигурация отклонена ядром: {validation.Error}";
            result.Message = LastError;
            _log.Error(LogCategory.Xray, "Проверка конфигурации не пройдена.", validation.Error);
            return result;
        }

        _log.Info(LogCategory.Xray, "Конфигурация проверена штатными средствами Xray.");

        Directory.CreateDirectory(AppPaths.RuntimeDirectory);
        _configPath = Path.Combine(AppPaths.RuntimeDirectory, $"xray-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(_configPath, json, cancellationToken).ConfigureAwait(false);
        await FileAcl.RestrictToCurrentUserAsync(_configPath, cancellationToken).ConfigureAwait(false);
        result.ConfigPath = _configPath;

        try
        {
            SetState(ComponentState.Starting);

            var startInfo = new ProcessStartInfo
            {
                FileName = executablePath,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(executablePath) ?? AppPaths.Root
            };

            startInfo.ArgumentList.Add("run");
            startInfo.ArgumentList.Add("-c");
            startInfo.ArgumentList.Add(_configPath);

            var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
            process.OutputDataReceived += (_, e) => OnOutput(e.Data);
            process.ErrorDataReceived += (_, e) => OnOutput(e.Data);
            process.Exited += (_, _) => OnProcessExited();

            if (!process.Start())
            {
                throw new InvalidOperationException("Не удалось запустить процесс xray.exe.");
            }

            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            _process = process;
            ExecutablePath = executablePath;
            result.ProcessId = process.Id;

            // Ожидание готовности портов.
            var deadline = DateTime.UtcNow.AddSeconds(10);
            var pending = new HashSet<int>(expectedPorts);

            while (pending.Count > 0 && DateTime.UtcNow < deadline && !process.HasExited)
            {
                await Task.Delay(150, cancellationToken).ConfigureAwait(false);

                foreach (var port in pending.ToList())
                {
                    if (await IsListeningAsync(port, cancellationToken).ConfigureAwait(false))
                    {
                        pending.Remove(port);
                        result.ReadyPorts.Add(port);
                    }
                }
            }

            if (process.HasExited)
            {
                SetState(ComponentState.Error);
                LastError = "Xray-core завершился сразу после запуска.";
                result.Message = LastError;
                _log.Error(LogCategory.Xray, LastError, string.Join(Environment.NewLine, RecentOutput.TakeLast(10)));
                return result;
            }

            if (pending.Count > 0)
            {
                LastError = $"Порты не открылись: {string.Join(", ", pending)}";
                _log.Warn(LogCategory.Xray, "Часть inbound-портов не ответила вовремя.", LastError);
                result.Message = LastError;
                SetState(ComponentState.Error);
                return result;
            }

            StartedAtUtc = DateTime.UtcNow;
            LastError = null;
            SetState(ComponentState.Running);

            result.Success = true;
            result.Message = $"Xray-core запущен (PID {process.Id}), портов открыто: {result.ReadyPorts.Count}.";
            _log.Info(LogCategory.Xray, result.Message);
            return result;
        }
        catch (Exception ex)
        {
            SetState(ComponentState.Error);
            LastError = ex.Message;
            result.Message = ex.Message;
            _log.Error(LogCategory.Xray, "Ошибка запуска Xray-core.", ex.Message);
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
                _log.Info(LogCategory.Xray, $"Остановка Xray-core (PID {_process.Id}).");
                _process.Kill(entireProcessTree: true);
                await _process.WaitForExitAsync(new CancellationTokenSource(5000).Token).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _log.Warn(LogCategory.Xray, "Не удалось завершить процесс Xray штатно.", ex.Message);
        }
        finally
        {
            _process?.Dispose();
            _process = null;
            StartedAtUtc = null;
            DeleteConfigFile();
            SetState(ComponentState.Stopped);
        }
    }

    /// <summary>Удаляет временные конфиги (вызывается при выходе из приложения).</summary>
    public void CleanupRuntimeFiles()
    {
        DeleteConfigFile();

        try
        {
            if (Directory.Exists(AppPaths.RuntimeDirectory))
            {
                foreach (var file in Directory.GetFiles(AppPaths.RuntimeDirectory, "*.json"))
                {
                    TryDelete(file);
                }
            }
        }
        catch (Exception ex)
        {
            _log.Warn(LogCategory.Xray, "Не удалось очистить временные файлы конфигурации.", ex.Message);
        }
    }

    private void DeleteConfigFile()
    {
        if (_configPath != null)
        {
            TryDelete(_configPath);
            _configPath = null;
        }
    }

    private void OnOutput(string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return;
        }

        _output.Enqueue(line);
        while (_output.Count > 400)
        {
            _output.TryDequeue(out _);
        }

        var level = line.Contains("error", StringComparison.OrdinalIgnoreCase) ||
                    line.Contains("failed", StringComparison.OrdinalIgnoreCase)
            ? LogLevel.Warning
            : LogLevel.Debug;

        _log.Write(level, LogCategory.Xray, line);
    }

    private void OnProcessExited()
    {
        if (State is ComponentState.Stopping or ComponentState.Stopped)
        {
            return;
        }

        LastError = "Процесс Xray-core завершился.";
        SetState(ComponentState.Error);
        _log.Error(LogCategory.Xray, LastError, string.Join(Environment.NewLine, RecentOutput.TakeLast(6)));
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

    private static async Task<bool> IsListeningAsync(int port, CancellationToken cancellationToken)
    {
        try
        {
            using var client = new System.Net.Sockets.TcpClient();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(400);
            await client.ConnectAsync("127.0.0.1", port, cts.Token).ConfigureAwait(false);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // файл занят — удалим при следующем запуске
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
    }
}
