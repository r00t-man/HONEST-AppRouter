using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Honest.AppRouter.Cli;

/// <summary>
/// Вспомогательные сетевые службы namespace-backend. Запускаются как дочерние процессы
/// (`har __relay`, `har __forward`, `har __dns`), чтобы не требовать отдельных бинарников.
/// </summary>
public static class NetHelpers
{
    /// <summary>Прозрачный TCP→SOCKS5 релей: узнаёт исходный адрес через SO_ORIGINAL_DST.</summary>
    public static async Task RelayAsync(string listen, string upstream, CancellationToken cancellationToken)
    {
        var (host, port) = SplitEndpoint(listen);
        var (upHost, upPort) = SplitEndpoint(upstream);
        var listener = new TcpListener(IPAddress.Parse(host), port);
        listener.Start(512);
        Console.Error.WriteLine($"relay: {listen} → socks {upstream}");

        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;

            try
            {
                client = await listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("relay accept: " + ex.Message);
                continue;
            }

            _ = Task.Run(() => HandleAsync(client, upHost, upPort), cancellationToken);
        }
    }

    private static async Task HandleAsync(TcpClient client, string upstreamHost, int upstreamPort)
    {
        try
        {
            var destination = GetOriginalDestination(client.Client);

            if (destination == null)
            {
                Console.Error.WriteLine("relay: SO_ORIGINAL_DST недоступен — соединение закрыто");
                client.Dispose();
                return;
            }

            Console.Error.WriteLine($"relay: {destination.Value.Address}:{destination.Value.Port} → socks");

            var upstream = new TcpClient();

            try
            {
                await upstream.ConnectAsync(upstreamHost, upstreamPort).ConfigureAwait(false);
                var upStream = upstream.GetStream();

                if (!await Socks5HandshakeAsync(upStream, destination.Value.Address.ToString(), destination.Value.Port).ConfigureAwait(false))
                {
                    upstream.Dispose();
                    client.Dispose();
                    return;
                }

                var clientStream = client.GetStream();
                var toUpstream = clientStream.CopyToAsync(upStream);
                var toClient = upStream.CopyToAsync(clientStream);
                await Task.WhenAny(toUpstream, toClient).ConfigureAwait(false);
            }
            finally
            {
                upstream.Dispose();
            }
        }
        catch
        {
            // соединение разорвано — нормальный сценарий
        }
        finally
        {
            client.Dispose();
        }
    }

    /// <summary>SO_ORIGINAL_DST (SOL_IP=0, option 80) — адрес до REDIRECT.</summary>
    private static (IPAddress Address, int Port)? GetOriginalDestination(Socket socket)
    {
        try
        {
            var buffer = new byte[16];
            var handle = socket.Handle;

            var result = getsockopt(handle, 0 /* SOL_IP */, 80 /* SO_ORIGINAL_DST */, buffer, ref UnsafeSize(16));

            if (result != 0)
            {
                return null;
            }

            var port = (buffer[2] << 8) | buffer[3];
            var address = new IPAddress(new[] { buffer[4], buffer[5], buffer[6], buffer[7] });
            return (address, port);
        }
        catch
        {
            return null;
        }
    }

    private static ref int UnsafeSize(int value)
    {
        _sizeScratch = value;
        return ref _sizeScratch;
    }

    [ThreadStatic] private static int _sizeScratch;

    [System.Runtime.InteropServices.DllImport("libc", SetLastError = true)]
    private static extern int getsockopt(IntPtr socket, int level, int optionName, byte[] optionValue, ref int optionLength);

    private static async Task<bool> Socks5HandshakeAsync(NetworkStream stream, string host, int port)
    {
        await stream.WriteAsync(new byte[] { 0x05, 0x01, 0x00 }).ConfigureAwait(false);
        var reply = new byte[2];

        if (await ReadExactAsync(stream, reply).ConfigureAwait(false) != 2 || reply[1] != 0x00)
        {
            return false;
        }

        byte[] request;

        if (IPAddress.TryParse(host, out var address))
        {
            // IP-литералы передаются как ATYP=IPv4/IPv6, иначе сервер попытается
            // резолвить «1.1.1.1» как доменное имя и запрос завершится ошибкой.
            var bytes = address.GetAddressBytes();
            var atyp = address.AddressFamily == AddressFamily.InterNetworkV6 ? (byte)0x04 : (byte)0x01;
            request = new byte[4 + bytes.Length + 2];
            request[0] = 0x05;
            request[1] = 0x01;
            request[2] = 0x00;
            request[3] = atyp;
            Buffer.BlockCopy(bytes, 0, request, 4, bytes.Length);
        }
        else
        {
            var hostBytes = Encoding.ASCII.GetBytes(host);
            request = new byte[7 + hostBytes.Length];
            request[0] = 0x05;
            request[1] = 0x01;
            request[2] = 0x00;
            request[3] = 0x03;
            request[4] = (byte)hostBytes.Length;
            Buffer.BlockCopy(hostBytes, 0, request, 5, hostBytes.Length);
        }

        request[^2] = (byte)(port >> 8);
        request[^1] = (byte)(port & 0xFF);

        await stream.WriteAsync(request).ConfigureAwait(false);

        var header = new byte[4];

        if (await ReadExactAsync(stream, header).ConfigureAwait(false) != 4)
        {
            return false;
        }

        if (header[1] != 0x00)
        {
            Console.Error.WriteLine($"socks: отказ сервера (код {header[1]}) для {host}:{port}");
            return false;
        }

        var addressLength = header[3] switch
        {
            0x01 => 4,
            0x04 => 16,
            0x03 => 1,
            _ => 0
        };

        if (header[3] == 0x03)
        {
            var length = new byte[1];
            await ReadExactAsync(stream, length).ConfigureAwait(false);
            addressLength = length[0];
        }

        var drain = new byte[addressLength + 2];
        await ReadExactAsync(stream, drain).ConfigureAwait(false);
        return true;
    }

    private static async Task<int> ReadExactAsync(NetworkStream stream, byte[] buffer)
    {
        var offset = 0;

        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset)).ConfigureAwait(false);

            if (read <= 0)
            {
                return offset;
            }

            offset += read;
        }

        return offset;
    }

    /// <summary>Простой TCP-форвардер: используется на стороне хоста для доступа к 127.0.0.1:socks.</summary>
    public static async Task ForwardAsync(string listen, string target, CancellationToken cancellationToken)
    {
        var (host, port) = SplitEndpoint(listen);
        var (targetHost, targetPort) = SplitEndpoint(target);
        var listener = new TcpListener(IPAddress.Parse(host), port);

        try
        {
            listener.Start(128);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"forward: не удалось занять {listen}: {ex.Message}");
            Environment.Exit(4);
        }

        Console.Error.WriteLine($"forward: {listen} → {target}");

        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;

            try
            {
                client = await listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                continue;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    var upstream = new TcpClient();
                    await upstream.ConnectAsync(IPAddress.Parse(targetHost), targetPort).ConfigureAwait(false);
                    var a = client.GetStream();
                    var b = upstream.GetStream();
                    await Task.WhenAny(a.CopyToAsync(b), b.CopyToAsync(a)).ConfigureAwait(false);
                    upstream.Dispose();
                }
                catch
                {
                    // игнорируем обрыв
                }
                finally
                {
                    client.Dispose();
                }
            }, cancellationToken);
        }
    }

    /// <summary>UDP-DNS → TCP-DNS через relay (DNS уходит через туннель, без локального резолвера).</summary>
    public static async Task DnsAsync(string listen, string relay, string resolver, CancellationToken cancellationToken)
    {
        var (host, port) = SplitEndpoint(listen);
        var (relayHost, relayPort) = SplitEndpoint(relay);
        var (resolverHost, resolverPort) = SplitEndpoint(resolver);

        using var udp = new UdpClient(new IPEndPoint(IPAddress.Parse(host), port));
        Console.Error.WriteLine($"dns: udp {listen} → tcp {resolver} через relay {relay}");

        while (!cancellationToken.IsCancellationRequested)
        {
            UdpReceiveResult request;

            try
            {
                request = await udp.ReceiveAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                continue;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    var response = await QueryTcpAsync(request.Buffer, relayHost, relayPort, resolverHost, resolverPort).ConfigureAwait(false);

                    if (response != null)
                    {
                        await udp.SendAsync(response, response.Length, request.RemoteEndPoint).ConfigureAwait(false);
                    }
                }
                catch
                {
                    // ответ не получен — клиент повторит
                }
            }, cancellationToken);
        }
    }

    private static async Task<byte[]?> QueryTcpAsync(byte[] query, string relayHost, int relayPort, string resolverHost, int resolverPort)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Parse(relayHost), relayPort).ConfigureAwait(false);
        var stream = client.GetStream();

        if (!await Socks5HandshakeAsync(stream, resolverHost, resolverPort).ConfigureAwait(false))
        {
            return null;
        }

        var length = (byte[])[(byte)(query.Length >> 8), (byte)(query.Length & 0xFF)];
        await stream.WriteAsync(length).ConfigureAwait(false);
        await stream.WriteAsync(query).ConfigureAwait(false);

        var header = new byte[2];

        if (await ReadExactAsync(stream, header).ConfigureAwait(false) != 2)
        {
            return null;
        }

        var size = (header[0] << 8) | header[1];
        var response = new byte[size];

        return await ReadExactAsync(stream, response).ConfigureAwait(false) == size ? response : null;
    }

    private static (string Host, int Port) SplitEndpoint(string endpoint)
    {
        var index = endpoint.LastIndexOf(':');
        return (endpoint[..index], int.Parse(endpoint[(index + 1)..]));
    }
}

