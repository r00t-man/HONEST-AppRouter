using System.Collections.Concurrent;
using System.Text;
using Honest.AppRouter.Core.Models;
using Honest.AppRouter.Core.Services;

namespace Honest.AppRouter.Infrastructure.Logging;

/// <summary>
/// Журнал в памяти + файл с ротацией. Потокобезопасен, не блокирует UI:
/// записи складываются в очередь и пишутся батчами.
/// </summary>
public sealed class LogService : ILogService, IDisposable
{
    private const int MaxInMemoryEntries = 4000;

    private readonly ConcurrentQueue<LogEntry> _entries = new();
    private readonly BlockingCollection<LogEntry> _writeQueue = new(new ConcurrentQueue<LogEntry>(), 8192);
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _writerTask;
    private readonly object _fileLock = new();
    private string _currentLogFile = string.Empty;

    public LogService()
    {
        AppPaths.EnsureCreated();
        _currentLogFile = Path.Combine(AppPaths.LogsDirectory, $"approuter-{DateTime.Now:yyyyMMdd}.log");
        _writerTask = Task.Run(WriterLoop);
    }

    public event Action<LogEntry>? EntryAdded;

    public LogLevel MinimumLevel { get; set; } = LogLevel.Info;

    public bool WriteToDisk { get; set; } = true;

    public int MaxFileSizeBytes { get; set; } = 8 * 1024 * 1024;

    public int RetentionFiles { get; set; } = 5;

    public void Write(LogLevel level, LogCategory category, string message, string? detail = null)
    {
        if (level < MinimumLevel)
        {
            return;
        }

        var entry = new LogEntry
        {
            TimestampLocal = DateTime.Now,
            Level = level,
            Category = category,
            Message = message,
            Detail = detail
        };

        _entries.Enqueue(entry);
        while (_entries.Count > MaxInMemoryEntries && _entries.TryDequeue(out _))
        {
            // вытесняем самые старые
        }

        EntryAdded?.Invoke(entry);

        if (WriteToDisk)
        {
            // Не блокируем вызывающего: если очередь переполнена — просто теряем запись на диске.
            _writeQueue.TryAdd(entry);
        }
    }

    public IReadOnlyList<LogEntry> Snapshot() => _entries.ToArray();

    public void Clear()
    {
        while (_entries.TryDequeue(out _))
        {
        }
    }

    /// <summary>Строка журнала для экспорта/диагностического отчёта.</summary>
    public static string Format(IEnumerable<LogEntry> entries) =>
        string.Join(Environment.NewLine, entries.Select(e => e.ToString()));

    private void WriterLoop()
    {
        try
        {
            foreach (var entry in _writeQueue.GetConsumingEnumerable(_cts.Token))
            {
                try
                {
                    AppendToFile(entry);
                }
                catch
                {
                    // журнал не должен ронять приложение
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void AppendToFile(LogEntry entry)
    {
        lock (_fileLock)
        {
            var info = new FileInfo(_currentLogFile);
            if (info.Exists && info.Length > MaxFileSizeBytes)
            {
                RotateFile();
            }

            File.AppendAllText(_currentLogFile, entry + Environment.NewLine, Encoding.UTF8);
        }
    }

    private void RotateFile()
    {
        try
        {
            var rotated = Path.Combine(
                AppPaths.LogsDirectory,
                $"approuter-{DateTime.Now:yyyyMMdd-HHmmss}.log");
            File.Move(_currentLogFile, rotated, overwrite: true);

            var old = Directory.GetFiles(AppPaths.LogsDirectory, "approuter-*.log")
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .Skip(RetentionFiles)
                .ToList();

            foreach (var file in old)
            {
                try
                {
                    File.Delete(file);
                }
                catch
                {
                    // файл занят — пропускаем
                }
            }
        }
        catch
        {
            // ротация не критична
        }
    }

    public void Dispose()
    {
        _writeQueue.CompleteAdding();
        _cts.CancelAfter(500);
        try
        {
            _writerTask.Wait(1500);
        }
        catch
        {
            // игнорируем
        }

        _cts.Dispose();
        _writeQueue.Dispose();
    }
}
