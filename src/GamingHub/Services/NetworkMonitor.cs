using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using GamingHub.Core;

namespace GamingHub.Services;

public sealed record NetConnInfo(
    string Adapter,
    bool Wifi,
    long LinkMbps,
    string? Gateway,
    double DownMbps,
    double UpMbps,
    int? SignalPercent = null,
    int? Channel = null,
    string? Band = null,
    string? WifiStandard = null,
    double? WifiRateMbps = null,
    string? WifiNote = null)
{
    public static readonly NetConnInfo None = new("Keine Verbindung", false, 0, null, 0, 0);
}

/// <summary>
/// Läuft im Hub (ohne Admin): findet die aktive Verbindung (LAN oder WLAN), pingt den Router,
/// misst den gesamten Datenverkehr und liest die WLAN-Signalstärke.
/// </summary>
public sealed class NetworkMonitor : IDisposable
{
    private readonly CancellationTokenSource _cts = new();
    private readonly PingStats _router = new(30);
    private volatile NetConnInfo _info = NetConnInfo.None;
    private IntPtr _wlan = IntPtr.Zero;
    private bool _wlanUnavailable;

    public RollingSeries RouterHistory { get; } = new(120);
    public RollingSeries DownHistory { get; } = new(120);
    public NetConnInfo Info => _info;
    public PingSnapshot Router() => _router.Snapshot();

    public void Start() => Task.Run(Loop);

    private async Task Loop()
    {
        using var ping = new Ping();
        NetworkInterface? nic = null;
        IPAddress? gateway = null;
        long lastRx = -1, lastTx = -1;
        DateTime lastTime = DateTime.UtcNow;
        int tick = 0;
        (int? sig, int? ch, string? band, string? std, double? rate, string? note) wifi = default;

        while (!_cts.IsCancellationRequested)
        {
            try
            {
                if (nic == null || tick % 10 == 0)
                {
                    var found = FindActive();
                    if (found?.Id != nic?.Id) { lastRx = lastTx = -1; _router.Clear(); }
                    nic = found;
                    gateway = nic == null ? null : GatewayOf(nic);
                }
                tick++;

                // Router anpingen
                double? rtt = null;
                if (gateway != null)
                {
                    try
                    {
                        var reply = await ping.SendPingAsync(gateway, 1000);
                        if (reply.Status == IPStatus.Success) rtt = Math.Max(reply.RoundtripTime, 0.5); // <1 ms wird als 0 gemeldet
                    }
                    catch (PingException) { }
                }
                if (gateway != null) { _router.Add(rtt); RouterHistory.Add(rtt); }
                else { _router.Clear(); RouterHistory.Add(double.NaN); }

                // Datenverkehr der Verbindung
                double down = 0, up = 0;
                if (nic != null)
                {
                    try
                    {
                        var st = nic.GetIPStatistics();
                        var now = DateTime.UtcNow;
                        double sec = Math.Max(0.2, (now - lastTime).TotalSeconds);
                        if (lastRx >= 0 && st.BytesReceived >= lastRx && st.BytesSent >= lastTx)
                        {
                            down = (st.BytesReceived - lastRx) * 8 / sec / 1_000_000;
                            up = (st.BytesSent - lastTx) * 8 / sec / 1_000_000;
                        }
                        lastRx = st.BytesReceived;
                        lastTx = st.BytesSent;
                        lastTime = now;
                    }
                    catch (NetworkInformationException) { lastRx = lastTx = -1; }
                }
                DownHistory.Add(down);

                bool isWifi = nic?.NetworkInterfaceType == NetworkInterfaceType.Wireless80211;
                if (isWifi && (tick % 3 == 1)) wifi = QueryWifi(nic!.Id);
                if (!isWifi) wifi = default;

                _info = nic == null
                    ? NetConnInfo.None
                    : new NetConnInfo(nic.Name, isWifi, nic.Speed > 0 ? nic.Speed / 1_000_000 : 0, gateway?.ToString(), down, up,
                        wifi.sig, wifi.ch, wifi.band, wifi.std, wifi.rate, wifi.note);
            }
            catch
            {
                // Netzwerkkarte verschwunden o. Ä. – beim nächsten Durchlauf neu suchen
                nic = null;
            }

            try { await Task.Delay(1000, _cts.Token); } catch (TaskCanceledException) { break; }
        }
    }

