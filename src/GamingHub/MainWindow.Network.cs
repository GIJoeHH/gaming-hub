using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using GamingHub.Core;
using GamingHub.Services;

namespace GamingHub;

public sealed class AppTrafficItem
{
    public string Name { get; init; } = "";
    public string Rate { get; init; } = "";
    public double BarWidth { get; init; }
}

/// <summary>Netzwerk-Seite: Diagnose, Router/Internet/Verbindung, Verlauf, Datenverkehr, Speedtest.</summary>
public partial class MainWindow
{
    private readonly NetworkMonitor _net = new();
    private readonly ObservableCollection<AppTrafficItem> _appTraffic = new();
    private CancellationTokenSource? _speedCts;
    private string _appTrafficSignature = "";

    private static readonly Brush RouterBrush = Freeze(Color.FromRgb(0xB3, 0x7C, 0xFF));

    private void InitNetwork()
    {
        AppTrafficList.ItemsSource = _appTraffic;
        _net.Start();
    }

    /// <summary>Jede Sekunde aus Tick(): Diagnose fürs Dashboard, Details nur wenn die Seite offen ist.</summary>
    private void UpdateNetwork(PingSnapshot internet)
    {
        var info = _net.Info;
        var router = _net.Router();
        var verdict = NetDiagnosis.Evaluate(router, internet, info.Wifi, info.DownMbps);
        var levelBrush = BrushOf(verdict.Level);

        DashNetVerdict.Text = verdict.Level == NetLevel.Unknown ? "" : "● " + verdict.Title;
        DashNetVerdict.Foreground = levelBrush;

        bool visible = NetworkPage.Visibility == Visibility.Visible;
        _client.WantNet = visible;
        if (!visible) return;

        // Diagnose
        NetVerdictDot.Fill = levelBrush;
        NetVerdictTitle.Text = verdict.Title;
        NetVerdictTitle.Foreground = verdict.Level == NetLevel.Unknown ? Brushes.White : levelBrush;
        NetVerdictDetail.Text = verdict.Detail;

        // Router
        RouterPingText.Text = router.AvgMs is double ra ? (ra < 2 ? "<2" : ra.ToString("0")) : "–";
        RouterPingText.Foreground = NetDiagnosis.RateRouter(router, info.Wifi) is NetLevel.Warn or NetLevel.Bad
            ? BrushOf(NetDiagnosis.RateRouter(router, info.Wifi)) : Brushes.White;
        RouterDetail.Text = router.AvgMs.HasValue
            ? $"Schwankung {router.JitterMs:0} ms · Verlust {router.LossPercent:0} %"
            : router.LossPercent > 0 ? "Router antwortet nicht auf Ping" : "–";
        RouterAddress.Text = info.Gateway != null ? $"Router: {info.Gateway}" : "Kein Router gefunden";

        // Internet
        NetPingText.Text = internet.AvgMs is double ia ? ia.ToString("0") : "–";
        NetPingText.Foreground = NetDiagnosis.RateInternet(internet) is NetLevel.Warn or NetLevel.Bad
            ? BrushOf(NetDiagnosis.RateInternet(internet)) : Brushes.White;
        NetPingDetail.Text = internet.AvgMs.HasValue || internet.LossPercent > 0
            ? $"Schwankung {internet.JitterMs:0} ms · Verlust {internet.LossPercent:0} %"
            : "–";
        NetPingTarget.Text = _ping.TargetText;

        // Verbindung
        UpdateConnection(info);

        // Verlauf
        NetGraphControl.InternetBrush = (Brush)FindResource("AccentBrush");
        NetGraphControl.RouterBrush = RouterBrush;
        NetGraphControl.SetValues(_ping.History.ToArray(), _net.RouterHistory.ToArray());

        UpdateAppTraffic();
    }