/// <summary>Реестр активных сессий (файл состояния для `har sessions`).</summary>
public sealed class SessionRegistry
{
    public static string FilePath => LinuxPaths.SystemPathsUsable
        ? "/run/honest-approuter/sessions.json"
        : "/tmp/har-sessions.json";

    public sealed class SessionInfo
    {
        public string Id { get; set; } = string.Empty;

        public string Profile { get; set; } = string.Empty;

        public string Backend { get; set; } = "namespace";

        public string Netns { get; set; } = string.Empty;

        public List<string> Command { get; set; } = new();

        public int SocksPort { get; set; }

        public int Pid { get; set; }

        public string User { get; set; } = Environment.UserName;

        public int Uid { get; set; }

        public DateTime StartedUtc { get; set; } = DateTime.UtcNow;

        public string State { get; set; } = "running";
    }

    private readonly AppLog _log;
    private readonly List<SessionInfo> _sessions;

    public SessionRegistry(AppLog log)
    {
        _log = log;
        _sessions = Load();
    }

    public SessionInfo Start(string id, string profile, string backend, string netns, IReadOnlyList<string> command, int socksPort)
    {
        var info = new SessionInfo
        {
            Id = id,
            Profile = profile,
            Backend = backend,
            Netns = netns,
            Command = command.ToList(),
            SocksPort = socksPort,
            Pid = Environment.ProcessId,
            Uid = ResolveUid()
        };

        _sessions.Add(info);
        Save();
        return info;
    }

