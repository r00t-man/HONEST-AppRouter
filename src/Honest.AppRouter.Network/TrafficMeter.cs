using System.Collections.Concurrent;
using Honest.AppRouter.Core.Models;
using Honest.AppRouter.Core.Services;

namespace Honest.AppRouter.Network;

/// <summary>Точка графика скорости (байты/с).</summary>
public sealed class SpeedSample
{
    public DateTime TimestampLocal { get; init; } = DateTime.Now;

    public double DownBytesPerSecond { get; set; }

    public double UpBytesPerSecond { get; set; }

    public double Connections { get; set; }
}

/// <summary>
/// Считает скорость из двух последовательных снимков счётчиков Xray Stats API.
/// Никаких синтетических данных: если API недоступен, метрики помечаются как «нет данных».
/// </summary>
public sealed class TrafficMeter
{
    private readonly ConcurrentQueue<SpeedSample> _samples = new();
    private readonly object _sync = new();
    private long _previousDown;
    private long _previousUp;
    private DateTime _previousTimestamp = DateTime.MinValue;

    public int MaxSamples { get; set; } = 150;

    public bool HasData { get; private set; }

    public long TotalDownBytes { get; private set; }

    public long TotalUpBytes { get; private set; }

    public IReadOnlyList<SpeedSample> Samples => _samples.ToArray();

    public SpeedSample? Last { get; private set; }

    /// <summary>Добавляет снимок счётчиков и возвращает новую точку графика.</summary>
    public SpeedSample Add(long totalDown, long totalUp, int connections)
    {
        lock (_sync)
        {
            var now = DateTime.UtcNow;
            var sample = new SpeedSample
            {
                TimestampLocal = now.ToLocalTime(),
                Connections = connections
            };

            if (_previousTimestamp != DateTime.MinValue)
            {
                var elapsed = (now - _previousTimestamp).TotalSeconds;
                if (elapsed > 0.05)
                {
                    var downDelta = Math.Max(0, totalDown - _previousDown);
                    var upDelta = Math.Max(0, totalUp - _previousUp);
                    sample.DownBytesPerSecond = downDelta / elapsed;
                    sample.UpBytesPerSecond = upDelta / elapsed;
                }
            }

            _previousDown = totalDown;
            _previousUp = totalUp;
            _previousTimestamp = now;
            TotalDownBytes = totalDown;
            TotalUpBytes = totalUp;
            HasData = true;

            _samples.Enqueue(sample);
            while (_samples.Count > MaxSamples && _samples.TryDequeue(out _))
            {
            }

            Last = sample;
            return sample;
        }
    }

    public void Reset()
    {
        lock (_sync)
        {
            _samples.Clear();
            _previousDown = 0;
            _previousUp = 0;
            _previousTimestamp = DateTime.MinValue;
            TotalDownBytes = 0;
            TotalUpBytes = 0;
            Last = null;
            HasData = false;
        }
    }

    public static string FormatRate(double bytesPerSecond) => bytesPerSecond switch
    {
        < 1 => "0 Б/с",
        < 1024 => $"{bytesPerSecond:0} Б/с",
        < 1024 * 1024 => $"{bytesPerSecond / 1024:0.0} КБ/с",
        < 1024L * 1024 * 1024 => $"{bytesPerSecond / (1024 * 1024):0.0} МБ/с",
        _ => $"{bytesPerSecond / (1024L * 1024 * 1024):0.00} ГБ/с"
    };

    public static string FormatBytes(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} Б",
        < 1024L * 1024 => $"{bytes / 1024.0:0.0} КБ",
        < 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024):0.0} МБ",
        _ => $"{bytes / (1024.0 * 1024 * 1024):0.00} ГБ"
    };
}
