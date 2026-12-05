using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Honest.AppRouter.Network;

/// <summary>Минимальный клиент SOCKS5 (CONNECT, без аутентификации) для проверок доступности.</summary>
public static class Socks5Client
{
    public sealed class TunnelResult
    {
        public bool Success { get; set; }

        public TcpClient? Client { get; set; }

        public TimeSpan Elapsed { get; set; }

        public string Error { get; set; } = string.Empty;
    }

    /// <summary>Устанавливает туннель до destHost:destPort через локальный SOCKS5-прокси.</summary>
    public static async Task<TunnelResult> ConnectAsync(
        string proxyHost,
        int proxyPort,
        string destHost,
        int destPort,
        int timeoutMs,
        CancellationToken cancellationToken = default)
    {
        var result = new TunnelResult();
        var stopwatch = Stopwatch.StartNew();
        var client = new TcpClient();

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(timeoutMs);

            await client.ConnectAsync(proxyHost, proxyPort, timeoutCts.Token).ConfigureAwait(false);
            var stream = client.GetStream();
            stream.ReadTimeout = timeoutMs;

            // 1. Приветствие: версия 5, один метод — без аутентификации.
            await stream.WriteAsync(new byte[] { 0x05, 0x01, 0x00 }, timeoutCts.Token).ConfigureAwait(false);
            var greeting = new byte[2];
            await ReadExactAsync(stream, greeting, timeoutCts.Token).ConfigureAwait(false);

            if (greeting[0] != 0x05 || greeting[1] != 0x00)
            {
                result.Error = $"Прокси отказал в методе аутентификации (код {greeting[1]}).";
                return result;
            }

            // 2. Запрос CONNECT с доменным именем (DNS разрешается на стороне прокси).
            var request = BuildConnectRequest(destHost, destPort);
            await stream.WriteAsync(request, timeoutCts.Token).ConfigureAwait(false);

            var header = new byte[4];
            await ReadExactAsync(stream, header, timeoutCts.Token).ConfigureAwait(false);

            if (header[1] != 0x00)
            {
                result.Error = header[1] switch
                {
                    0x01 => "Общий сбой SOCKS-сервера.",
                    0x02 => "Соединение запрещено правилами прокси.",
                    0x03 => "Сеть недоступна.",
                    0x04 => "Хост недоступен.",
                    0x05 => "Соединение отклонено.",
                    0x06 => "Истёк TTL.",
                    0x07 => "Команда не поддерживается.",
                    0x08 => "Тип адреса не поддерживается.",
                    _ => $"Ошибка SOCKS5 (код {header[1]})."
                };
                return result;
            }

            // 3. Съедаем BND.ADDR + BND.PORT.
            var addressLength = header[3] switch
            {
                0x01 => 4,
                0x04 => 16,
                0x03 => (await ReadByteAsync(stream, timeoutCts.Token).ConfigureAwait(false)),
                _ => 0
            };

            var drain = new byte[addressLength + 2];
            await ReadExactAsync(stream, drain, timeoutCts.Token).ConfigureAwait(false);

            stopwatch.Stop();
            result.Success = true;
            result.Client = client;
            result.Elapsed = stopwatch.Elapsed;
            return result;
        }
        catch (OperationCanceledException)
        {
            result.Error = $"Таймаут {timeoutMs} мс.";
            return result;
        }
        catch (Exception ex)
        {
            result.Error = ex.Message;
            return result;
        }
        finally
        {
            if (!result.Success)
            {
                client.Dispose();
            }
        }
    }

    /// <summary>Проверка HTTP через SOCKS5: возвращает тело ответа (используется для внешнего IP).</summary>
    public static async Task<(bool Success, string Body, TimeSpan Elapsed, string Error)> HttpGetAsync(
        string proxyHost,
        int proxyPort,
        string urlHost,
        int urlPort,
        string path,
        int timeoutMs,
        CancellationToken cancellationToken = default)
    {
        var tunnel = await ConnectAsync(proxyHost, proxyPort, urlHost, urlPort, timeoutMs, cancellationToken)
            .ConfigureAwait(false);

        if (!tunnel.Success || tunnel.Client == null)
        {
            return (false, string.Empty, tunnel.Elapsed, tunnel.Error);
        }

        try
        {
            using (tunnel.Client)
            using (var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                timeoutCts.CancelAfter(timeoutMs);
                var stream = tunnel.Client.GetStream();

                var request = $"GET {path} HTTP/1.1\r\nHost: {urlHost}\r\nUser-Agent: HONEST-AppRouter/0.1\r\nAccept: */*\r\nConnection: close\r\n\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(request), timeoutCts.Token).ConfigureAwait(false);

                var buffer = new byte[8192];
                var builder = new StringBuilder();

                while (true)
                {
                    var read = await stream.ReadAsync(buffer, timeoutCts.Token).ConfigureAwait(false);
                    if (read <= 0)
                    {
                        break;
                    }

                    builder.Append(Encoding.ASCII.GetString(buffer, 0, read));
                    if (builder.Length > 64 * 1024)
                    {
                        break;
                    }
                }

                var raw = builder.ToString();
                var separator = raw.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                if (separator < 0)
                {
                    return (false, raw, tunnel.Elapsed, "Пустой HTTP-ответ через туннель.");
                }

                var statusLine = raw[..raw.IndexOf("\r\n", StringComparison.Ordinal)];
                var body = raw[(separator + 4)..];

                if (!statusLine.Contains(" 200"))
                {
                    return (false, body, tunnel.Elapsed, $"HTTP: {statusLine}");
                }

                return (true, body.Trim(), tunnel.Elapsed, string.Empty);
            }
        }
        catch (Exception ex)
        {
            return (false, string.Empty, tunnel.Elapsed, ex.Message);
        }
    }

    private static byte[] BuildConnectRequest(string host, int port)
    {
        if (IPAddress.TryParse(host, out var ip))
        {
            var addressBytes = ip.GetAddressBytes();
            var atyp = ip.AddressFamily == AddressFamily.InterNetworkV6 ? (byte)0x04 : (byte)0x01;
            var buffer = new byte[4 + addressBytes.Length + 2];
            buffer[0] = 0x05;
            buffer[1] = 0x01;
            buffer[2] = 0x00;
            buffer[3] = atyp;
            Buffer.BlockCopy(addressBytes, 0, buffer, 4, addressBytes.Length);
            buffer[^2] = (byte)(port >> 8);
            buffer[^1] = (byte)(port & 0xFF);
            return buffer;
        }

        var hostBytes = Encoding.ASCII.GetBytes(host);
        var domainBuffer = new byte[4 + 1 + hostBytes.Length + 2];
        domainBuffer[0] = 0x05;
        domainBuffer[1] = 0x01;
        domainBuffer[2] = 0x00;
        domainBuffer[3] = 0x03;
        domainBuffer[4] = (byte)hostBytes.Length;
        Buffer.BlockCopy(hostBytes, 0, domainBuffer, 5, hostBytes.Length);
        domainBuffer[^2] = (byte)(port >> 8);
        domainBuffer[^1] = (byte)(port & 0xFF);
        return domainBuffer;
    }

    private static async Task ReadExactAsync(NetworkStream stream, byte[] buffer, CancellationToken token)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), token).ConfigureAwait(false);
            if (read <= 0)
            {
                throw new IOException("Соединение закрыто прокси.");
            }

            offset += read;
        }
    }

    private static async Task<int> ReadByteAsync(NetworkStream stream, CancellationToken token)
    {
        var buffer = new byte[1];
        await ReadExactAsync(stream, buffer, token).ConfigureAwait(false);
        return buffer[0];
    }
}
