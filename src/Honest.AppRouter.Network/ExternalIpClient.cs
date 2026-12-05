using System.Net;
using System.Net.Http;
using System.Text;

namespace Honest.AppRouter.Network;

/// <summary>Определение внешнего IP напрямую и через туннель.</summary>
public sealed class ExternalIpClient
{
    private static readonly HttpClient DirectClient = CreateClient();

    private static HttpClient CreateClient()
    {
        var handler = new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(6),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            AutomaticDecompression = DecompressionMethods.None
        };

        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("HONEST-AppRouter/0.1");
        return client;
    }

    public sealed class IpResult
    {
        public bool Success { get; set; }

        public string Ip { get; set; } = string.Empty;

        public string Family { get; set; } = "IPv4";

        public TimeSpan Elapsed { get; set; }

        public string Error { get; set; } = string.Empty;
    }

    /// <summary>Прямой запрос к сервису определения IP (без прокси).</summary>
    public async Task<IpResult> GetDirectAsync(string endpoint, CancellationToken cancellationToken = default)
    {
        var result = new IpResult();

        try
        {
            var start = DateTime.UtcNow;
            var text = await DirectClient.GetStringAsync(endpoint, cancellationToken).ConfigureAwait(false);
            result.Elapsed = DateTime.UtcNow - start;
            result.Ip = text.Trim();
            result.Success = IPAddress.TryParse(result.Ip, out var ip);

            if (result.Success)
            {
                result.Family = ip!.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? "IPv6" : "IPv4";
            }

            return result;
        }
        catch (Exception ex)
        {
            result.Error = ex.Message;
            return result;
        }
    }

    /// <summary>Внешний IP через локальный SOCKS5 (реальная проверка сквозь туннель).</summary>
    public async Task<IpResult> GetViaSocksAsync(
        string proxyHost,
        int proxyPort,
        string endpoint,
        int timeoutMs,
        CancellationToken cancellationToken = default)
    {
        var result = new IpResult();

        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri))
        {
            result.Error = "Некорректный адрес сервиса определения IP.";
            return result;
        }

        var path = string.IsNullOrEmpty(uri.AbsolutePath) ? "/" : uri.AbsolutePath;
        var port = uri.IsDefaultPort ? (uri.Scheme == "https" ? 443 : 80) : uri.Port;

        if (uri.Scheme == "https")
        {
            // SOCKS5 + TLS реализуем через настоящий HTTP-клиент, чтобы не городить TLS вручную.
            return await GetHttpsViaSocksAsync(proxyHost, proxyPort, uri, timeoutMs, cancellationToken).ConfigureAwait(false);
        }

        var response = await Socks5Client
            .HttpGetAsync(proxyHost, proxyPort, uri.Host, port, path, timeoutMs, cancellationToken)
            .ConfigureAwait(false);

        result.Elapsed = response.Elapsed;

        if (!response.Success)
        {
            result.Error = response.Error;
            return result;
        }

        result.Ip = response.Body.Trim();
        result.Success = IPAddress.TryParse(result.Ip, out var ip);
        if (result.Success)
        {
            result.Family = ip!.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? "IPv6" : "IPv4";
        }

        return result;
    }

    private static async Task<IpResult> GetHttpsViaSocksAsync(
        string proxyHost,
        int proxyPort,
        Uri uri,
        int timeoutMs,
        CancellationToken cancellationToken)
    {
        var result = new IpResult();

        try
        {
            using var handler = new SocketsHttpHandler
            {
                Proxy = new WebProxy($"socks5://{proxyHost}:{proxyPort}"),
                ConnectTimeout = TimeSpan.FromMilliseconds(timeoutMs),
                UseProxy = true
            };

            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromMilliseconds(timeoutMs) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("HONEST-AppRouter/0.1");

            var start = DateTime.UtcNow;
            var text = (await client.GetStringAsync(uri, cancellationToken).ConfigureAwait(false)).Trim();
            result.Elapsed = DateTime.UtcNow - start;
            result.Ip = text;
            result.Success = IPAddress.TryParse(text, out var ip);
            if (result.Success)
            {
                result.Family = ip!.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? "IPv6" : "IPv4";
            }

            return result;
        }
        catch (Exception ex)
        {
            result.Error = ex.Message;
            return result;
        }
    }

    /// <summary>Получить PTR/страну-подсказку по IP невозможно без внешнего сервиса — возвращаем null.</summary>
    public static string Describe(string ip) => string.IsNullOrWhiteSpace(ip) ? "—" : ip;
}
