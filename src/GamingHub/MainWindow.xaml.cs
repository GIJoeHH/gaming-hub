using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Media;
using System.Security.Principal;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using GamingHub.Core;
using GamingHub.Services;

namespace GamingHub;

public sealed class KillItem
{
    public string Name { get; init; } = "";
    public string Label { get; init; } = "";
    public bool IsChecked { get; set; }
    public bool IsRunning { get; init; }
    public Visibility RunningVisibility => IsRunning ? Visibility.Visible : Visibility.Collapsed;
}

public sealed class WarningItem
{
    public string Key { get; init; } = "";
    public string Text { get; init; } = "";
    public Brush Background { get; init; } = Brushes.Transparent;
    public Brush Border { get; init; } = Brushes.Transparent;
    public string ActionText { get; init; } = "";
    public Action? Action { get; init; }
    public Visibility ActionVisibility => Action == null ? Visibility.Collapsed : Visibility.Visible;
}

public partial class MainWindow : Window
{
    private readonly Settings _settings = Settings.Load();
    private readonly HardwareService _hw = new();
    private readonly GameDetector _detector = new();
    private readonly FpsService _fps = new();          // eigene Messung, falls der Dienst fehlt
    private readonly ServiceClient _client = new();     // Hintergrunddienst (CPU-Temperatur, FPS ohne Admin)
    private int? _localFpsPid = -1;
    private bool _serviceInstalled = Service.Installer.IsServiceInstalled();
    private Service.ReleaseInfo? _release;
    private string _updateState = "noch nicht geprüft";
    private bool _updating;

