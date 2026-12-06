using System.Diagnostics;
using GamingHub.Services;

namespace GamingHub.Service;

public sealed record AppTraffic(string Name, double DownMbps, double UpMbps);

public sealed record NetReply(AppTraffic[] Apps, string? Error);

/// <summary>
/// Läuft im Dienst: misst, welches Programm gerade wie viel herunter- und hochlädt.
/// Grundlage sind die TCP-Statistiken von Windows (ESTATS) – sie lassen sich nur mit Systemrechten einschalten.
/// Erfasst werden TCP-Verbindungen, also Downloads, Updates, Streams und Browser. UDP-Verkehr
/// (Spiele selbst, Sprachchat) zählt Windows so nicht mit.
/// </summary>
internal sealed class NetUsageMonitor
{
    private sealed class Conn
    {
        public int Pid;
        public ulong In, Out;
        public bool Seen;
    }

    private readonly Dictionary<string, Conn> _conns = new();
    private readonly Dictionary<int, string> _names = new();
    private readonly object _lock = new();
    private DateTime _lastSample = DateTime.MinValue;
    private AppTraffic[] _top = Array.Empty<AppTraffic>();
    private string? _error;
    private int _samples;
    private static readonly byte[] EnableRw = { 1 };

    public NetReply Current
    {
        get { lock (_lock) return new NetReply(_top, _error); }
    }

    /// <summary>Einmal pro Sekunde aufrufen (nur solange der Hub die Netzwerk-Seite zeigt).</summary>
    public void Sample()
    {
        var now = DateTime.UtcNow;
        double sec = (now - _lastSample).TotalSeconds;
        bool baselineOnly = sec > 5; // nach Pause: erst neu einlesen, sonst riesige Sprünge
        _lastSample = now;

        var perPid = new Dictionary<int, (ulong down, ulong up)>();
        int failures = 0, total = 0;

        foreach (var c in _conns.Values) c.Seen = false;

        foreach (var v6 in new[] { false, true })
        {
            foreach (var conn in TcpTable.Read(v6))
            {
                if (conn.State != NetNative.MIB_TCP_STATE_ESTAB || conn.Pid <= 0 || IsLocal(conn)) continue;
                total++;
                var row = conn.ToEstatsRow();
                var rod = new byte[96]; // TCP_ESTATS_DATA_ROD_v0
                uint rc = v6
                    ? NetNative.GetPerTcp6ConnectionEStats(row, NetNative.TcpConnectionEstatsData, IntPtr.Zero, 0, 0, IntPtr.Zero, 0, 0, rod, 0, (uint)rod.Length)
                    : NetNative.GetPerTcpConnectionEStats(row, NetNative.TcpConnectionEstatsData, IntPtr.Zero, 0, 0, IntPtr.Zero, 0, 0, rod, 0, (uint)rod.Length);

                var key = conn.Key;
                bool known = _conns.TryGetValue(key, out var state);
                if (rc != 0)
                {
                    // Noch nie eingeschaltet -> einschalten; zählt ab dem nächsten Durchlauf
                    if (Enable(row, v6) != 0) failures++;
                    _conns.Remove(key);
                    continue;
                }

                ulong bytesOut = BitConverter.ToUInt64(rod, 0);  // DataBytesOut
                ulong bytesIn = BitConverter.ToUInt64(rod, 16);  // DataBytesIn

                // Zählung war bei neuen Verbindungen noch aus -> einschalten, ab dem nächsten Mal zählen
                if (!known && bytesIn == 0 && bytesOut == 0 && Enable(row, v6) != 0) failures++;

                if (known && !baselineOnly && state!.Pid == conn.Pid && bytesIn >= state.In && bytesOut >= state.Out)
                {
                    perPid.TryGetValue(conn.Pid, out var sum);
                    perPid[conn.Pid] = (sum.down + (bytesIn - state.In), sum.up + (bytesOut - state.Out));
                }

                state ??= new Conn();
                state.Pid = conn.Pid;
                state.In = bytesIn;
                state.Out = bytesOut;
                state.Seen = true;
                _conns[key] = state;
            }
        }

        // Geschlossene Verbindungen vergessen
        foreach (var k in _conns.Where(p => !p.Value.Seen).Select(p => p.Key).ToList()) _conns.Remove(k);
        if (_conns.Count > 20000) _conns.Clear(); // Notbremse
        if (++_samples % 60 == 0) _names.Clear(); // Prozess-IDs werden wiederverwendet

        var top = baselineOnly || sec <= 0
            ? Array.Empty<AppTraffic>()
            : perPid
                .GroupBy(p => NameOf(p.Key))
                .Select(g => new AppTraffic(g.Key,
                    g.Sum(x => (double)x.Value.down) * 8 / sec / 1_000_000,
                    g.Sum(x => (double)x.Value.up) * 8 / sec / 1_000_000))
                .Where(a => a.DownMbps + a.UpMbps >= 0.01) // ab ~1 kB/s
                .OrderByDescending(a => a.DownMbps + a.UpMbps)
                .Take(6)
                .ToArray();

        lock (_lock)
        {
            _top = top;
            _error = total > 0 && failures == total ? "Windows liefert keine Verbindungsdaten" : null;
        }
    }

    /// <summary>Verbindungen innerhalb des PCs (127.0.0.1, ::1) sind kein Internet.</summary>
    private static bool IsLocal(TcpConn c)
    {
        var r = c.Remote;
        if (!c.V6) return r[0] == 127;
        bool loop6 = r.AsSpan(0, 15).IndexOfAnyExcept((byte)0) < 0 && r[15] == 1;
        bool mapped127 = r.AsSpan(0, 10).IndexOfAnyExcept((byte)0) < 0 && r[10] == 0xFF && r[11] == 0xFF && r[12] == 127;
        return loop6 || mapped127;
    }

    /// <summary>Hub hat die Netzwerk-Seite zu – alte Werte nicht mehr anzeigen.</summary>
    public void Reset()
    {
        lock (_lock) { _top = Array.Empty<AppTraffic>(); _error = null; }
    }

    private static uint Enable(byte[] row, bool v6) => v6
        ? NetNative.SetPerTcp6ConnectionEStats(row, NetNative.TcpConnectionEstatsData, EnableRw, 0, 1, 0)
        : NetNative.SetPerTcpConnectionEStats(row, NetNative.TcpConnectionEstatsData, EnableRw, 0, 1, 0);

    private string NameOf(int pid)
    {
        if (_names.TryGetValue(pid, out var n)) return n;
        try
        {
            using var p = Process.GetProcessById(pid);
            n = p.ProcessName;
        }
        catch { n = pid == 4 ? "System" : $"Prozess {pid}"; }
        _names[pid] = n;
        return n;
    }
}
