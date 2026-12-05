using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using Honest.AppRouter.Core.Generation;
using Honest.AppRouter.Core.Models;
using Honest.AppRouter.Core.Net;
using Honest.AppRouter.Core.Services;
using Honest.AppRouter.Infrastructure.Security;
using Honest.AppRouter.Network;

namespace Honest.AppRouter.Xray;

/// <summary>Параметры изолированной проверки профиля.</summary>
public sealed class ProbeOptions
{
    /// <summary>Количество HTTPS-запросов через туннель для статистики.</summary>
    public int Attempts { get; set; } = 3;

    /// <summary>Таймаут одной операции, мс.</summary>
    public int TimeoutMs { get; set; } = 15000;

    /// <summary>Проверка внешнего IP и страны выхода (HTTP, через туннель).</summary>
    public string ExitIpEndpoint { get; set; } = "http://ip-api.com/json/?fields=status,message,country,countryCode,query";

    /// <summary>
    /// Малое HTTPS-изображение для измерения задержки: отдаёт 204 без тела,
    /// поэтому измеряется именно сетевой путь, а не обработка на сервере.
    /// </summary>
    public string LatencyEndpoint { get; set; } = "https://www.gstatic.com/generate_204";

    /// <summary>Общий предохранитель на одну проверку, мс.</summary>
    public int OverallTimeoutMs { get; set; } = 90000;

    /// <summary>Сколько ждать готовности SOCKS5-порта.</summary>
    public int ReadyTimeoutMs { get; set; } = 12000;
}

/// <summary>
/// Изолированная проверка одного профиля: поднимает отдельный временный экземпляр Xray
/// на свободных портах, проверяет конфиг штатными средствами, выполняет реальные HTTPS-запросы
/// через SOCKS5 этого экземпляра и измеряет полное время и время до первого байта.
/// Не изменяет системный прокси, TUN и пользовательские маршруты.
/// </summary>
public sealed class IsolatedProfileProbe
{
    private readonly ILogService _log;

    public IsolatedProfileProbe(ILogService log)
    {
        _log = log;
    }