    private void UpdateConnection(NetConnInfo info)
    {
        string link = info.LinkMbps >= 1000 ? $"{info.LinkMbps / 1000.0:0.#} Gbit/s" : $"{info.LinkMbps} Mbit/s";
        ConnTraffic.Text = info.Gateway == null && info.LinkMbps == 0
            ? ""
            : $"Gerade: ↓ {info.DownMbps:0.0} Mbit/s   ↑ {info.UpMbps:0.0} Mbit/s";

        if (info == NetConnInfo.None)
        {
            ConnType.Text = "–";
            ConnSignal.Text = "";
            ConnDetail.Text = "Keine aktive Netzwerkverbindung gefunden.";
            ConnHint.Visibility = Visibility.Collapsed;
            return;
        }

        if (!info.Wifi)
        {
            ConnType.Text = "LAN";
            ConnSignal.Text = "Kabel ✔";
            ConnSignal.Foreground = OkBrush;
            ConnDetail.Text = $"{info.Adapter} · {link}";
            ConnHint.Visibility = info.LinkMbps is > 0 and < 1000 ? Visibility.Visible : Visibility.Collapsed;
            ConnHint.Text = "Das Kabel läuft nur mit 100 Mbit/s – meist ein altes oder beschädigtes Kabel (Cat5) oder ein schlechter Stecker.";
            return;
        }

        ConnType.Text = "WLAN";
        if (info.SignalPercent is int sig)
        {
            ConnSignal.Text = $"Signal {sig} %";
            ConnSignal.Foreground = sig >= 70 ? OkBrush : sig >= 45 ? WarnBrush : AlarmBrush;
        }
        else
        {
            ConnSignal.Text = "";
        }
        var parts = new List<string>();
        if (info.Band != null) parts.Add(info.Band + (info.Channel is int ch ? $" (Kanal {ch})" : ""));
        if (info.WifiStandard != null) parts.Add(info.WifiStandard);
        if (info.WifiRateMbps is double r && r > 0) parts.Add($"{r:0} Mbit/s Funk");
        ConnDetail.Text = parts.Count > 0 ? string.Join(" · ", parts) : info.Adapter;

        string? hint = info.WifiNote;
        if (hint == null && info.SignalPercent is < 50)
            hint = "Schwaches WLAN-Signal. Näher an den Router, Router frei aufstellen – oder LAN-Kabel / Powerline nutzen.";
        else if (hint == null && info.Band == "2,4 GHz")
            hint = "Verbunden über 2,4 GHz: das ist oft voll und langsamer. Wenn möglich das 5-GHz-WLAN des Routers nutzen.";
        else if (hint == null)
            hint = "Tipp: Für Online-Spiele ist ein LAN-Kabel immer stabiler als WLAN.";
        ConnHint.Text = hint;
        ConnHint.Foreground = info.WifiNote != null || info.SignalPercent is < 50 || info.Band == "2,4 GHz" ? WarnBrush : MutedBrushOf();
        ConnHint.Visibility = Visibility.Visible;
    }

    private Brush MutedBrushOf() => (Brush)FindResource("MutedBrush");

    private void UpdateAppTraffic()
    {
        if (!_client.Connected)
        {
            SetAppTraffic(Array.Empty<Service.AppTraffic>());
            AppTrafficHint.Text = _serviceInstalled
                ? "Verbinde mit dem Hintergrunddienst …"
                : "Dafür braucht der Hub den Hintergrunddienst (Einstellungen › System › Dienst einrichten).";
            return;
        }
        if (_client.NetUnsupported)
        {
            SetAppTraffic(Array.Empty<Service.AppTraffic>());
            AppTrafficHint.Text = "Der Hintergrunddienst ist noch eine ältere Version. Einstellungen › System › „Dienst (neu) einrichten“.";
            return;
        }

        var reply = _client.Net;
        var apps = reply?.Apps ?? Array.Empty<Service.AppTraffic>();
        SetAppTraffic(apps);
        AppTrafficHint.Text = reply?.Error
            ?? (apps.Length == 0
                ? "Gerade lädt kein Programm nennenswert etwas. (Gezählt werden Downloads, Updates, Streams und Browser – nicht der Spiel-Datenverkehr selbst.)"
                : "Gezählt werden Downloads, Updates, Streams und Browser – nicht der Spiel-Datenverkehr selbst.");
    }

    private void SetAppTraffic(IReadOnlyList<Service.AppTraffic> apps)
    {
        double max = apps.Count > 0 ? apps.Max(a => a.DownMbps + a.UpMbps) : 1;
        var items = apps.Select(a => new AppTrafficItem
        {
            Name = a.Name,
            Rate = $"↓ {Fmt(a.DownMbps),7}  ↑ {Fmt(a.UpMbps),7}",
            BarWidth = Math.Max(4, 220 * (a.DownMbps + a.UpMbps) / Math.Max(max, 0.001)),
        }).ToList();

        var sig = string.Join("|", items.Select(i => i.Name + i.Rate));
        if (sig == _appTrafficSignature) return;
        _appTrafficSignature = sig;
        _appTraffic.Clear();
        foreach (var i in items) _appTraffic.Add(i);

        static string Fmt(double mbps) => mbps >= 1 ? $"{mbps:0.0} Mb" : $"{mbps * 1000 / 8:0} kB";
    }

