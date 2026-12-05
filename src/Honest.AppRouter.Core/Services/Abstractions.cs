using Honest.AppRouter.Core.Models;

namespace Honest.AppRouter.Core.Services;

/// <summary>Централизованный журнал приложения.</summary>
public interface ILogService
{
    event Action<LogEntry>? EntryAdded;

    void Write(LogLevel level, LogCategory category, string message, string? detail = null);

    IReadOnlyList<LogEntry> Snapshot();

    void Clear();

    LogLevel MinimumLevel { get; set; }
}

/// <summary>Дополнительные методы журнала.</summary>
public static class LogServiceExtensions
{
    public static void Debug(this ILogService log, LogCategory category, string message, string? detail = null)
        => log.Write(LogLevel.Debug, category, message, detail);

    public static void Info(this ILogService log, LogCategory category, string message, string? detail = null)
        => log.Write(LogLevel.Info, category, message, detail);

    public static void Warn(this ILogService log, LogCategory category, string message, string? detail = null)
        => log.Write(LogLevel.Warning, category, message, detail);

    public static void Error(this ILogService log, LogCategory category, string message, string? detail = null)
        => log.Write(LogLevel.Error, category, message, detail);

    public static void Critical(this ILogService log, LogCategory category, string message, string? detail = null)
        => log.Write(LogLevel.Critical, category, message, detail);
}

/// <summary>Защищённое хранение секретов (Windows DPAPI, область пользователя).</summary>
public interface ISecretProtector
{
    bool IsAvailable { get; }

    /// <summary>Шифрует строку. Возвращает Base64 или null, если защита недоступна.</summary>
    string? Protect(string plainText);

    /// <summary>Расшифровывает Base64-строку. Возвращает null, если расшифровать не удалось.</summary>
    string? Unprotect(string? protectedBase64);

    /// <summary>Удаляет из строки вероятные секреты (для отчётов и логов).</summary>
    string Scrub(string text);
}