    /// <summary>Die Netzwerkkarte, über die Windows ins Internet geht.</summary>
    private static NetworkInterface? FindActive()
    {
        var all = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up
                        && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
            .ToList();

        if (NetNative.GetBestInterface(BitConverter.ToUInt32(IPAddress.Parse("1.1.1.1").GetAddressBytes(), 0), out uint idx) == 0)
        {
            foreach (var n in all)
            {
                try
                {
                    if (n.GetIPProperties().GetIPv4Properties()?.Index == idx) return n;
                }
                catch (NetworkInformationException) { }
            }
        }
        return all.FirstOrDefault(n => GatewayOf(n) != null);
    }

    private static IPAddress? GatewayOf(NetworkInterface n)
    {
        try
        {
            return n.GetIPProperties().GatewayAddresses
                .Select(g => g.Address)
                .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any));
        }
        catch { return null; }
    }

    private (int?, int?, string?, string?, double?, string?) QueryWifi(string nicId)
    {
        if (_wlanUnavailable) return (null, null, null, null, null, "WLAN-Dienst nicht verfügbar");
        if (!Guid.TryParse(nicId, out var guid)) return default;
        try
        {
            if (_wlan == IntPtr.Zero && NetNative.WlanOpenHandle(2, IntPtr.Zero, out _, out _wlan) != 0)
            {
                _wlan = IntPtr.Zero;
                _wlanUnavailable = true;
                return (null, null, null, null, null, "WLAN-Dienst nicht verfügbar");
            }

            uint rc = NetNative.WlanQueryInterface(_wlan, ref guid, NetNative.WlanOpcodeCurrentConnection, IntPtr.Zero,
                out uint size, out IntPtr data, IntPtr.Zero);
            if (rc == NetNative.ERROR_ACCESS_DENIED)
                return (null, null, null, null, null,
                    "Signalstärke gesperrt: Windows-Einstellungen › Datenschutz › Standort › „Desktop-Apps Zugriff auf Standort erlauben“ einschalten.");
            if (rc != 0) return default;

            int? signal = null, phy = null;
            double? rate = null;
            try
            {
                // WLAN_CONNECTION_ATTRIBUTES: wlanAssociationAttributes beginnt bei 520,
                // darin dot11PhyType (+48 = 568), wlanSignalQuality (576), ulRxRate in kbit/s (580)
                if (size >= 584)
                {
                    phy = Marshal.ReadInt32(data, 568);
                    signal = Math.Clamp(Marshal.ReadInt32(data, 576), 0, 100);
                    rate = Marshal.ReadInt32(data, 580) / 1000.0;
                }
            }
            finally { NetNative.WlanFreeMemory(data); }

            int? channel = null;
            if (NetNative.WlanQueryInterface(_wlan, ref guid, NetNative.WlanOpcodeChannelNumber, IntPtr.Zero,
                    out uint s2, out IntPtr d2, IntPtr.Zero) == 0)
            {
                try { if (s2 >= 4) channel = Marshal.ReadInt32(d2); }
                finally { NetNative.WlanFreeMemory(d2); }
            }

            // Wi-Fi 6E/7 kann auch 6 GHz sein, dort gibt es ebenfalls kleine Kanalnummern -> Band dann offen lassen
            bool may6GHz = phy is 10 or 11;
            string? band = channel switch
            {
                null or <= 0 => null,
                <= 14 => may6GHz ? null : "2,4 GHz",
                _ => may6GHz ? "5/6 GHz" : "5 GHz",
            };
            string? std = phy switch
            {
                7 => "Wi-Fi 4",
                8 => "Wi-Fi 5",
                10 => "Wi-Fi 6",
                11 => "Wi-Fi 7",
                4 => "802.11a",
                5 => "802.11b",
                6 => "802.11g",
                _ => null,
            };
            return (signal, channel, band, std, rate, null);
        }
        catch (DllNotFoundException)
        {
            _wlanUnavailable = true;
            return (null, null, null, null, null, "WLAN-Dienst nicht verfügbar");
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        // Handle nicht schließen, solange der Mess-Thread es evtl. noch benutzt – das erledigt Windows beim Beenden.
    }
}
