using System.Runtime.InteropServices;

namespace GamingHub.Services;

/// <summary>Windows-API für den Netzwerk-Monitor (WLAN, Route, TCP-Statistik).</summary>
internal static class NetNative
{
    public const int AF_INET = 2, AF_INET6 = 23, TCP_TABLE_OWNER_PID_ALL = 5, MIB_TCP_STATE_ESTAB = 5;

    [DllImport("iphlpapi.dll")]
    public static extern uint GetBestInterface(uint destAddr, out uint bestIfIndex);

    [DllImport("iphlpapi.dll")]
    public static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool sort, int af, int tableClass, uint reserved);

    // ---- Datenmenge pro TCP-Verbindung (ESTATS, braucht Admin/System zum Einschalten) ----
    public const int TcpConnectionEstatsData = 1;

    [DllImport("iphlpapi.dll")]
    public static extern uint SetPerTcpConnectionEStats(byte[] row, int estatsType, byte[] rw, uint rwVersion, uint rwSize, uint offset);
    [DllImport("iphlpapi.dll")]
    public static extern uint SetPerTcp6ConnectionEStats(byte[] row, int estatsType, byte[] rw, uint rwVersion, uint rwSize, uint offset);
    [DllImport("iphlpapi.dll")]
    public static extern uint GetPerTcpConnectionEStats(byte[] row, int estatsType, IntPtr rw, uint rwVersion, uint rwSize,
        IntPtr ros, uint rosVersion, uint rosSize, byte[] rod, uint rodVersion, uint rodSize);
    [DllImport("iphlpapi.dll")]
    public static extern uint GetPerTcp6ConnectionEStats(byte[] row, int estatsType, IntPtr rw, uint rwVersion, uint rwSize,
        IntPtr ros, uint rosVersion, uint rosSize, byte[] rod, uint rodVersion, uint rodSize);

    // ---- WLAN ----
    public const int WlanOpcodeCurrentConnection = 7, WlanOpcodeChannelNumber = 8;
    public const uint ERROR_ACCESS_DENIED = 5, ERROR_INVALID_STATE = 5023;

    [DllImport("wlanapi.dll")]
    public static extern uint WlanOpenHandle(uint clientVersion, IntPtr reserved, out uint negotiatedVersion, out IntPtr handle);
    [DllImport("wlanapi.dll")]
    public static extern uint WlanCloseHandle(IntPtr handle, IntPtr reserved);
    [DllImport("wlanapi.dll")]
    public static extern uint WlanEnumInterfaces(IntPtr handle, IntPtr reserved, out IntPtr interfaceList);
    [DllImport("wlanapi.dll")]
    public static extern uint WlanQueryInterface(IntPtr handle, ref Guid interfaceGuid, int opCode, IntPtr reserved,
        out uint dataSize, out IntPtr data, IntPtr opcodeValueType);
    [DllImport("wlanapi.dll")]
    public static extern void WlanFreeMemory(IntPtr memory);
}

/// <summary>Eine TCP-Verbindung (IPv4 oder IPv6) samt Prozess.</summary>
internal sealed record TcpConn(bool V6, byte[] Local, uint LocalScope, uint LocalPort, byte[] Remote, uint RemoteScope, uint RemotePort, uint State, int Pid)
{
    public string Key => $"{(V6 ? 6 : 4)}|{Convert.ToHexString(Local)}|{LocalPort}|{Convert.ToHexString(Remote)}|{RemotePort}";

    /// <summary>MIB_TCPROW (20 Byte) bzw. MIB_TCP6ROW (52 Byte) für die ESTATS-Funktionen.</summary>
    public byte[] ToEstatsRow()
    {
        if (!V6)
        {
            var r = new byte[20];
            BitConverter.TryWriteBytes(r.AsSpan(0), State);
            Local.CopyTo(r, 4);
            BitConverter.TryWriteBytes(r.AsSpan(8), LocalPort);
            Remote.CopyTo(r, 12);
            BitConverter.TryWriteBytes(r.AsSpan(16), RemotePort);
            return r;
        }
        var b = new byte[52];
        BitConverter.TryWriteBytes(b.AsSpan(0), State);
        Local.CopyTo(b, 4);
        BitConverter.TryWriteBytes(b.AsSpan(20), LocalScope);
        BitConverter.TryWriteBytes(b.AsSpan(24), LocalPort);
        Remote.CopyTo(b, 28);
        BitConverter.TryWriteBytes(b.AsSpan(44), RemoteScope);
        BitConverter.TryWriteBytes(b.AsSpan(48), RemotePort);
        return b;
    }
}

internal static class TcpTable
{
    /// <summary>Alle TCP-Verbindungen mit Prozess-ID. Leere Liste bei Fehler.</summary>
    public static List<TcpConn> Read(bool v6)
    {
        var list = new List<TcpConn>();
        int af = v6 ? NetNative.AF_INET6 : NetNative.AF_INET;
        int size = 0;
        NetNative.GetExtendedTcpTable(IntPtr.Zero, ref size, false, af, NetNative.TCP_TABLE_OWNER_PID_ALL, 0);
        if (size <= 0) return list;
        IntPtr buf = IntPtr.Zero;
        try
        {
            uint rc = 122; // ERROR_INSUFFICIENT_BUFFER
            for (int attempt = 0; attempt < 3 && rc == 122; attempt++)
            {
                if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf);
                size += 8192;
                buf = Marshal.AllocHGlobal(size);
                rc = NetNative.GetExtendedTcpTable(buf, ref size, false, af, NetNative.TCP_TABLE_OWNER_PID_ALL, 0);
            }
            if (rc != 0) return list;

            int count = Marshal.ReadInt32(buf);
            int rowSize = v6 ? 56 : 24;
            if (count < 0 || 4 + (long)count * rowSize > size) return list;
            var row = new byte[rowSize];
            for (int i = 0; i < count; i++)
            {
                Marshal.Copy(buf + 4 + i * rowSize, row, 0, rowSize);
                if (!v6)
                {
                    // MIB_TCPROW_OWNER_PID: state, localAddr, localPort, remoteAddr, remotePort, pid
                    list.Add(new TcpConn(false, row[4..8], 0, BitConverter.ToUInt32(row, 8), row[12..16], 0,
                        BitConverter.ToUInt32(row, 16), BitConverter.ToUInt32(row, 0), (int)BitConverter.ToUInt32(row, 20)));
                }
                else
                {
                    // MIB_TCP6ROW_OWNER_PID: local[16], localScope, localPort, remote[16], remoteScope, remotePort, state, pid
                    list.Add(new TcpConn(true, row[0..16], BitConverter.ToUInt32(row, 16), BitConverter.ToUInt32(row, 20),
                        row[24..40], BitConverter.ToUInt32(row, 40), BitConverter.ToUInt32(row, 44),
                        BitConverter.ToUInt32(row, 48), (int)BitConverter.ToUInt32(row, 52)));
                }
            }
        }
        finally { if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf); }
        return list;
    }
}
