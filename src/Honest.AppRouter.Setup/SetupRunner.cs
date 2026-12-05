using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Honest.AppRouter.Setup;

/// <summary>
/// Запускает встроенное ядро установки (Inno Setup) в тихом режиме и транслирует реальный прогресс.
///
/// IPC: ядро пишет каждое событие в ОТДЕЛЬНЫЙ файл evt-NNNNN.txt в каталоге /STATUSDIR.
/// Уникальные имена исключают sharing violation: писатель создаёт новый файл, читатель
/// никогда не открывает тот же дескриптор. Чтение — с повтором при временной недоступности.
/// </summary>
public sealed class SetupRunner
{
    private const string EventPattern = "evt-*.txt";

    private readonly string _statusDir;
    private readonly string _corePath;
    private int _processedEvent;
    private int _sharingRetries;

    public event Action<int>? ProgressChanged;
    public event Action<string>? StageChanged;
    public event Action<string, string>? CheckReported;
    public event Action<string>? Diagnostic;

    public SetupRunner()
    {
        _corePath = ExtractCore();
        _statusDir = Path.Combine(Path.GetDirectoryName(_corePath)!, "status");
        Directory.CreateDirectory(_statusDir);
    }

    public string CorePath => _corePath;

    public string StatusDirectory => _statusDir;

    public int SharingRetries => _sharingRetries;

    private static string ExtractCore()
    {
        var directory = Path.Combine(Path.GetTempPath(), "honest-cyber-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(directory);
        var target = Path.Combine(directory, "setup-core.exe");

        var assembly = Assembly.GetExecutingAssembly();
        using var stream = assembly.GetManifestResourceStream("setup-core.exe")
            ?? throw new InvalidOperationException("Встроенное ядро установки не найдено в сборке.");

        using var file = File.Create(target);
        stream.CopyTo(file);

        return target;
    }

    public sealed class SetupOptions
    {
        public string InstallDirectory { get; set; } = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "HONEST", "AppRouter");

        public List<string> Components { get; } = new() { "main", "proxybridge" };

        public List<string> Tasks { get; } = new();

        public bool PrivilegesLowest { get; set; }

        public string LogPath { get; set; } = Path.Combine(Path.GetTempPath(), "honest-approuter-install.log");
    }

    public async Task<int> RunAsync(SetupOptions options, CancellationToken cancellationToken)
    {
        var arguments = new List<string>
        {
            "/VERYSILENT",
            "/SUPPRESSMSGBOXES",
            "/NORESTART",
            "/NOCANCEL",                 // отмена на этапе записи системных файлов небезопасна
            $"/LOG={options.LogPath}",
            $"/DIR={options.InstallDirectory}",
            $"/COMPONENTS={string.Join(',', options.Components)}",
            $"/STATUSDIR={_statusDir}",
            "/LANG=russian"
        };

        if (options.Tasks.Count > 0)
        {
            arguments.Add($"/TASKS={string.Join(',', options.Tasks)}");
        }

        if (options.PrivilegesLowest)
        {
            arguments.Add("/PRIVILEGESREQUIRED=lowest");
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = _corePath,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(_corePath)!
        };

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        Diagnostic?.Invoke($"{Path.GetFileName(_corePath)} {string.Join(' ', arguments)}");

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Не удалось запустить ядро установки.");

        using var readerCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var reader = Task.Run(() => ReadLoopAsync(process, readerCancellation.Token), CancellationToken.None);

        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        readerCancellation.Cancel();

        try
        {
            await reader.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // штатное завершение чтения
        }

        ReadEvents();

        return process.ExitCode;
    }

    /// <summary>Проброс аргументов ядру «как есть» (режим /VERYSILENT и совместимые ключи Inno).</summary>
    public async Task<int> RunRawAsync(IEnumerable<string> arguments, CancellationToken cancellationToken)
    {
        var list = arguments.ToList();

        if (!list.Any(a => a.StartsWith("/STATUSDIR=", StringComparison.OrdinalIgnoreCase)))
        {
            list.Add($"/STATUSDIR={_statusDir}");
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = _corePath,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(_corePath)!
        };

        foreach (var argument in list)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Не удалось запустить ядро установки.");

        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        return process.ExitCode;
    }

    private async Task ReadLoopAsync(Process process, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            ReadEvents();

            if (process.HasExited)
            {
                return;
            }

            try
            {
                await Task.Delay(90, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private void ReadEvents()
    {
        try
        {
            if (!Directory.Exists(_statusDir))
            {
                return;
            }

            var files = Directory.GetFiles(_statusDir, EventPattern);

            if (files.Length == 0)
            {
                return;
            }

            Array.Sort(files, StringComparer.OrdinalIgnoreCase);

            foreach (var file in files)
            {
                var match = Regex.Match(Path.GetFileNameWithoutExtension(file), @"(\d+)$");

                if (!match.Success || !int.TryParse(match.Groups[1].Value, out var index))
                {
                    continue;
                }

                if (index <= _processedEvent)
                {
                    continue;
                }

                var content = ReadWithRetry(file);

                if (content == null)
                {
                    // файл ещё пишется — попробуем на следующем тике, порядок сохранится
                    return;
                }

                _processedEvent = index;

                foreach (var line in content.Split('\n'))
                {
                    var trimmed = line.Trim();

                    if (trimmed.Length > 0)
                    {
                        HandleLine(trimmed);
                    }
                }
            }
        }
        catch (IOException)
        {
            // каталог занят — повторим
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private string? ReadWithRetry(string path)
    {
        for (var attempt = 0; attempt < 6; attempt++)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                var text = reader.ReadToEnd();

                // Пустой файл означает, что запись ещё не завершена.
                return text.Length == 0 ? null : text;
            }
            catch (IOException)
            {
                _sharingRetries++;
                Thread.Sleep(15);
            }
            catch (UnauthorizedAccessException)
            {
                return null;
            }
        }

        return null;
    }

    private void HandleLine(string line)
    {
        var parts = line.Split('|');

        switch (parts[0])
        {
            case "progress" when parts.Length > 1 && int.TryParse(parts[1], out var percent):
                ProgressChanged?.Invoke(Math.Clamp(percent, 0, 100));
                break;

            case "stage" when parts.Length > 1:
                StageChanged?.Invoke(parts[1]);
                break;

            case "check" when parts.Length > 2:
                CheckReported?.Invoke(parts[1].Trim(), parts[2].Trim());
                break;
        }
    }

    public void Cleanup()
    {
        try
        {
            if (Directory.Exists(_statusDir))
            {
                Directory.Delete(_statusDir, recursive: true);
            }

            var directory = Path.GetDirectoryName(_corePath);

            if (directory != null && Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