    private bool RunningFromInstallDir => string.Equals(
        Path.GetFullPath(AppContext.BaseDirectory).TrimEnd('\\'),
        Path.GetFullPath(Service.ServiceInfo.InstallDir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
    private readonly PingService _ping = new();
    private readonly Optimizer _optimizer = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly ObservableCollection<KillItem> _killItems = new();
    private readonly ObservableCollection<WarningItem> _warnings = new();
    private OverlayWindow? _overlay;
    private List<DisplayInfo> _displays = new();
    private readonly HashSet<string> _dismissed = new();
    private string _warningSignature = "";
    private int _tick;
    private DateTime _lastAlarm = DateTime.MinValue;
    private DateTime _gameSince = DateTime.MinValue;
    private bool _loading = true;
    private IntPtr _hwnd;
    private bool _hotkeyOk = true;
    private LinearGradientBrush? _rgbBrush;
    private readonly bool _isAdmin = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    private static readonly Brush OkBrush = Freeze(Color.FromRgb(0x2B, 0xE0, 0x7A));
    private static readonly Brush WarnBrush = Freeze(Color.FromRgb(0xFF, 0xA5, 0x00));
    private static readonly Brush AlarmBrush = Freeze(Color.FromRgb(0xFF, 0x3B, 0x5C));
    private static readonly Brush MutedBg = Freeze(Color.FromRgb(0x1A, 0x22, 0x36));
    private static Brush Freeze(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    private static readonly string[] Swatches =
    {
        "#1E90FF", "#0047FF", "#00E5FF", "#7B2BFF", "#C800FF", "#FF00AA",
        "#FF0055", "#FF3B00", "#FFB300", "#00FF9C", "#00C853", "#FFFFFF"
    };

    public MainWindow()
    {
        InitializeComponent();

        foreach (var g in new[] { CpuLoadGauge, CpuTempGauge, GpuLoadGauge, GpuTempGauge, RamGauge })
            g.SetResourceReference(Controls.Gauge.ArcBrushProperty, "AccentBrush");
        WarningList.ItemsSource = _warnings;
        KillListControl.ItemsSource = _killItems;

        BuildSwatches();
        LoadSettingsIntoUi();
        ApplyAccent(_settings.AccentHex);
        ApplyRgb(_settings.RgbEffect);
        RefreshKillList();
        _loading = false;

        _hw.Start();
        _client.Start();
        _ping.FallbackHost = _settings.PingFallbackHost;
        _ping.Start();
        InitNetwork();
        InitLibrary();
        InitScreenshots();
        _displays = SafeScanDisplays();
        UpdateSystemInfo();

        _timer.Tick += (_, _) => Tick();
        _timer.Start();

        SourceInitialized += OnSourceInitialized;
        StateChanged += (_, _) =>
        {
            // Bei maximiertem randlosem Fenster ragt der Rand sonst über den Bildschirm
            RgbFrame.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
            MaxButton.Content = WindowState == WindowState.Maximized ? "" : "";
        };
        Closing += OnClosing;
        // Windows fährt herunter / meldet ab: Closing kommt dann nicht – Daten trotzdem sichern
        Application.Current.SessionEnding += (_, _) =>
        {
            try
            {
                if (_optimizer.IsActive) _optimizer.Restore();
                SaveLibrary();
                _settings.Save();
            }
            catch { /* beim Herunterfahren egal */ }
        };

        if (_settings.OverlayEnabled) ShowOverlay(true);
    }

    // ===================== Hauptschleife =====================

    private void Tick()
    {
        _tick++;
        var hw = HardwareService.Merge(_client.Hardware, _hw.Current);

        // --- CPU / GPU / RAM ---
        CpuName.Text = hw.CpuName;
        SetGauge(CpuLoadGauge, hw.CpuLoad, "0");
        SetGauge(CpuTempGauge, hw.CpuTemp, "0");
        CpuDetail.Text = hw.CpuClockMhz is double mhz ? $"Takt Ø {mhz / 1000:0.00} GHz" : " ";

        GpuName.Text = hw.GpuName;
        SetGauge(GpuLoadGauge, hw.GpuLoad, "0");
        SetGauge(GpuTempGauge, hw.GpuTemp, "0");
        var gpuParts = new List<string>();
        if (hw.VramUsedMb is double vu)
            gpuParts.Add(hw.VramTotalMb is double vt ? $"VRAM {vu / 1024:0.0}/{vt / 1024:0} GB" : $"VRAM {vu / 1024:0.0} GB");
        if (hw.GpuPowerW is double pw) gpuParts.Add($"{pw:0} W");
        if (hw.GpuHotspot is double hs) gpuParts.Add($"Hotspot {hs:0} °C");
        if (hw.GpuFanRpm is double fan) gpuParts.Add($"Lüfter {fan:0} U/min");
        GpuDetail.Text = gpuParts.Count > 0 ? string.Join("  ·  ", gpuParts) : " ";

        RamGauge.Value = hw.RamLoad;
        RamGauge.Text = hw.RamTotalGb > 0 ? hw.RamLoad.ToString("0") : "–";
        RamDetail.Text = hw.RamTotalGb > 0 ? $"{hw.RamUsedGb:0.0} von {hw.RamTotalGb:0} GB" : " ";

        CpuTempGauge.AlarmAt = _settings.CpuTempLimit;
        CpuTempGauge.WarnAt = _settings.CpuTempLimit - 10;
        GpuTempGauge.AlarmAt = _settings.GpuTempLimit;
        GpuTempGauge.WarnAt = _settings.GpuTempLimit - 8;

        // --- Spiel erkennen (alle 2 s) ---
        if (_tick % 2 == 1 && _detector.Poll()) OnGameChanged();

        // --- FPS ---
        var game = _detector.Current;
        // Eigene PresentMon-Messung nur, wenn der Dienst nicht verbunden ist (sonst doppelt)
        int? wantLocal = _client.Connected ? null : game?.Pid;
        if (wantLocal != _localFpsPid)
        {
            _localFpsPid = wantLocal;
            Task.Run(() => _fps.Track(wantLocal));
        }
        var svcFrames = _client.Frames;
        var f = svcFrames != null ? ServiceClient.ToSnapshot(svcFrames) : _fps.Snapshot();
        var fpsError = svcFrames != null ? svcFrames.Error : _fps.Error;
        if (fpsError != null && !_client.Connected && !_isAdmin)
            fpsError = "FPS-Messung braucht den Hintergrunddienst – siehe Hinweis oben.";
        if (f.HasData)
        {
            FpsText.Text = f.Fps.ToString("0");
            FpsText.Foreground = f.Fps < 30 ? AlarmBrush : f.Fps < 50 ? WarnBrush : Brushes.White;
            LowText.Text = f.OnePercentLow.ToString("0");
            FrameTimeText.Text = f.AvgFrameMs.ToString("0.0", CultureInfo.CurrentCulture) + " ms";
            FpsHint.Text = "";
        }
        else
        {
            FpsText.Text = "–";
            FpsText.Foreground = Brushes.White;
            LowText.Text = "–";
            FrameTimeText.Text = "–";
            FpsHint.Text = game == null
                ? "Starte ein Spiel – es wird automatisch erkannt. Oder oben „Spiel wählen“."
                : fpsError ?? ((DateTime.Now - _gameSince).TotalSeconds > 6
                    ? "Noch keine Bilder gemessen. Ist das Spiel im Vordergrund und nicht minimiert?"
                    : "Messung startet …");
        }
        FrameGraph.SetValues(f.History);

        // --- Netzwerk ---
        var p = _ping.Snapshot();
        PingText.Text = p.AvgMs is double avg ? avg.ToString("0") : "–";
        JitterText.Text = p.AvgMs.HasValue ? $"{p.JitterMs:0} ms" : "–";
        LossText.Text = p.AvgMs.HasValue || p.LossPercent > 0 ? $"{p.LossPercent:0} %" : "–";
        LossText.Foreground = p.LossPercent >= 2 ? AlarmBrush : Brushes.White;
        JitterText.Foreground = p.JitterMs >= 15 ? WarnBrush : Brushes.White;
        var (qText, qBrush) = PingQualityOf(p);
        PingQuality.Text = qText;
        PingQuality.Foreground = qBrush;
        PingText.Foreground = p.AvgMs is double a2 && a2 >= 100 ? qBrush : Brushes.White;
        PingTarget.Text = "Gemessen: " + _ping.TargetText +
                          (_ping.UsingGameServer ? "" : game != null ? "\nDer Spielserver antwortet nicht auf Ping – das ist bei vielen Spielen normal." : "");
        try { UpdateNetwork(p); }
        catch (Exception ex) { LogNetError(ex); }
        try { UpdateLibrary(game, f, hw, p); }
        catch (Exception ex) { LogNetError(ex, "Spiele"); }

        // --- Alarm, Hinweise, Overlay ---
        if (_tick % 30 == 0) _displays = SafeScanDisplays();
        if (_tick == 8 || _tick % 21600 == 0) CheckForUpdate(); // kurz nach dem Start, dann alle 6 Stunden
        if (_tick == 12 || _tick % 21600 == 0) CheckDriverAsync();
        if (_tick == 15) CheckTournamentAsync();
        if (_tick == 15 || _tick % 300 == 0) RefreshDrivesAsync();
        if (_tick % 3 == 0 && SettingsPage.Visibility == Visibility.Visible) UpdateSystemInfo();
        CheckAlarm(hw);
        UpdateWarnings(hw);
        UpdateOverlay(f, p, hw);
    }

    private static void SetGauge(Controls.Gauge g, double? value, string format)
    {
        g.Value = value ?? 0;
        g.Text = value is double v ? v.ToString(format) : "–";
    }

    private static (string, Brush) PingQualityOf(PingSnapshot p)
    {
        if (p.LossPercent >= 5) return ("Paketverlust!", AlarmBrush);
        if (p.AvgMs is not double ms) return ("–", Brushes.Gray);
        return ms switch
        {
            < 40 => ("Super", OkBrush),
            < 80 => ("Gut", OkBrush),
            < 130 => ("Geht so", WarnBrush),
            _ => ("Schlecht", AlarmBrush)
        };
    }

    private void OnGameChanged()
    {
        var game = _detector.Current;
        _gameSince = DateTime.Now;
        GameName.Text = game == null
            ? "Kein Spiel erkannt"
            : game.Name + (string.IsNullOrWhiteSpace(game.Title) || game.Title == game.Name ? "" : $"  ·  {game.Title}") +
              (_detector.IsManual ? "  (manuell)" : "");
        var pid = game?.Pid;
        _client.Track(pid); // Dienst misst; eigene Messung regelt Tick()
        _ping.SetGame(pid);
    }

    private void CheckAlarm(HardwareSnapshot hw)
    {
        bool hot = hw.CpuTemp >= _settings.CpuTempLimit || hw.GpuTemp >= _settings.GpuTempLimit;
        if (hot && (DateTime.Now - _lastAlarm).TotalSeconds > 60)
        {
            _lastAlarm = DateTime.Now;
            SystemSounds.Exclamation.Play();
        }
    }

    // ===================== Hinweise =====================

    private void UpdateWarnings(HardwareSnapshot hw)
    {
        var list = new List<WarningItem>();
        Brush alarmBg = Freeze(Color.FromArgb(0x30, 0xFF, 0x3B, 0x5C));
        Brush warnBg = Freeze(Color.FromArgb(0x26, 0xFF, 0xA5, 0x00));
        Brush infoBg = Freeze(Color.FromArgb(0x22, 0x1E, 0x90, 0xFF));

        if (hw.CpuTemp >= _settings.CpuTempLimit)
            list.Add(new WarningItem { Key = "cpuhot", Text = $"🔥 CPU ist {hw.CpuTemp:0} °C heiß! Lüfter und Staub prüfen, Spiel-Grafik etwas runterdrehen.", Background = alarmBg, Border = AlarmBrush });
        if (hw.GpuTemp >= _settings.GpuTempLimit)
            list.Add(new WarningItem { Key = "gpuhot", Text = $"🔥 Grafikkarte ist {hw.GpuTemp:0} °C heiß! FPS begrenzen (z. B. auf die Hz des Monitors) senkt die Temperatur.", Background = alarmBg, Border = AlarmBrush });

        foreach (var d in _displays.Where(d => d.BelowMax))
        {
            var disp = d;
            list.Add(new WarningItem
            {
                Key = "hz" + d.Device,
                Text = $"🖥 {d.Name} läuft mit {d.CurrentHz} Hz – möglich sind {d.MaxHz} Hz. Mehr Hz = flüssigeres Bild.",
                Background = warnBg, Border = WarnBrush,
                ActionText = $"Auf {d.MaxHz} Hz stellen",
                Action = () =>
                {
                    bool ok = DisplayService.SetMaxRefresh(disp);
                    _displays = SafeScanDisplays();
                    if (!ok) MessageBox.Show(this, "Windows hat die Änderung abgelehnt. Stell es unter Einstellungen › Anzeige › Erweiterte Anzeige ein.", "Gaming Hub");
                    UpdateSystemInfo();
                }
            });
        }

        if (hw.CpuTemp == null && _hw.Current.CpuLoad != null && !HardwareService.IsPawnIoInstalled())
            list.Add(new WarningItem
            {
                Key = "pawnio",
                Text = "ℹ Für die CPU-Temperatur braucht Windows den kostenlosen Treiber „PawnIO“. Einmal installieren, dann Gaming Hub neu starten.",
                Background = infoBg, Border = (Brush)FindResource("AccentBrush"),
                ActionText = "PawnIO-Seite öffnen",
                Action = () => OpenUrl("https://pawnio.eu/")
            });

        if (hw.CpuTemp == null && _client.Connected && HardwareService.IsPawnIoInstalled() && _tick > 90)
            list.Add(new WarningItem
            {
                Key = "cputemp",
                Text = "ℹ CPU-Temperatur kommt noch nicht an, obwohl PawnIO installiert ist. Meist hilft ein Neustart des PCs (dann lädt Windows den Treiber). Details: Einstellungen › System.",
                Background = infoBg, Border = (Brush)FindResource("AccentBrush"),
                ActionText = "OK", Action = () => _dismissed.Add("cputemp")
            });

        if (!_client.Connected && !_isAdmin && _tick > 4)
            list.Add(new WarningItem
            {
                Key = "service",
                Text = _serviceInstalled
                    ? "⚠ Der Hintergrunddienst ist eingerichtet, antwortet aber nicht. „Neu einrichten“ hilft meist (einmal Eltern-Passwort)."
                    : "ℹ Für CPU-Temperatur und FPS braucht der Hub einmalig seinen Hintergrunddienst. Danach nie wieder Passwort nötig.",
                Background = warnBg, Border = WarnBrush,
                ActionText = _serviceInstalled ? "Neu einrichten" : "Einrichten (Eltern)",
                Action = InstallService
            });

        if (_release != null && Service.Updater.IsNewer(_release) && !_updating)
        {
            bool canInstall = RunningFromInstallDir && _serviceInstalled;
            list.Add(new WarningItem
            {
                Key = "update" + _release.Tag,
                Text = $"⬆ Neue Version {_release.Version} ist da (installiert: {Service.Updater.CurrentVersion})." +
                       (canInstall ? " Einmal Eltern-Passwort, dann startet der Hub neu." : " Herunterladen, entpacken und „Dienst (neu) einrichten“."),
                Background = infoBg, Border = OkBrush,
                ActionText = canInstall ? "Update installieren" : "Herunterladen",
                Action = canInstall ? InstallUpdate : () => OpenUrl(Service.Updater.LatestDownloadUrl)
            });
        }

        if (FortniteNeedsSetup)
            list.Add(new WarningItem { Key = "fortnite-tour", Text = "🏆 Für Fortnite-Turniere fehlt noch etwas im BIOS (TPM 2.0 / Secure Boot). Der Hub zeigt, was zu tun ist.",
                Background = infoBg, Border = WarnBrush, ActionText = "Ansehen",
                Action = () => { _dismissed.Add("fortnite-tour"); NavSettings.IsChecked = true; } });

        if (WeeklyReviewPending())
            list.Add(new WarningItem { Key = "weekly" + WeeklyReview.LastWeekStart(DateTime.Now).ToString("yyyyMMdd"),
                Text = "📅 Dein Wochenrückblick ist da: Spielzeit, FPS und Highlights der letzten Woche.", Background = infoBg,
                Border = (Brush)FindResource("AccentBrush"), ActionText = "Ansehen",
                Action = () => ShowWeekly(WeeklyReview.LastWeekStart(DateTime.Now)) });

        if (_driver is { IsOld: true } drv && _library.Data.DriverHintDismissed != drv.Version)
            list.Add(new WarningItem { Key = "driver" + drv.Version,
                Text = $"🖥 Der Grafiktreiber ist {drv.AgeDays / 30} Monate alt ({drv.Version}). Neue Treiber bringen oft mehr FPS und beheben Abstürze.",
                Background = infoBg, Border = WarnBrush, ActionText = drv.Vendor + "-Seite öffnen",
                Action = () => { OpenUrl(drv.DownloadUrl); _library.Data.DriverHintDismissed = drv.Version; _library.Save(); _warningSignature = ""; } });

        foreach (var d in _drives.Where(d => d.IsLow))
            list.Add(new WarningItem { Key = "disk" + d.Name,
                Text = $"💾 Laufwerk {d.Name} ist fast voll (nur noch {StorageCheck.Format(d.FreeBytes)} frei). Spiele brauchen Platz für Updates.",
                Background = warnBg, Border = WarnBrush, ActionText = "Was belegt Platz?",
                Action = () => { _dismissed.Add("disk" + d.Name); NavGames.IsChecked = true; ShowStorage_Click(this, new RoutedEventArgs()); } });

        if (!_shotKeyOk)
            list.Add(new WarningItem { Key = "shotkey" + _settings.ScreenshotKey, Text = "📸 " + ShotKeyProblem, Background = infoBg, Border = WarnBrush,
                ActionText = "Einstellungen", Action = () => NavSettings.IsChecked = true });

        if (!_hotkeyOk)
            list.Add(new WarningItem { Key = "hotkey", Text = "ℹ Strg + Umschalt + O ist schon von einem anderen Programm belegt – Overlay dann über den Button schalten.", Background = infoBg, Border = (Brush)FindResource("AccentBrush"), ActionText = "OK", Action = () => _dismissed.Add("hotkey") });

        if (_hw.Error != null)
            list.Add(new WarningItem { Key = "hwerr", Text = "⚠ Sensoren: " + _hw.Error, Background = warnBg, Border = WarnBrush });

        list.RemoveAll(w => _dismissed.Contains(w.Key));
        var sig = string.Join("|", list.Select(w => w.Key));
        if (sig == _warningSignature)
        {
            // Gleiche Hinweise: nur geänderte Texte tauschen (z. B. Temperatur), Buttons bleiben stehen
            for (int i = 0; i < list.Count; i++)
                if (_warnings[i].Text != list[i].Text) _warnings[i] = list[i];
            return;
        }
        _warningSignature = sig;
        _warnings.Clear();
        foreach (var w in list) _warnings.Add(w);
    }

    private void WarningAction_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is WarningItem w) w.Action?.Invoke();
    }

    private List<DisplayInfo> SafeScanDisplays()
    {
        try { return DisplayService.Scan(); }
        catch { return new List<DisplayInfo>(); }
    }

    private void UpdateSystemInfo()
    {
        var lines = new List<string>
        {
            $"Hintergrunddienst: {(_client.Connected ? "läuft ✔" : _serviceInstalled ? $"eingerichtet, antwortet nicht ✖ ({_client.LastError ?? "?"})" : "nicht eingerichtet")}",
            $"Programmordner: {AppContext.BaseDirectory.TrimEnd('\\')}",
            $"Updates: {_updateState}",
            $"CPU-Sensoren{(_client.Connected ? " (Dienst)" : "")}: {(_client.Hardware?.CpuDiag ?? _hw.Current.CpuDiag ?? "–")}",
            $"PawnIO-Treiber (CPU-Temperatur): {(HardwareService.IsPawnIoInstalled() ? "installiert ✔" : "fehlt")}",
            $"FPS-Messung (PresentMon): {(FpsService.ToolAvailable ? "bereit ✔" : "fehlt ✖")}",
            _driver == null ? "Grafiktreiber: –"
                : $"Grafiktreiber: {_driver.Name} {_driver.Version}" + (_driver.Date is DateTime dd ? $" vom {dd:dd.MM.yyyy}" + (_driver.IsOld ? " (veraltet)" : " ✔") : ""),
        };
        foreach (var d in _displays)
            lines.Add($"{d.Name}: {d.Width}×{d.Height} @ {d.CurrentHz} Hz" + (d.BelowMax ? $" (möglich: {d.MaxHz} Hz)" : " ✔"));
        lines.Add($"Gaming Hub {typeof(MainWindow).Assembly.GetName().Version?.ToString(3)}");
        SystemInfo.Text = string.Join("\n", lines);
    }

    // ===================== Hintergrunddienst =====================

    private async void InstallService()
    {
        var exe = Environment.ProcessPath;
        if (exe == null) return;
        var answer = MessageBox.Show(this,
            "Jetzt wird der Gaming Hub einmalig eingerichtet:\n\n" +
            "• Programm nach „C:\\Programme\\GamingHub“ kopieren\n" +
            "• Hintergrunddienst „Gaming Hub Sensoren“ starten (liefert CPU-Temperatur und FPS)\n" +
            "• Verknüpfung „Gaming Hub“ auf dem Desktop\n\n" +
            "Windows fragt dafür einmal nach dem Eltern-Passwort. Danach startet der Hub ohne Passwort.\n\nWeiter?",
            "Gaming Hub einrichten", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;

        int code = await RunElevated(exe, "--install");
        _serviceInstalled = Service.Installer.IsServiceInstalled();
        if (code != 0) return; // abgebrochen oder Fehler (Installer hat schon gemeldet)

        bool runningFromInstallDir = string.Equals(
            Path.GetFullPath(AppContext.BaseDirectory).TrimEnd('\\'),
            Path.GetFullPath(Service.ServiceInfo.InstallDir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        if (runningFromInstallDir)
        {
            MessageBox.Show(this, "Fertig! Der Hintergrunddienst läuft.", "Gaming Hub");
            return;
        }
        MessageBox.Show(this, "Fertig! Starte den Gaming Hub ab jetzt über die Verknüpfung „Gaming Hub“ auf dem Desktop.\n" +
                              "Der entpackte Ordner von vorher kann gelöscht werden.\n\nDer Hub startet jetzt neu.", "Gaming Hub");
        try { Process.Start(new ProcessStartInfo(Service.ServiceInfo.InstalledExe) { UseShellExecute = true }); }
        catch { /* Verknüpfung nutzen */ }
        Close();
    }

    private async void UninstallService_Click(object sender, RoutedEventArgs e)
    {
        var exe = Environment.ProcessPath;
        if (exe == null) return;
        if (MessageBox.Show(this, "Hintergrunddienst und Programmordner entfernen? Danach braucht der Hub für CPU-Temperatur und FPS wieder Admin-Rechte.",
                "Dienst entfernen", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        int code = await RunElevated(exe, "--uninstall");
        _serviceInstalled = Service.Installer.IsServiceInstalled();
        if (code == 0)
        {
            MessageBox.Show(this, "Entfernt. Der Hub wird jetzt geschlossen.", "Gaming Hub");
            Close();
        }
    }

    private void InstallService_Click(object sender, RoutedEventArgs e) => InstallService();

    // ===================== Updates =====================

    private async void CheckForUpdate() => await CheckForUpdateAsync();

    private async Task CheckForUpdateAsync()
    {
        try
        {
            _release = await Service.Updater.CheckAsync();
            _updateState = _release == null ? "keine Version gefunden"
                : Service.Updater.IsNewer(_release) ? $"Version {_release.Version} verfügbar"
                : $"aktuell ✔ ({Service.Updater.CurrentVersion})";
        }
        catch (Exception ex)
        {
            _updateState = "Prüfung fehlgeschlagen (" + ex.GetType().Name + ")";
        }
        _warningSignature = ""; // Hinweise neu aufbauen
        InstallUpdateButton.Visibility = _release != null && Service.Updater.IsNewer(_release) ? Visibility.Visible : Visibility.Collapsed;
        UpdateSystemInfo();
    }

    private GpuDriver? _driver;
    private List<DriveStatus> _drives = new();

    private async void RefreshDrivesAsync()
    {
        try
        {
            _drives = await Task.Run(StorageCheck.Drives);
            _warningSignature = "";
        }
        catch (Exception ex) { LogNetError(ex, "Laufwerke"); }
    }

    private async void CheckDriverAsync()
    {
        try
        {
            _driver = await Task.Run(DriverCheck.Read);
            _warningSignature = "";
        }
        catch (Exception ex) { LogNetError(ex, "Treiber"); }
    }

    private async void CheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        _updateState = "wird geprüft …";
        UpdateSystemInfo();
        await CheckForUpdateAsync();
        // Gefunden? Dann gleich hier anbieten statt nur auf dem Dashboard
        if (_release != null && Service.Updater.IsNewer(_release)) StartUpdate();
    }

    private void InstallUpdate_Click(object sender, RoutedEventArgs e) => StartUpdate();

    private void StartUpdate()
    {
        if (RunningFromInstallDir && _serviceInstalled) InstallUpdate();
        else OpenUrl(Service.Updater.LatestDownloadUrl);
    }

    private async void InstallUpdate()
    {
        if (_release == null || _updating) return;
        if (MessageBox.Show(this,
                $"Gaming Hub {_release.Version} jetzt installieren?\n\nWindows fragt nach dem Eltern-Passwort. " +
                "Der Download (ca. 60 MB) dauert je nach Internet bis zu einer Minute. Danach startet der Hub neu.",
                "Update", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

        _updating = true;
        _warningSignature = "";
        OptimizeLog.Text = "⬇ Update wird geladen und installiert … bitte warten.";
        // Immer die installierte (nur von Admins änderbare) .exe mit Admin-Rechten starten – nie eine Kopie aus Temp
        int code = await RunElevated(Service.ServiceInfo.InstalledExe, "--update");
        _updating = false;
        if (code != 0)
        {
            OptimizeLog.Text = code == -1 ? "Update abgebrochen." : "Update fehlgeschlagen – Details in C:\\Programme\\GamingHub\\dienst.log";
            return;
        }
        try { Process.Start(new ProcessStartInfo(Service.ServiceInfo.InstalledExe) { UseShellExecute = true }); }
        catch { /* Verknüpfung nutzen */ }
        Close();
    }

    /// <summary>Startet diese .exe mit Admin-Abfrage. -1 = abgebrochen.</summary>
    private static async Task<int> RunElevated(string exe, string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = true, Verb = "runas" });
            if (p == null) return -1;
            await p.WaitForExitAsync();
            return p.ExitCode;
        }
        catch (System.ComponentModel.Win32Exception) { return -1; } // Admin-Abfrage abgebrochen
    }

    // ===================== Overlay =====================

    private void UpdateOverlay(FrameSnapshot f, PingSnapshot p, HardwareSnapshot hw)
    {
        if (_overlay == null) return;
        _overlay.Update(
            f.HasData ? f.Fps.ToString("0") : "–",
            f.HasData ? f.OnePercentLow.ToString("0") : "–",
            p.AvgMs is double ms ? $"{ms:0} ms" : "–",
            hw.CpuTemp is double ct ? $"{ct:0}°" : hw.CpuLoad is double cl ? $"{cl:0}%" : "–",
            hw.GpuTemp is double gt ? $"{gt:0}°" : hw.GpuLoad is double gl ? $"{gl:0}%" : "–",
            f.HasData && f.Fps < 30 ? AlarmBrush : null,
            p.AvgMs >= 100 || p.LossPercent >= 5 ? AlarmBrush : null,
            hw.CpuTemp >= _settings.CpuTempLimit ? AlarmBrush : null,
            hw.GpuTemp >= _settings.GpuTempLimit ? AlarmBrush : null);
    }

    /// <param name="persist">false = nur vorübergehend (Spielprofil), Einstellung bleibt wie sie ist.</param>
    private void ShowOverlay(bool show, bool persist = true)
    {
        if (show && _overlay == null)
        {
            _overlay = new OverlayWindow();
            _overlay.Show();
            _overlay.SetCorner(_settings.OverlayCorner);
        }
        else if (!show && _overlay != null)
        {
            _overlay.Close();
            _overlay = null;
        }
        _loading = true;
        OverlayCheck.IsChecked = show;
        _loading = false;
        OverlayButton.Content = show ? "Overlay: an" : "Overlay: aus";
        if (!persist) return;
        _profileOverlay = false; // von Hand geschaltet -> Profil fasst es nicht mehr an
        _settings.OverlayEnabled = show;
        _settings.Save();
    }

    private void OverlayToggle_Click(object sender, RoutedEventArgs e) => ShowOverlay(_overlay == null);

    private void OverlayCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (!_loading) ShowOverlay(OverlayCheck.IsChecked == true);
    }

    private void Corner_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading || sender is not RadioButton rb) return;
        _settings.OverlayCorner = int.Parse((string)rb.Tag);
        _overlay?.SetCorner(_settings.OverlayCorner);
        _settings.Save();
    }

    // Globales Tastenkürzel Strg + Umschalt + O
    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
        _hotkeyOk = Native.RegisterHotKey(_hwnd, 1, Native.MOD_CONTROL | Native.MOD_SHIFT | Native.MOD_NOREPEAT, 0x4F);
        RegisterShotKey();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Native.WM_HOTKEY && wParam.ToInt32() == 1)
        {
            ShowOverlay(_overlay == null);
            handled = true;
        }
        else if (msg == Native.WM_HOTKEY && wParam.ToInt32() == ShotHotkeyId)
        {
            TakeScreenshot();
            handled = true;
        }
        return IntPtr.Zero;
    }

    // ===================== Optimize =====================

    private void Optimize_Click(object sender, RoutedEventArgs e)
    {
        _profileOptimized = false; // von Hand -> beim Spielende nicht automatisch zurücksetzen
        var game = _detector.Current;
        var running = ConfirmOptimize(game);
        if (running == null) return;
        RunOptimize(game, running);
    }

    /// <summary>Welche Programme Optimize schließen würde – mit Rückfrage. null = abgebrochen.</summary>
    private List<string>? ConfirmOptimize(GameInfo? game, IReadOnlyCollection<string>? keep = null)
    {
        var wanted = _killItems.Where(k => k.IsChecked).Select(k => k.Name)
            .Where(n => keep == null || !keep.Contains(n, StringComparer.OrdinalIgnoreCase));
        var running = Optimizer.RunningFromList(wanted, game);

        if (running.Count > 0)
        {
            var labels = running.Select(n => _killItems.FirstOrDefault(k => k.Name.Equals(n, StringComparison.OrdinalIgnoreCase))?.Label ?? n);
            var answer = MessageBox.Show(this,
                "Diese Programme werden geschlossen:\n\n• " + string.Join("\n• ", labels) +
                "\n\nNicht gespeicherte Sachen darin gehen verloren. Weiter?",
                "Optimize", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes) return null;
        }
        return running.ToList();
    }

    private void RunOptimize(GameInfo? game, List<string> running)
    {
        OptimizeButton.IsEnabled = false;
        try
        {
            var log = _optimizer.Optimize(game, running);
            OptimizeLog.Text = string.Join("   ", log);
            RestoreButton.IsEnabled = true;
        }
        finally { OptimizeButton.IsEnabled = true; }
        RefreshKillList();
    }

    private void Restore_Click(object sender, RoutedEventArgs e)
    {
        _profileOptimized = false;
        OptimizeLog.Text = string.Join("   ", _optimizer.Restore());
        RestoreButton.IsEnabled = false;
    }

    private void RefreshKillList()
    {
        var running = new HashSet<string>(Optimizer.RunningProcessNames(), StringComparer.OrdinalIgnoreCase);
        var chosen = _settings.KillList ?? Optimizer.Candidates.Where(c => c.DefaultOn).Select(c => c.ProcessName).ToList();
        _settings.KillList ??= chosen;
        var chosenSet = new HashSet<string>(chosen, StringComparer.OrdinalIgnoreCase);

        var items = Optimizer.Candidates.Select(c => (c.ProcessName, c.Label))
            .Concat(_settings.CustomKillCandidates.Select(n => (n, n)))
            .GroupBy(x => x.Item1, StringComparer.OrdinalIgnoreCase).Select(g => g.First());

        _killItems.Clear();
        foreach (var (name, label) in items)
            _killItems.Add(new KillItem { Name = name, Label = label, IsChecked = chosenSet.Contains(name), IsRunning = running.Contains(name) });
    }

    private void KillItem_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        // Bindung hat IsChecked schon gesetzt – Liste speichern
        Dispatcher.BeginInvoke(() =>
        {
            _settings.KillList = _killItems.Where(k => k.IsChecked).Select(k => k.Name).ToList();
            _settings.Save();
        });
    }

    private void RefreshKillList_Click(object sender, RoutedEventArgs e) => RefreshKillList();

    private void AddProcess_Click(object sender, RoutedEventArgs e)
    {
        var existing = new HashSet<string>(_killItems.Select(k => k.Name), StringComparer.OrdinalIgnoreCase);
        var menu = new ContextMenu();
        foreach (var name in Optimizer.ClosableProcessNames().Where(n => !existing.Contains(n)))
        {
            var item = new MenuItem { Header = name };
            item.Click += (_, _) =>
            {
                _settings.CustomKillCandidates.Add(name);
                _settings.KillList ??= new List<string>();
                _settings.KillList.Add(name);
                _settings.Save();
                RefreshKillList();
            };
            menu.Items.Add(item);
        }
        if (menu.Items.Count == 0) menu.Items.Add(new MenuItem { Header = "Keine weiteren Programme", IsEnabled = false });
        menu.PlacementTarget = AddProcessButton;
        menu.IsOpen = true;
    }

    // ===================== Spiel manuell wählen =====================

    private void PickGame_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        var auto = new MenuItem { Header = "🔍 Automatisch erkennen", FontWeight = FontWeights.SemiBold };
        auto.Click += (_, _) => { _detector.SetManual(null); _detector.Poll(); OnGameChanged(); };
        menu.Items.Add(auto);
        menu.Items.Add(new Separator());
        foreach (var p in GameDetector.WindowedProcesses())
        {
            var choice = p;
            var item = new MenuItem { Header = choice.Display };
            item.Click += (_, _) => { _detector.SetManual(choice.Pid); _detector.Poll(); OnGameChanged(); };
            menu.Items.Add(item);
        }
        menu.PlacementTarget = PickGameButton;
        menu.IsOpen = true;
    }

    // ===================== Farbe & RGB =====================

    private void BuildSwatches()
    {
        foreach (var hex in Swatches)
        {
            var color = (Color)ColorConverter.ConvertFromString(hex);
            var b = new Button
            {
                Width = 34, Height = 34, Margin = new Thickness(0, 0, 8, 8), Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = hex, Tag = hex,
                Template = SwatchTemplate(),
                Background = new SolidColorBrush(color)
            };
            b.Click += (_, _) => SetAccentFromUser((string)b.Tag);
            SwatchPanel.Children.Add(b);
        }
    }

    private static ControlTemplate SwatchTemplate()
    {
        var t = new ControlTemplate(typeof(Button));
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(17));
        border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        border.SetValue(Border.BorderBrushProperty, new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF)));
        border.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        t.VisualTree = border;
        return t;
    }

    private void SetAccentFromUser(string hex)
    {
        _settings.AccentHex = hex;
        _settings.Save();
        ApplyAccent(hex);
        _loading = true;
        var (r, g, b) = AccentMath.ParseHex(hex);
        HueSlider.Value = AccentMath.Hue(r, g, b);
        _loading = false;
    }

    private void HueSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading) return;
        var (r, g, b) = AccentMath.FromHsv(e.NewValue, 0.88, 1.0);
        var hex = AccentMath.ToHex(r, g, b);
        _settings.AccentHex = hex;
        ApplyAccent(hex);
        _settings.Save();
    }

    private void ApplyAccent(string hex)
    {
        Color c;
        try
        {
            var (r, g, b) = AccentMath.ParseHex(hex);
            c = Color.FromRgb(r, g, b);
        }
        catch { c = Color.FromRgb(0x1E, 0x90, 0xFF); hex = "#1E90FF"; }

        var res = Application.Current.Resources;
        res["AccentColor"] = c;
        res["AccentBrush"] = new SolidColorBrush(c);
        res["AccentSoftBrush"] = new SolidColorBrush(Color.FromArgb(0x33, c.R, c.G, c.B));

        FrameGraph.LineBrush = new SolidColorBrush(c);
        FrameGraph.InvalidateVisual();
        ColorPreview.Background = new SolidColorBrush(c);
        ColorHex.Text = hex.ToUpperInvariant();
        if (_rgbBrush == null)
        {
            RgbFrame.BorderBrush = new SolidColorBrush(c);
            LogoText.Foreground = new LinearGradientBrush(Colors.White, c, 0);
        }
    }

    private void ApplyRgb(bool on)
    {
        if (on)
        {
            var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
            string[] rainbow = { "#FF0055", "#C800FF", "#1E90FF", "#00E5FF", "#00FF9C", "#FFE600", "#FF0055" };
            for (int i = 0; i < rainbow.Length; i++)
                brush.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(rainbow[i]), i / (double)(rainbow.Length - 1)));
            var rotate = new RotateTransform(0, 0.5, 0.5);
            brush.RelativeTransform = rotate;
            rotate.BeginAnimation(RotateTransform.AngleProperty,
                new DoubleAnimation(0, 360, TimeSpan.FromSeconds(6)) { RepeatBehavior = RepeatBehavior.Forever });
            _rgbBrush = brush;
            RgbFrame.BorderBrush = brush;
            LogoText.Foreground = brush;
        }
        else
        {
            _rgbBrush = null;
            ApplyAccent(_settings.AccentHex);
        }
    }

    private void RgbCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.RgbEffect = RgbCheck.IsChecked == true;
        _settings.Save();
        ApplyRgb(_settings.RgbEffect);
    }

    private void ApplyTaskbar_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var result = TaskbarColor.Apply(_settings.AccentHex);
            TaskbarResult.Foreground = OkBrush;
            TaskbarResult.Text = "✔ " + result.Message;
            CheckActivationAsync();
        }
        catch (Exception ex)
        {
            TaskbarResult.Foreground = AlarmBrush;
            TaskbarResult.Text = "✖ Ging nicht: " + ex.Message;
        }
    }

    private async void RestartTaskbar_Click(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(this, "Die Taskleiste wird kurz neu gestartet (2–3 Sekunden). Offene Explorer-Ordner gehen dabei zu. Weiter?",
            "Taskleiste neu laden", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;
        RestartTaskbarButton.IsEnabled = false;
        bool back = await TaskbarColor.RestartTaskbarAsync();
        RestartTaskbarButton.IsEnabled = true;
        TaskbarResult.Foreground = back ? OkBrush : AlarmBrush;
        TaskbarResult.Text = back
            ? "✔ Taskleiste neu geladen."
            : "✖ Taskleiste kam nicht von selbst zurück: Strg + Umschalt + Esc › „Neuen Task ausführen“ › explorer eingeben › OK.";
    }

    private void OpenColorSettings_Click(object sender, RoutedEventArgs e) => OpenUrl("ms-settings:colors");

    private async void CheckActivationAsync()
    {
        var activated = await Task.Run(TaskbarColor.IsWindowsActivated);
        if (activated == false)
        {
            ActivationHint.Text = "⚠ Windows ist auf diesem PC nicht aktiviert. Dann sperrt Windows die Farb-Einstellungen – " +
                                  "die Taskleiste bleibt grau, egal was der Hub einstellt. Lösung: Windows aktivieren (Einstellungen › System › Aktivierung).";
            ActivationHint.Visibility = Visibility.Visible;
        }
        else ActivationHint.Visibility = Visibility.Collapsed;
    }

    // ===================== Einstellungen =====================

    private void LoadSettingsIntoUi()
    {
        RgbCheck.IsChecked = _settings.RgbEffect;
        OverlayCheck.IsChecked = _settings.OverlayEnabled;
        new[] { Corner0, Corner1, Corner2, Corner3 }[Math.Clamp(_settings.OverlayCorner, 0, 3)].IsChecked = true;
        CpuLimitSlider.Value = _settings.CpuTempLimit;
        GpuLimitSlider.Value = _settings.GpuTempLimit;
        CpuLimitText.Text = $"{_settings.CpuTempLimit:0} °C";
        GpuLimitText.Text = $"{_settings.GpuTempLimit:0} °C";
        PingHostBox.Text = _settings.PingFallbackHost;
        LoadShotSettingsIntoUi();
        try
        {
            var (r, g, b) = AccentMath.ParseHex(_settings.AccentHex);
            HueSlider.Value = AccentMath.Hue(r, g, b);
        }
        catch { /* Standardfarbe */ }
    }

    private void Limit_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading) return;
        _settings.CpuTempLimit = CpuLimitSlider.Value;
        _settings.GpuTempLimit = GpuLimitSlider.Value;
        CpuLimitText.Text = $"{_settings.CpuTempLimit:0} °C";
        GpuLimitText.Text = $"{_settings.GpuTempLimit:0} °C";
        _settings.Save();
    }

    private void PingHost_Click(object sender, RoutedEventArgs e)
    {
        var host = PingHostBox.Text.Trim();
        if (host.Length == 0) return;
        _settings.PingFallbackHost = host;
        _ping.FallbackHost = host;
        _ping.SetGame(_detector.Current?.Pid);
        _settings.Save();
    }

    private void OpenDisplaySettings_Click(object sender, RoutedEventArgs e) => OpenUrl("ms-settings:display-advanced");
    private void OpenGraphicsSettings_Click(object sender, RoutedEventArgs e) => OpenUrl("ms-settings:display-advancedgraphics");

    private static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch { /* nichts zu tun */ }
    }

    // ===================== Fenster =====================

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (DashboardPage == null || SettingsPage == null || NetworkPage == null || GamesPage == null) return; // während InitializeComponent
        bool dash = NavDashboard.IsChecked == true;
        bool games = NavGames.IsChecked == true;
        bool net = NavNetwork.IsChecked == true;
        bool settings = !dash && !games && !net;
        DashboardPage.Visibility = dash ? Visibility.Visible : Visibility.Collapsed;
        GamesPage.Visibility = games ? Visibility.Visible : Visibility.Collapsed;
        NetworkPage.Visibility = net ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = settings ? Visibility.Visible : Visibility.Collapsed;
        if (net) UpdateNetwork(_ping.Snapshot());
        if (games && _libraryScanned) UpdatePlayTimes();
        if (settings && !_shotKeyOk) RegisterShotKey(); // vielleicht inzwischen frei
        if (settings)
        {
            RefreshKillList();
            UpdateSystemInfo();
        }
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Maximize_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _timer.Stop();
        if (_optimizer.IsActive) _optimizer.Restore(); // Energieplan zurück
        if (_hwnd != IntPtr.Zero)
        {
            Native.UnregisterHotKey(_hwnd, 1);
            Native.UnregisterHotKey(_hwnd, ShotHotkeyId);
        }
        _shotToast?.Close();
        _overlay?.Close();
        _settings.Save();
        _fps.Dispose();
        _client.Dispose();
        _ping.Dispose();
        DisposeNetwork();
        SaveLibrary();
        _hw.Dispose();
    }
}