    public async Task<ProfileHealthReport> ProbeAsync(
        VlessProfile profile,
        string xrayPath,
        ProbeOptions options,
        CancellationToken cancellationToken = default)
    {
        // Общий предохранитель: даже при «залипшем» соединении проверка обязана завершиться.
        using var guard = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        guard.CancelAfter(Math.Max(15000, options.OverallTimeoutMs));
        var token = guard.Token;

        var report = new ProfileHealthReport
        {
            ProfileId = profile.Id,
            StartedUtc = DateTime.UtcNow
        };

        try
        {
            // --- 1. DNS ---
            await CheckDnsAsync(profile, report, options, token).ConfigureAwait(false);

            // --- 2. TCP connect к фактическому адресу/порту ---
            await CheckTcpAsync(profile, report, options, token).ConfigureAwait(false);

            // --- 3. Временный экземпляр ядра ---
            var socksPort = PortAllocator.FindFree(20000 + Random.Shared.Next(0, 2000));
            var httpPort = PortAllocator.FindFree(socksPort + 1);
            var apiPort = PortAllocator.FindFree(httpPort + 1);

            report.SocksPort = socksPort;
            report.HttpPort = httpPort;

            var proxies = new List<LocalProxy>
            {
                new() { ProfileId = profile.Id, Kind = LocalProxyKind.Socks5, Port = socksPort, IsEnabled = true },
                new() { ProfileId = profile.Id, Kind = LocalProxyKind.Http, Port = httpPort, IsEnabled = true }
            };

            var config = XrayConfigGenerator.Generate(
                new[] { profile },
                proxies,
                new XrayConfigOptions { ApiPort = apiPort, EnableStats = false, LogLevel = "warning" });

            if (!config.IsValid)
            {
                report.Tunnel = TunnelVerdict.ConfigError;
                report.Error = string.Join("; ", config.Errors);
                return report;
            }

            var manager = new XrayProcessManager(_log);

            try
            {
                var start = await manager
                    .StartAsync(config.Json, xrayPath, new[] { socksPort, httpPort }, token)
                    .ConfigureAwait(false);

                if (!start.Success)
                {
                    report.Tunnel = TunnelVerdict.ConfigError;
                    report.Error = start.Message;
                    ClassifyFromOutput(manager, report);
                    return report;
                }

                report.UsedIsolatedInstance = true;

                // --- 4. SOCKS5 handshake ---
                var socks = await Socks5Client
                    .ConnectAsync("127.0.0.1", socksPort, "api.ipify.org", 80, options.TimeoutMs, token)
                    .ConfigureAwait(false);

                report.SocksAccepted = socks.Success;
                socks.Client?.Dispose();

                // --- 5. HTTP CONNECT через HTTP-inbound ---
                report.HttpAccepted = await ProbeHttpConnectAsync(httpPort, options, token).ConfigureAwait(false);

                report.LocalProxy = report.SocksAccepted || report.HttpAccepted
                    ? PhaseResult.Pass
                    : PhaseResult.Fail;

                if (!report.SocksAccepted)
                {
                    report.LocalProxyError = report.HttpAccepted
                        ? "SOCKS5 не принял соединение"
                        : "ни SOCKS5, ни HTTP не приняли соединение";
                    report.Tunnel = TunnelVerdict.ProxyNotRunning;
                    report.Error = report.LocalProxyError;
                    ClassifyFromOutput(manager, report);
                    return report;
                }

                // --- 6. Реальные запросы через туннель ---
                await RunTunnelRequestsAsync(profile, report, socksPort, options, token).ConfigureAwait(false);

                return report;
            }
            finally
            {
                await manager.StopAsync().ConfigureAwait(false);
                await manager.DisposeAsync().ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            report.Tunnel = report.Tunnel == TunnelVerdict.NotTested ? TunnelVerdict.Timeout : report.Tunnel;
            report.Error = "Превышен общий таймаут проверки.";
            return report;
        }
        catch (Exception ex)
        {
            report.Error = ex.Message;
            if (report.Tunnel == TunnelVerdict.NotTested)
            {
                report.Tunnel = TunnelVerdict.Failed;
            }

            return report;
        }
        finally
        {
            report.FinishedUtc = DateTime.UtcNow;
        }
    }

    private static async Task CheckDnsAsync(
        VlessProfile profile,
        ProfileHealthReport report,
        ProbeOptions options,
        CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();

        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(options.TimeoutMs);

            var addresses = await Dns.GetHostAddressesAsync(profile.Address, cts.Token).ConfigureAwait(false);
            stopwatch.Stop();

            report.DnsMs = stopwatch.Elapsed.TotalMilliseconds;
            report.Ipv4 = addresses.Where(a => a.AddressFamily == AddressFamily.InterNetwork).Select(a => a.ToString()).ToList();
            report.Ipv6 = addresses.Where(a => a.AddressFamily == AddressFamily.InterNetworkV6).Select(a => a.ToString()).ToList();
            report.Dns = addresses.Length > 0 ? PhaseResult.Pass : PhaseResult.Fail;

            if (addresses.Length == 0)
            {
                report.DnsError = "имя не разрешилось";
            }
        }
        catch (OperationCanceledException)
        {
            report.Dns = PhaseResult.Timeout;
            report.DnsError = "таймаут DNS";
        }
        catch (Exception ex)
        {
            report.Dns = PhaseResult.Fail;
            report.DnsError = ex.Message;
        }
    }

    private static async Task CheckTcpAsync(
        VlessProfile profile,
        ProfileHealthReport report,
        ProbeOptions options,
        CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();

        try
        {
            using var client = new TcpClient();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(Math.Min(options.TimeoutMs, 8000));

            await client.ConnectAsync(profile.Address, profile.Port, cts.Token).ConfigureAwait(false);
            stopwatch.Stop();

            report.TcpMs = stopwatch.Elapsed.TotalMilliseconds;
            report.Tcp = PhaseResult.Pass;

            // Подключение быстрее 2 мс к публичному адресу означает, что соединение
            // принял локальный перехватчик (TUN другого VPN-клиента), а не сервер.
            var verified = report.Ipv4.Concat(report.Ipv6).Any(ip => !IPAddress.IsLoopback(IPAddress.Parse(ip)));
            report.InterceptionSuspected = verified && report.TcpMs < 2.0;
        }
        catch (OperationCanceledException)
        {
            report.Tcp = PhaseResult.Timeout;
            report.TcpError = "таймаут подключения";
        }
        catch (Exception ex)
        {
            report.Tcp = PhaseResult.Fail;
            report.TcpError = ex.InnerException?.Message ?? ex.Message;
        }
    }

