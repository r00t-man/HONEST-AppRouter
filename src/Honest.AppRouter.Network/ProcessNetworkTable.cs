using System.Net;
using System.Runtime.InteropServices;

namespace Honest.AppRouter.Network;

/// <summary>Строка таблицы TCP-соединений Windows с владельцем-процессом.</summary>
public sealed class TcpConnectionRow
{
    public int Pid { get; init; }

    public string ProcessName { get; init; } = string.Empty;

    public string LocalAddress { get; init; } = string.Empty;

    public int LocalPort { get; init; }

    public string RemoteAddress { get; init; } = string.Empty;

    public int RemotePort { get; init; }

    public string StateText { get; init; } = string.Empty;

    public bool IsLoopback =>
        RemoteAddress.StartsWith("127.", StringComparison.Ordinal) || RemoteAddress == "::1";
}

/// <summary>
/// Чтение системной таблицы TCP-соединений (GetExtendedTcpTable).
/// Даёт реальные активные соединения и их владельцев без установки драйверов.
/// </summary>
public static class ProcessNetworkTable
{
    private enum TcpTableClass
    {
        BasicAll = 2,
        OwnerPidAll = 5
    }

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(
        IntPtr pTcpTable,
        ref int pdwSize,
        bool bOrder,
        int ulAf,
        TcpTableClass tableClass,
        uint reserved);

    private const int AfInet = 2;
    private const int AfInet6 = 23;
    private const uint ErrorInsufficientBuffer = 122;

    public static List<TcpConnectionRow> GetConnections()
    {
        var rows = new List<TcpConnectionRow>();
        var processCache = new Dictionary<int, string>();

        Collect(AfInet, rows, processCache);
        Collect(AfInet6, rows, processCache);
        return rows;
    }

    /// <summary>Количество установленных соединений по имени процесса.</summary>
    public static Dictionary<string, int> CountEstablishedByProcess()
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var row in GetConnections())
        {
            if (row.StateText != "Established" || row.IsLoopback || string.IsNullOrEmpty(row.ProcessName))
            {
                continue;
            }

            counts[row.ProcessName] = counts.TryGetValue(row.ProcessName, out var existing) ? existing + 1 : 1;
        }

        return counts;
    }

    private static void Collect(int addressFamily, List<TcpConnectionRow> rows, Dictionary<int, string> cache)
    {
        var size = 0;
        var result = GetExtendedTcpTable(IntPtr.Zero, ref size, false, addressFamily, TcpTableClass.OwnerPidAll, 0);

        if (result != ErrorInsufficientBuffer || size <= 0)
        {
            return;
        }

        var buffer = Marshal.AllocHGlobal(size);

        try
        {
            result = GetExtendedTcpTable(buffer, ref size, false, addressFamily, TcpTableClass.OwnerPidAll, 0);
            if (result != 0)
            {
                return;
            }

            var count = Marshal.ReadInt32(buffer);
            var rowSize = addressFamily == AfInet
                ? Marshal.SizeOf<MibTcpRowOwnerPid>()
                : Marshal.SizeOf<MibTcpRowOwnerPidV6>();

            var rowPtr = IntPtr.Add(buffer, 4);

            for (var i = 0; i < count; i++)
            {
                var pointer = IntPtr.Add(rowPtr, i * rowSize);

                if (addressFamily == AfInet)
                {
                    var row = Marshal.PtrToStructure<MibTcpRowOwnerPid>(pointer);
                    rows.Add(new TcpConnectionRow
                    {
                        Pid = (int)row.OwningPid,
                        ProcessName = ResolveName((int)row.OwningPid, cache),
                        LocalAddress = ToAddress(row.LocalAddr),
                        LocalPort = ToPort(row.LocalPort),
                        RemoteAddress = ToAddress(row.RemoteAddr),
                        RemotePort = ToPort(row.RemotePort),
                        StateText = ToState(row.State)
                    });
                }
                else
                {
                    var row = Marshal.PtrToStructure<MibTcpRowOwnerPidV6>(pointer);
                    rows.Add(new TcpConnectionRow
                    {
                        Pid = (int)row.OwningPid,
                        ProcessName = ResolveName((int)row.OwningPid, cache),
                        LocalAddress = new IPAddress(row.LocalAddr).ToString(),
                        LocalPort = ToPort(row.LocalPort),
                        RemoteAddress = new IPAddress(row.RemoteAddr).ToString(),
                        RemotePort = ToPort(row.RemotePort),
                        StateText = ToState(row.State)
                    });
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static string ResolveName(int pid, Dictionary<int, string> cache)
    {
        if (cache.TryGetValue(pid, out var cached))
        {
            return cached;
        }

        string name;
        try
        {
            name = System.Diagnostics.Process.GetProcessById(pid).ProcessName + ".exe";
        }
        catch
        {
            name = $"pid-{pid}";
        }

        cache[pid] = name;
        return name;
    }

    private static string ToAddress(uint address)
    {
        var bytes = BitConverter.GetBytes(address);
        return $"{bytes[0]}.{bytes[1]}.{bytes[2]}.{bytes[3]}";
    }

    private static int ToPort(uint port) => (ushort)IPAddress.NetworkToHostOrder((short)(port & 0xFFFF));

    private static string ToState(uint state) => state switch
    {
        1 => "Closed",
        2 => "Listen",
        3 => "SynSent",
        4 => "SynReceived",
        5 => "Established",
        6 => "FinWait1",
        7 => "FinWait2",
        8 => "CloseWait",
        9 => "Closing",
        10 => "LastAck",
        11 => "TimeWait",
        12 => "DeleteTcb",
        _ => $"State{state}"
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct MibTcpRowOwnerPid
    {
        public uint State;
        public uint LocalAddr;
        public uint LocalPort;
        public uint RemoteAddr;
        public uint RemotePort;
        public uint OwningPid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MibTcpRowOwnerPidV6
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public byte[] LocalAddr;

        public uint LocalScopeId;
        public uint LocalPort;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public byte[] RemoteAddr;

        public uint RemoteScopeId;
        public uint RemotePort;
        public uint State;
        public uint OwningPid;
    }
}