    private static int ResolveUid()
    {
        var value = Environment.GetEnvironmentVariable("SUDO_UID");
        return int.TryParse(value, out var uid) ? uid : 0;
    }

    public void Finish(string id)
    {
        _sessions.RemoveAll(s => s.Id == id);
        Save();
    }

    public IReadOnlyList<SessionInfo> List()
    {
        // Убираем записи о процессах, которых уже нет.
        var dead = _sessions.Where(s => !ProcessExists(s.Pid)).ToList();

        if (dead.Count > 0)
        {
            _sessions.RemoveAll(s => dead.Contains(s));
            Save();
        }

        return _sessions;
    }

    public bool Stop(string id)
    {
        var session = _sessions.FirstOrDefault(s => s.Id == id);

        if (session == null)
        {
            return false;
        }

        try
        {
            if (ProcessExists(session.Pid))
            {
                using var process = Process.GetProcessById(session.Pid);
                process.Kill(entireProcessTree: true);
            }

            new NamespaceBackend(_log).Cleanup();
        }
        catch
        {
            // процесс мог завершиться
        }

        _sessions.Remove(session);
        Save();
        return true;
    }

    public int Cleanup()
    {
        var count = 0;

        foreach (var session in _sessions.ToList())
        {
            if (!ProcessExists(session.Pid))
            {
                _sessions.Remove(session);
                count++;
            }
        }

        Save();
        return count;
    }

    private static bool ProcessExists(int pid)
    {
        try
        {
            return pid > 0 && Directory.Exists($"/proc/{pid}");
        }
        catch
        {
            return false;
        }
    }

    private List<SessionInfo> Load()
    {
        try
        {
            return File.Exists(FilePath)
                ? System.Text.Json.JsonSerializer.Deserialize<List<SessionInfo>>(File.ReadAllText(FilePath)) ?? new()
                : new();
        }
        catch
        {
            return new();
        }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, System.Text.Json.JsonSerializer.Serialize(_sessions));
        }
        catch (Exception ex)
        {
            _log.Warn("реестр сессий: " + ex.Message);
        }
    }
}
