using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using GamingHub.Core;

namespace GamingHub.Services;

/// <summary>
/// Misst Ping, Jitter und Paketverlust. Ziel ist der Server, mit dem das Spiel verbunden ist.
/// Antwortet der nicht auf Ping (viele Spielserver blocken das), wird ein Referenz-Server genutzt.
/// </summary>
public sealed class PingService : IDisposable
{
    private readonly PingStats _stats = new(30);
    private readonly CancellationTokenSource _cts = new();
    private volatile int _gamePid;
    private volatile bool _reset;
    private IPAddress? _target;
    private readonly HashSet<string> _blocked = new();

    public string FallbackHost { get; set; } = "1.1.1.1";
    public string TargetText { get; private set; } = "–";
    public bool UsingGameServer { get; private set; }

    public PingSnapshot Snapshot() => _stats.Snapshot();

    /// <summary>Letzte 120 Messungen (1 pro Sekunde) für das Diagramm auf der Netzwerk-Seite.</summary>
    public RollingSeries History { get; } = new(120);

    public void SetGame(int? pid)
    {
        _gamePid = pid ?? 0;
        _reset = true; // wird im Mess-Thread ausgeführt
    }

    public void Start()
    {
        Task.Run(async () =>
        {
            using var ping = new Ping();
            int tick = 0;
            while (!_cts.IsCancellationRequested)
            {
                try
                {
                    if (_reset)
                    {
                        _reset = false;
                        _blocked.Clear();
                        _target = null;
                        _stats.Clear();
                    }
                    // Alle 10 s oder bei Bedarf das Ziel neu bestimmen
                    if (_target == null || tick % 10 == 0) ChooseTarget();
                    tick++;

                    double? rtt = null;
                    if (_target != null)
                    {
                        var reply = await ping.SendPingAsync(_target, 1000);
                        if (reply.Status == IPStatus.Success) rtt = reply.RoundtripTime;
                    }
                    _stats.Add(rtt);
                    History.Add(rtt);

                    // Spielserver antwortet nicht auf Ping -> sperren und Referenz nutzen
                    if (UsingGameServer && _stats.ConsecutiveLosses >= 4 && _target != null)
                    {
                        _blocked.Add(_target.ToString());
                        History.MarkTrailingLossAsGap(4);
                        _target = null;
                        _stats.Clear();
                    }
                }
                catch { _stats.Add(null); History.Add(null); }

                try { await Task.Delay(1000, _cts.Token); } catch (TaskCanceledException) { break; }
            }
        });
    }

    private void ChooseTarget()
    {
        var game = _gamePid != 0 ? GameServerAddress(_gamePid) : null;
        if (game != null)
        {
            if (!game.Equals(_target)) _stats.Clear();
            _target = game;
            UsingGameServer = true;
            TargetText = $"Spielserver {game}";
            return;
        }

        UsingGameServer = false;
        try
        {
            var fb = IPAddress.TryParse(FallbackHost, out var ip)
                ? ip
                : Dns.GetHostAddresses(FallbackHost).FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork);
            if (fb != null && !fb.Equals(_target)) _stats.Clear();
            _target = fb;
            TargetText = $"Referenz {FallbackHost}";
        }
        catch
        {
            _target = null;
            TargetText = "Kein Internet?";
        }
    }

    /// <summary>Öffentliche TCP-Gegenstelle des Spielprozesses (z. B. Spiel- oder Matchmaking-Server).</summary>
    private IPAddress? GameServerAddress(int pid)
    {
        int size = 0;
        Native.GetExtendedTcpTable(IntPtr.Zero, ref size, true, Native.AF_INET, Native.TCP_TABLE_OWNER_PID_ALL, 0);
        if (size <= 0) return null;
        IntPtr buf = IntPtr.Zero;
        try
        {
            uint rc = 122; // ERROR_INSUFFICIENT_BUFFER
            for (int attempt = 0; attempt < 3 && rc == 122; attempt++)
            {
                if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf);
                size += 4096; // Reserve, falls neue Verbindungen dazukommen
                buf = Marshal.AllocHGlobal(size);
                rc = Native.GetExtendedTcpTable(buf, ref size, true, Native.AF_INET, Native.TCP_TABLE_OWNER_PID_ALL, 0);
            }
            if (rc != 0) return null;
            int count = Marshal.ReadInt32(buf);
            int rowSize = Marshal.SizeOf<Native.MIB_TCPROW_OWNER_PID>();
            var ptr = buf + 4;
            for (int i = 0; i < count; i++, ptr += rowSize)
            {
                var row = Marshal.PtrToStructure<Native.MIB_TCPROW_OWNER_PID>(ptr);
                if (row.owningPid != pid || row.state != Native.MIB_TCP_STATE_ESTAB) continue;
                var ip = new IPAddress(row.remoteAddr);
                if (IpUtil.IsPublicIPv4(ip) && !_blocked.Contains(ip.ToString())) return ip;
            }
        }
        finally { if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf); }
        return null;
    }

    public void Dispose() => _cts.Cancel();
}
