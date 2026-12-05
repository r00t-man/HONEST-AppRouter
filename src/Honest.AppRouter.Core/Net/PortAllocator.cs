using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Honest.AppRouter.Core.Net;

/// <summary>
/// Подбор свободных портов. Проверяет и TCP-листенер, и активные соединения,
/// чтобы не занять порт, который уже использует другой VPN-клиент.
/// </summary>
public static class PortAllocator
{
    public static bool IsFree(int port, IPAddress? address = null)
    {
        if (port is < 1 or > 65535)
        {
            return false;
        }

        var ip = address ?? IPAddress.Loopback;

        try
        {
            var listener = new TcpListener(ip, port);
            listener.Start();
            listener.Stop();
        }
        catch (SocketException)
        {
            return false;
        }

        return !IsPortInUse(port);
    }

    /// <summary>Проверка через таблицу соединений Windows (охватывает и чужие процессы).</summary>
    public static bool IsPortInUse(int port)
    {
        try
        {
            return IPGlobalProperties.GetIPGlobalProperties()
                .GetActiveTcpListeners()
                .Any(endpoint => endpoint.Port == port);
        }
        catch
        {
            return false;
        }
    }

    public static int FindFree(int preferred, int range = 200)
    {
        for (var port = preferred; port < preferred + range && port <= 65535; port++)
        {
            if (IsFree(port))
            {
                return port;
            }
        }

        // Fallback: эфемерный порт от системы.
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var assigned = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return assigned;
    }

    /// <summary>Базовые порты, которые мы не трогаем: их занимают Happ, sing-box, v2rayN.</summary>
    public static readonly int[] ReservedCommonPorts =
    {
        1080, 1081, 1082, 2080, 2081, 7890, 7891, 7892, 7897, 7898, 8080, 8118, 9050, 9090, 10808, 10809
    };
}
