using System.Globalization;
using System.Text.Json;
using Honest.AppRouter.Core.Services;
using Honest.AppRouter.Infrastructure;

namespace Honest.AppRouter.Xray;

/// <summary>Снимок счётчиков трафика Xray (байты, накопительно).</summary>
public sealed class XrayStatsSnapshot
{
    public DateTime TakenUtc { get; } = DateTime.UtcNow;

    /// <summary>Ключ: tag outbound (out-xxxx) или inbound.</summary>
    public Dictionary<string, long> Uplink { get; } = new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<string, long> Downlink { get; } = new(StringComparer.OrdinalIgnoreCase);

    public bool Success { get; set; }

    public string Error { get; set; } = string.Empty;

    public long TotalUplink => Uplink.Values.Sum();

    public long TotalDownlink => Downlink.Values.Sum();
}

/// <summary>
/// Читает статистику через документированный Stats API Xray
/// (команда `xray api statsquery`). Никаких вымышленных значений: при ошибке возвращается Success=false.
/// </summary>
public sealed class XrayStatsClient
{
    private readonly ILogService _log;

    public XrayStatsClient(ILogService log)
    {
        _log = log;
    }

    public async Task<XrayStatsSnapshot> QueryAsync(
        string executablePath,
        int apiPort,
        CancellationToken cancellationToken = default)
    {
        var snapshot = new XrayStatsSnapshot();

        if (!File.Exists(executablePath))
        {
            snapshot.Error = "Исполняемый файл Xray-core не найден.";
            return snapshot;
        }

        var result = await ProcessRunner.RunAsync(
            executablePath,
            new[]
            {
                "api", "statsquery",
                $"--server=127.0.0.1:{apiPort}",
                "--pattern", ""
            },
            6000,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (!result.Success)
        {
            snapshot.Error = string.IsNullOrWhiteSpace(result.Combined) ? "Stats API недоступен." : result.Combined;
            return snapshot;
        }

        try
        {
            using var document = JsonDocument.Parse(result.StandardOutput);

            if (!document.RootElement.TryGetProperty("stat", out var stats) ||
                stats.ValueKind != JsonValueKind.Array)
            {
                snapshot.Error = "Ответ Stats API не содержит массива stat.";
                return snapshot;
            }

            foreach (var item in stats.EnumerateArray())
            {
                var name = item.TryGetProperty("name", out var n) ? n.GetString() : null;
                var valueText = item.TryGetProperty("value", out var v)
                    ? (v.ValueKind == JsonValueKind.String ? v.GetString() : v.ToString())
                    : null;

                if (string.IsNullOrEmpty(name) || !long.TryParse(valueText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
                {
                    continue;
                }

                // Формат имени: inbound>>>tag>>>traffic>>>uplink / outbound>>>tag>>>traffic>>>downlink
                var parts = name.Split(">>>", StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length != 4 || parts[2] != "traffic")
                {
                    continue;
                }

                var direction = parts[0];
                var tag = parts[1];
                var traffic = parts[3];

                if (direction == "outbound")
                {
                    var bucket = traffic == "uplink" ? snapshot.Uplink : snapshot.Downlink;
                    bucket[tag] = bucket.TryGetValue(tag, out var existing) ? existing + value : value;
                }
            }

            snapshot.Success = true;
            return snapshot;
        }
        catch (Exception ex)
        {
            snapshot.Error = ex.Message;
            return snapshot;
        }
    }
}
