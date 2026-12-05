using System.Diagnostics;
using System.Net;
using System.Net.Http;
using Honest.AppRouter.Core.Models;
using Honest.AppRouter.Core.Services;

namespace Honest.AppRouter.Network;

/// <summary>Результат проверки одного VPN-профиля.</summary>
public sealed class ProfileHealth
{
    public string ProfileId { get; init; } = string.Empty;

    public bool Reachable { get; set; }

    /// <summary>Задержка установления соединения, мс.</summary>
    public int LatencyMs { get; set; }

    public string ExternalIp { get; set; } = string.Empty;

    /// <summary>Как именно проверяли: tunnel / tcp-only / none.</summary>
    public string Method { get; set; } = "none";

    public DateTime CheckedUtc { get; set; } = DateTime.UtcNow;

    public string Error { get; set; } = string.Empty;

    public string MethodLabel => Method switch
    {
        "tunnel" => "через туннель",
        "tcp-only" => "только TCP (туннель не подтверждён)",
        _ => "не проверялось"
    };
}

/// <summary>
/// Проверка доступности: TCP до сервера, затем обязательная проверка через сам туннель
/// (SOCKS5 → HTTP → внешний IP). Только успешный запрос через туннель считается подтверждением.
/// </summary>
public sealed class HealthCheckManager
{
    private readonly ILogService _log;
    private readonly ExternalIpClient _ipClient;

    public HealthCheckManager(ILogService log, ExternalIpClient ipClient)
    {
        _log = log;
        _ipClient = ipClient;
    }

    public async Task<ProfileHealth> CheckAsync(
        VlessProfile profile,
        LocalProxy? proxy,
        bool coreRunning,
        string externalIpEndpoint,
        int timeoutMs,
        CancellationToken cancellationToken = default)
    {
        var health = new ProfileHealth { ProfileId = profile.Id };

        // 1. TCP до VPN-сервера — быстрая проверка связности.
        var tcpLatency = await MeasureTcpAsync(profile.Address, profile.Port, Math.Min(timeoutMs, 6000), cancellationToken)
            .ConfigureAwait(false);

        if (tcpLatency < 0)
        {
            health.Error = $"TCP {profile.Address}:{profile.Port} недоступен.";
            health.Method = "tcp-only";
            _log.Warn(LogCategory.HealthCheck, $"Профиль «{profile.Name}»: {health.Error}");
            return health;
        }

        health.LatencyMs = tcpLatency;
        health.Method = "tcp-only";
        health.Reachable = true;

        // 2. Проверка через туннель: SOCKS5 → HTTP → внешний IP.
        if (proxy == null || !proxy.IsEnabled || !coreRunning)
        {
            health.Error = "Туннель не проверен: локальный прокси не запущен.";
            return health;
        }

        var viaProxy = await _ipClient
            .GetViaSocksAsync(proxy.ListenAddress, proxy.Port, externalIpEndpoint, timeoutMs, cancellationToken)
            .ConfigureAwait(false);

        if (!viaProxy.Success)
        {
            health.Reachable = false;
            health.Error = $"Запрос через туннель не удался: {viaProxy.Error}";
            _log.Warn(LogCategory.HealthCheck, $"Профиль «{profile.Name}»: {health.Error}");
            return health;
        }

        health.ExternalIp = viaProxy.Ip;
        health.LatencyMs = (int)Math.Max(1, viaProxy.Elapsed.TotalMilliseconds);
        health.Method = "tunnel";
        health.Reachable = true;
        health.Error = string.Empty;

        _log.Info(LogCategory.HealthCheck,
            $"Профиль «{profile.Name}» доступен через туннель: {health.LatencyMs} мс, внешний IP {health.ExternalIp}.");

        return health;
    }

    /// <summary>Проверка TCP-портов локальных прокси (SOCKS5/HTTP запущены?).</summary>
    public async Task<Dictionary<int, bool>> CheckLocalPortsAsync(
        IEnumerable<LocalProxy> proxies,
        CancellationToken cancellationToken = default)
    {
        var results = new Dictionary<int, bool>();

        foreach (var proxy in proxies)
        {
            var latency = await MeasureTcpAsync(proxy.ListenAddress, proxy.Port, 1500, cancellationToken).ConfigureAwait(false);
            results[proxy.Port] = latency >= 0;
        }

        return results;
    }

    public static async Task<int> MeasureTcpAsync(string host, int port, int timeoutMs, CancellationToken cancellationToken = default)
    {
        var stopwatch = Stopwatch.StartNew();

        try
        {
            using var client = new System.Net.Sockets.TcpClient();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(timeoutMs);

            await client.ConnectAsync(host, port, cts.Token).ConfigureAwait(false);
            stopwatch.Stop();
            return (int)Math.Max(1, stopwatch.Elapsed.TotalMilliseconds);
        }
        catch
        {
            return -1;
        }
    }

    /// <summary>Сравнение прямого и туннельного IP: туннель реально меняет выход.</summary>
    public static bool IsTunnelEffective(string directIp, string tunnelIp) =>
        !string.IsNullOrWhiteSpace(directIp) &&
        !string.IsNullOrWhiteSpace(tunnelIp) &&
        !directIp.Equals(tunnelIp, StringComparison.OrdinalIgnoreCase);
}