    private static async Task<bool> ProbeHttpConnectAsync(int httpPort, ProbeOptions options, CancellationToken cancellationToken)
    {
        try
        {
            using var handler = new SocketsHttpHandler
            {
                Proxy = new WebProxy($"http://127.0.0.1:{httpPort}"),
                UseProxy = true,
                ConnectTimeout = TimeSpan.FromMilliseconds(options.TimeoutMs)
            };

            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromMilliseconds(options.TimeoutMs) };
            using var response = await client
                .GetAsync("http://api.ipify.org", HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);

            return response.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    private async Task RunTunnelRequestsAsync(
        VlessProfile profile,
        ProfileHealthReport report,
        int socksPort,
        ProbeOptions options,
        CancellationToken cancellationToken)
    {
        var totals = new List<double>();
        var ttfbList = new List<double>();
        TunnelVerdict lastFailure = TunnelVerdict.NotTested;
        var lastError = string.Empty;

        // --- Шаг 1: внешний IP и страна выхода (доказывает, что трафик идёт через туннель) ---
        var exitProbe = await SingleRequestAsync(socksPort, options.ExitIpEndpoint, options, cancellationToken).ConfigureAwait(false);

        if (exitProbe.Success)
        {
            ParseExitInfo(exitProbe.Body, report);
            report.TransportVerified = true;
            if (profile.Security == SecurityKind.Tls) report.TlsVerified = true;
            if (profile.Security == SecurityKind.Reality) report.RealityVerified = true;
        }
        else
        {
            lastFailure = exitProbe.Verdict;
            lastError = exitProbe.Error;
        }

        // --- Шаг 2: задержка по лёгкому HTTPS-эндпоинту (204 без тела) ---
        for (var attempt = 0; attempt < Math.Max(1, options.Attempts); attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var latency = await SingleRequestAsync(socksPort, options.LatencyEndpoint, options, cancellationToken)
                .ConfigureAwait(false);

            if (latency.Success)
            {
                totals.Add(latency.TotalMs);
                ttfbList.Add(latency.TtfbMs);
                report.Successes++;
                report.TransportVerified = true;

                if (profile.Security == SecurityKind.Tls) report.TlsVerified = true;
                if (profile.Security == SecurityKind.Reality) report.RealityVerified = true;
            }
            else
            {
                lastFailure = latency.Verdict;
                lastError = latency.Error;
                report.Failures++;
            }
        }

        if (totals.Count > 0)
        {
            totals.Sort();
            report.HttpsMin = totals.First();
            report.HttpsMax = totals.Last();
            report.HttpsAvg = totals.Average();
            report.HttpsMedian = Median(totals);
            report.HttpsMs = report.HttpsMedian;
            report.TtfbMs = ttfbList.Count > 0 ? ttfbList.Min() : null;
            report.Tunnel = TunnelVerdict.Verified;
            report.Error = string.Empty;

            _log.Info(LogCategory.HealthCheck,
                $"Профиль «{profile.DisplayName}»: туннель подтверждён, медиана HTTPS {report.HttpsMedian:0} мс (TTFB {report.TtfbMs:0} мс), выход {report.ExternalIp} ({report.ExitCountry}).");
            return;
        }

        report.Tunnel = lastFailure == TunnelVerdict.NotTested ? TunnelVerdict.Failed : lastFailure;
        report.Error = lastError;
        _log.Warn(LogCategory.HealthCheck, $"Профиль «{profile.DisplayName}»: туннель не подтверждён — {lastError}");
    }

    private sealed class SingleResult
    {
        public bool Success { get; init; }

        public string Body { get; init; } = string.Empty;

        public double TotalMs { get; init; }

        public double TtfbMs { get; init; }

        public TunnelVerdict Verdict { get; init; } = TunnelVerdict.Failed;

        public string Error { get; init; } = string.Empty;
    }

    /// <summary>Один запрос через SOCKS5-прокси с измерением полного времени и TTFB.</summary>
    private static async Task<SingleResult> SingleRequestAsync(
        int socksPort,
        string url,
        ProbeOptions options,
        CancellationToken cancellationToken)
    {
        try
        {
            using var handler = new SocketsHttpHandler
            {
                Proxy = new WebProxy($"socks5://127.0.0.1:{socksPort}"),
                UseProxy = true,
                ConnectTimeout = TimeSpan.FromMilliseconds(options.TimeoutMs),
                PooledConnectionLifetime = TimeSpan.Zero,
                AutomaticDecompression = DecompressionMethods.None
            };

            using var client = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromMilliseconds(options.TimeoutMs)
            };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("HONEST-AppRouter/0.2");

            var stopwatch = Stopwatch.StartNew();
            using var response = await client
                .GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);

            var ttfb = stopwatch.Elapsed.TotalMilliseconds;
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            stopwatch.Stop();

            if (!response.IsSuccessStatusCode && (int)response.StatusCode != 204)
            {
                return new SingleResult
                {
                    TotalMs = stopwatch.Elapsed.TotalMilliseconds,
                    TtfbMs = ttfb,
                    Verdict = TunnelVerdict.Failed,
                    Error = $"HTTP {(int)response.StatusCode}"
                };
            }

            return new SingleResult
            {
                Success = true,
                Body = body,
                TotalMs = stopwatch.Elapsed.TotalMilliseconds,
                TtfbMs = ttfb
            };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new SingleResult { Verdict = TunnelVerdict.Timeout, Error = "таймаут запроса через туннель" };
        }
        catch (OperationCanceledException)
        {
            return new SingleResult { Verdict = TunnelVerdict.Timeout, Error = "проверка отменена" };
        }
        catch (Exception ex)
        {
            return new SingleResult
            {
                Verdict = ClassifyException(ex),
                Error = ex.InnerException?.Message ?? ex.Message
            };
        }
    }

    private static void ParseExitInfo(string body, ProfileHealthReport report)
    {
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(body);
            var root = document.RootElement;

            if (root.TryGetProperty("query", out var query))
            {
                report.ExternalIp = query.GetString() ?? string.Empty;
            }

            if (root.TryGetProperty("country", out var country))
            {
                report.ExitCountry = country.GetString() ?? string.Empty;
            }

            if (root.TryGetProperty("countryCode", out var code))
            {
                report.ExitCountryCode = code.GetString() ?? string.Empty;
            }
        }
        catch
        {
            // Не JSON — возможно, это простой ответ сервиса IP.
            var text = body.Trim();
            if (IPAddress.TryParse(text, out _))
            {
                report.ExternalIp = text;
            }
        }
    }

    private static double Median(List<double> sorted)
    {
        var middle = sorted.Count / 2;
        return sorted.Count % 2 == 0
            ? (sorted[middle - 1] + sorted[middle]) / 2.0
            : sorted[middle];
    }

    private static TunnelVerdict ClassifyException(Exception ex)
    {
        var message = (ex.InnerException?.Message ?? ex.Message).ToLowerInvariant();

        if (message.Contains("timeout") || message.Contains("timed out") || message.Contains("таймаут"))
            return TunnelVerdict.Timeout;
        if (message.Contains("reality")) return TunnelVerdict.RealityError;
        if (message.Contains("tls") || message.Contains("ssl") || message.Contains("certificate"))
            return TunnelVerdict.TlsError;
        if (message.Contains("xhttp") || message.Contains("websocket") || message.Contains("grpc"))
            return TunnelVerdict.TransportError;
        if (message.Contains("socks")) return TunnelVerdict.ProxyNotRunning;

        return TunnelVerdict.Failed;
    }

    /// <summary>Уточняет вердикт по выводу ядра: TLS/REALITY/XHTTP/таймаут.</summary>
    private static void ClassifyFromOutput(XrayProcessManager manager, ProfileHealthReport report)
    {
        var output = string.Join("\n", manager.RecentOutput).ToLowerInvariant();

        if (output.Contains("reality")) report.Tunnel = TunnelVerdict.RealityError;
        else if (output.Contains("tls") || output.Contains("certificate")) report.Tunnel = TunnelVerdict.TlsError;
        else if (output.Contains("xhttp")) report.Tunnel = TunnelVerdict.TransportError;
        else if (output.Contains("timeout") || output.Contains("deadline")) report.Tunnel = TunnelVerdict.Timeout;

        if (string.IsNullOrWhiteSpace(report.Error) && output.Length > 0)
        {
            report.Error = output.Length > 400 ? output[^400..] : output;
        }
    }
}
