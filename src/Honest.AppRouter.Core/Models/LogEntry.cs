namespace Honest.AppRouter.Core.Models;

/// <summary>Одна запись журнала.</summary>
public sealed class LogEntry
{
    public DateTime TimestampLocal { get; set; } = DateTime.Now;

    public LogLevel Level { get; set; } = LogLevel.Info;

    public LogCategory Category { get; set; } = LogCategory.System;

    public string Message { get; set; } = string.Empty;

    public string? Detail { get; set; }

    public string TimeText => TimestampLocal.ToString("HH:mm:ss.fff");

    /// <summary>Короткое время для компактных списков на дашборде.</summary>
    public string TimeShortText => TimestampLocal.ToString("HH:mm:ss");

    public string LevelText => Level switch
    {
        LogLevel.Debug => "DEBUG",
        LogLevel.Info => "INFO",
        LogLevel.Warning => "WARN",
        LogLevel.Error => "ERROR",
        LogLevel.Critical => "CRIT",
        _ => "INFO"
    };

    public string CategoryText => Category.ToString().ToUpperInvariant();

    public override string ToString() =>
        $"{TimestampLocal:yyyy-MM-dd HH:mm:ss.fff} [{LevelText,-5}] [{CategoryText}] {Message}"
        + (string.IsNullOrEmpty(Detail) ? string.Empty : $" | {Detail}");
}