    private static Brush BrushOf(NetLevel l) => l switch
    {
        NetLevel.Good => OkBrush,
        NetLevel.Warn => WarnBrush,
        NetLevel.Bad => AlarmBrush,
        _ => Brushes.Gray,
    };

    private void DashNetVerdict_Click(object sender, System.Windows.Input.MouseButtonEventArgs e) => NavNetwork.IsChecked = true;

    // ===================== Speedtest =====================

    private async void SpeedTest_Click(object sender, RoutedEventArgs e)
    {
        if (_speedCts != null)
        {
            _speedCts.Cancel();
            return;
        }

        _speedCts = new CancellationTokenSource();
        var ct = _speedCts.Token;
        SpeedTestButton.Content = "■  Abbrechen";
        SpeedDown.Text = SpeedUp.Text = "–";
        SpeedPing.Text = "";
        SpeedStatus.Text = "Messe Ping …";
        try
        {
            var result = await Task.Run(() => SpeedTest.RunAsync((phase, mbps) => Dispatcher.BeginInvoke(() =>
            {
                if (ct.IsCancellationRequested) return;
                if (phase == "Download") { SpeedDown.Text = mbps.ToString("0"); SpeedStatus.Text = "Messe Download …"; }
                else if (phase == "Upload") { SpeedUp.Text = mbps.ToString("0"); SpeedStatus.Text = "Messe Upload …"; }
            }), ct), ct);

            SpeedDown.Text = result.DownMbps.ToString("0");
            SpeedUp.Text = result.UpMbps.ToString("0");
            SpeedPing.Text = PingVerdict(result);
            SpeedStatus.Text = $"Fertig um {DateTime.Now:HH:mm} Uhr. " + SpeedVerdict(result);
        }
        catch (OperationCanceledException)
        {
            SpeedStatus.Text = "Abgebrochen.";
        }
        catch (Exception ex)
        {
            SpeedStatus.Text = "Speedtest fehlgeschlagen: " + ex.Message;
        }
        finally
        {
            _speedCts.Dispose();
            _speedCts = null;
            SpeedTestButton.Content = "▶  Speedtest starten";
        }
    }

    private static string PingVerdict(SpeedResult r)
    {
        if (r.IdlePingMs is not double idle) return "Ping: nicht messbar";
        var text = $"Ping: {idle:0} ms";
        if (r.LoadedPingMs is not double loaded) return text;
        double rise = Math.Max(0, loaded - idle);
        string grade = rise switch
        {
            < 30 => "sehr gut – Downloads stören beim Spielen kaum",
            < 80 => "ok – große Downloads machen das Spiel etwas laggy",
            < 200 => "mäßig – während Downloads wird es spürbar laggy",
            _ => "schlecht – Downloads machen Online-Spiele unspielbar. Im Router „QoS“ / „Priorisierung“ einschalten hilft.",
        };
        return $"{text} · unter Last {loaded:0} ms (+{rise:0}) → {grade}";
    }

    private static string SpeedVerdict(SpeedResult r) => r.DownMbps switch
    {
        < 6 => "Langsam: reicht knapp zum Spielen, Downloads dauern ewig.",
        < 25 => "Reicht zum Spielen, große Spiele-Downloads dauern aber.",
        < 100 => "Gut für Spielen, Streamen und Downloads.",
        _ => "Sehr schnell.",
    };

    private DateTime _lastNetErrorLog = DateTime.MinValue;

    /// <summary>Fehler der Netzwerk-Anzeige nur protokollieren (höchstens 1× pro Minute), nie das Programm stören.</summary>
    private void LogNetError(Exception ex, string area = "Netzwerk")
    {
        if ((DateTime.Now - _lastNetErrorLog).TotalMinutes < 1) return;
        _lastNetErrorLog = DateTime.Now;
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GamingHub");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "fehler.log"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {area}: {ex}\n");
        }
        catch { /* egal */ }
    }

    private void DisposeNetwork()
    {
        _speedCts?.Cancel();
        _net.Dispose();
    }
}
