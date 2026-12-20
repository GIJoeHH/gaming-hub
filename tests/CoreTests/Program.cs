using System.Net;
using GamingHub.Core;

int failed = 0, passed = 0;
void Check(string name, bool ok)
{
    if (ok) passed++;
    else { failed++; Console.WriteLine("FEHLER: " + name); }
}
bool Near(double a, double b, double eps = 0.01) => Math.Abs(a - b) < eps;

// --- PresentMon-Parser (v2-Format) ---
var p = new PresentMonParser();
Check("Header ist kein Frame", !p.TryParse("Application,ProcessID,SwapChainAddress,PresentRuntime,SyncInterval,PresentFlags,AllowsTearing,PresentMode,CPUStartTime,FrameTime,CPUBusy,CPUWait", out _, out _));
Check("Header erkannt", p.HasHeader);
Check("Frame gelesen", p.TryParse("cs2.exe,1234,0x1A2B,DXGI,0,0,1,Hardware: Independent Flip,12.5,6.944,3.1,3.8", out var chain, out var ms));
Check("Frame-Zeit", Near(ms, 6.944));
Check("Swapchain", chain == "0x1A2B");
Check("Leerzeile", !p.TryParse("", out _, out _));
Check("Kaputte Zeile", !p.TryParse("cs2.exe,1234", out _, out _));

// v1-Format
var p1 = new PresentMonParser();
p1.TryParse("Application,ProcessID,SwapChainAddress,Runtime,SyncInterval,PresentFlags,Dropped,TimeInSeconds,msInPresentAPI,msBetweenPresents", out _, out _);
Check("v1 Frame", p1.TryParse("game.exe,1,0xA,DXGI,0,0,0,1.0,0.2,16.667", out _, out var ms1) && Near(ms1, 16.667));

// --- FrameStats ---
var fs = new FrameStats(10);
double t = 100;
for (int i = 0; i < 600; i++) { fs.Add("A", 10, t); t += 0.010; }      // 100 FPS über 6 s
for (int i = 0; i < 6; i++) { fs.Add("A", 50, t); t += 0.050; }        // 6 Ruckler
for (int i = 0; i < 50; i++) { fs.Add("B", 33, t - 0.5 + i * 0.01); } // Overlay-Swapchain, weniger Frames
var snap = fs.Snapshot(t);
Check("FPS ~ 100 trotz zweiter Swapchain", snap.Fps > 60 && snap.Fps < 101);
Check("1% Low zeigt Ruckler (~22 FPS)", snap.OnePercentLow > 18 && snap.OnePercentLow < 25);
Check("Verlauf gefüllt", snap.History.Length == 180);
Check("Alte Frames verfallen", !fs.Snapshot(t + 30).HasData);
fs.Add("A", 0, t); fs.Add("A", double.NaN, t);
Check("Ungültige Werte ignoriert", !fs.Snapshot(t + 30).HasData);

// --- PingStats ---
var ps = new PingStats(5);
foreach (var v in new double?[] { 20, 30, null, 20, 30 }) ps.Add(v);
var pi = ps.Snapshot();
Check("Ping-Durchschnitt", Near(pi.AvgMs!.Value, 25));
Check("Jitter", Near(pi.JitterMs, 10));
Check("Verlust 20 %", Near(pi.LossPercent, 20));
ps.Add(null); ps.Add(null);
Check("Verluste in Folge", ps.ConsecutiveLosses == 2);
Check("Fenstergröße", Near(ps.Snapshot().LossPercent, 60));
var empty = new PingStats();
Check("Leere Statistik", empty.Snapshot().AvgMs == null);

// --- IpUtil ---
Check("1.1.1.1 öffentlich", IpUtil.IsPublicIPv4(IPAddress.Parse("1.1.1.1")));
Check("192.168 privat", !IpUtil.IsPublicIPv4(IPAddress.Parse("192.168.0.5")));
Check("10.x privat", !IpUtil.IsPublicIPv4(IPAddress.Parse("10.2.3.4")));
Check("172.20 privat", !IpUtil.IsPublicIPv4(IPAddress.Parse("172.20.1.1")));
Check("172.32 öffentlich", IpUtil.IsPublicIPv4(IPAddress.Parse("172.32.1.1")));
Check("127 loopback", !IpUtil.IsPublicIPv4(IPAddress.Parse("127.0.0.1")));
Check("IPv6 nein", !IpUtil.IsPublicIPv4(IPAddress.Parse("2606:4700::1111")));

// --- AccentMath ---
var (r, g, b) = AccentMath.ParseHex("#1E90FF");
Check("Hex lesen", r == 0x1E && g == 0x90 && b == 0xFF);
Check("Hex schreiben", AccentMath.ToHex(r, g, b) == "#1E90FF");
Check("ABGR", (uint)AccentMath.ToAbgr(0x11, 0x22, 0x33) == 0xFF332211);
var pal = AccentMath.BuildPalette(0x1E, 0x90, 0xFF);
Check("Palette 32 Byte", pal.Length == 32);
Check("Palette Index 3 = Grundfarbe", pal[12] == 0x1E && pal[13] == 0x90 && pal[14] == 0xFF);
Check("Palette hell->dunkel", pal[0] + pal[1] + pal[2] > pal[28] + pal[29] + pal[30]);
var red = AccentMath.FromHsv(0, 1, 1);
Check("HSV rot", red == (255, 0, 0));
var blue = AccentMath.FromHsv(240, 1, 1);
Check("HSV blau", blue == (0, 0, 255));
Check("Farbton", Near(AccentMath.Hue(0, 0, 255), 240));
try { AccentMath.ParseHex("xyz"); Check("Falsches Hex wirft", false); } catch (FormatException) { Check("Falsches Hex wirft", true); }

// --- GameRules ---
Check("CS2 ist Spiel", GameRules.LooksLikeGame("cs2.exe", @"C:\x\cs2.exe", false));
Check("Steam-Ordner", GameRules.LooksLikeGame("MyIndie", @"D:\SteamLibrary\steamapps\common\Indie\MyIndie.exe", false));
Check("Vollbild-Programm", GameRules.LooksLikeGame("unknown", @"C:\Program Files\Foo\unknown.exe", true));
Check("Chrome im Vollbild ist kein Spiel", !GameRules.LooksLikeGame("chrome", @"C:\Program Files\Google\chrome.exe", true));
Check("Systemprogramm im Vollbild nein", !GameRules.LooksLikeGame("foo", @"C:\Windows\System32\foo.exe", true));
Check("Normales Fenster nein", !GameRules.LooksLikeGame("notepad", @"C:\Windows\notepad.exe", false));
Check("svchost geschützt", GameRules.IsProtected("svchost.exe"));
Check("Anti-Cheat geschützt", GameRules.IsProtected("vgc"));
Check("OneDrive nicht geschützt", !GameRules.IsProtected("OneDrive"));

// --- NetDiagnosis ---
PingSnapshot P(double? avg, double jit = 0, double loss = 0) => new(avg, jit, loss, avg);
Check("Router LAN gut", NetDiagnosis.RateRouter(P(1), false) == NetLevel.Good);
Check("Router LAN 12 ms schlecht", NetDiagnosis.RateRouter(P(12), false) == NetLevel.Bad);
Check("Router WLAN 12 ms nur Warnung", NetDiagnosis.RateRouter(P(12), true) == NetLevel.Warn);
Check("Router viel Verlust schlecht", NetDiagnosis.RateRouter(P(2, 0, 12), true) == NetLevel.Bad);
Check("Router 1 von 30 verloren ok", NetDiagnosis.RateRouter(P(2, 0, 100.0 / 30), true) == NetLevel.Good);
Check("Internet 1 von 30 verloren nur Warnung", NetDiagnosis.RateInternet(P(30, 0, 100.0 / 30)) == NetLevel.Warn);
Check("Zu wenige Messungen unbekannt", NetDiagnosis.RateInternet(new PingSnapshot(30, 0, 25, 30, 4)) == NetLevel.Unknown);
Check("Router ohne Antwort unbekannt", NetDiagnosis.RateRouter(P(null), true) == NetLevel.Unknown);
Check("Internet 30 ms gut", NetDiagnosis.RateInternet(P(30)) == NetLevel.Good);
Check("Internet 90 ms Warnung", NetDiagnosis.RateInternet(P(90)) == NetLevel.Warn);
Check("Internet tot schlecht", NetDiagnosis.RateInternet(P(null, 0, 100)) == NetLevel.Bad);
Check("Diagnose Heimnetz", NetDiagnosis.Evaluate(P(40, 20), P(80, 25), true).Title == "Problem im Heimnetz");
Check("Diagnose außerhalb", NetDiagnosis.Evaluate(P(2), P(150), true).Title == "Problem außerhalb des Heimnetzes");
Check("Diagnose alles gut", NetDiagnosis.Evaluate(P(2), P(25), false).Level == NetLevel.Good);
Check("Diagnose Router stumm", NetDiagnosis.Evaluate(P(null), P(25), false).Title == "Internet gut");
Check("Diagnose läuft", NetDiagnosis.Evaluate(PingSnapshot.Empty, PingSnapshot.Empty, false).Level == NetLevel.Unknown);
Check("Download-Hinweis", NetDiagnosis.Evaluate(P(2), P(90), false, 55).Detail.Contains("55 Mbit/s"));

// --- RollingSeries ---
var rs = new RollingSeries(3);
rs.Add(1); rs.Add(null); rs.Add(3); rs.Add(4);
var ra = rs.ToArray();
Check("Verlauf begrenzt", ra.Length == 3 && ra[0] == null && ra[2] == 4);
rs.Add(null); rs.Add(null);
rs.MarkTrailingLossAsGap(4);
ra = rs.ToArray();
Check("Lücke statt Verlust", ra[0] == 4 && double.IsNaN(ra[1]!.Value) && double.IsNaN(ra[2]!.Value));
rs.Clear();
Check("Verlauf leer", rs.ToArray().Length == 0);

// --- Spielebibliothek ---
var lfv = """
"libraryfolders"
{
	"0"
	{
		"path"		"C:\\Program Files (x86)\\Steam"
		"apps" { "228980" "1" "730" "2" }
	}
	"1"
	{
		"path"		"D:\\SteamLibrary"
	}
}
""";
var libs = SteamParser.LibraryPaths(lfv);
Check("Steam-Bibliotheken", libs.Count == 2 && libs[0] == @"C:\Program Files (x86)\Steam" && libs[1] == @"D:\SteamLibrary");
Check("Steam altes Format", SteamParser.LibraryPaths("\"LibraryFolders\" { \"TimeNextStatsReport\" \"1\" \"1\" \"E:\\\\Games\" }").SequenceEqual(new[] { @"E:\Games" }));
var acf = """
"AppState"
{
	"appid"		"730"
	"name"		"Counter-Strike 2"
	"StateFlags"		"4"
	"installdir"		"Counter-Strike Global Offensive"
	// Kommentar
	"UserConfig" { "language" "german" }
}
""";
var app = SteamParser.ParseAppManifest(acf);
Check("ACF gelesen", app != null && app.AppId == "730" && app.Name == "Counter-Strike 2" && app.FullyInstalled && app.InstallDir == "Counter-Strike Global Offensive");
Check("ACF halb installiert", SteamParser.ParseAppManifest(acf.Replace("\"4\"", "\"1026\""))!.FullyInstalled == false);
Check("ACF kaputt", SteamParser.ParseAppManifest("{{{") == null);
Check("Redist kein Spiel", SteamParser.IsTool("228980", "Steamworks Common Redistributables"));
Check("Proton kein Spiel", SteamParser.IsTool("999", "Proton 9.0"));
Check("CS2 ist Spiel", !SteamParser.IsTool("730", "Counter-Strike 2"));

var epic = EpicParser.Parse("""
{"AppName":"Fortnite","DisplayName":"Fortnite","InstallLocation":"C:\\Program Files\\Epic Games\\Fortnite",
 "LaunchExecutable":"FortniteGame/Binaries/Win64/FortniteLauncher.exe","CatalogNamespace":"fn","CatalogItemId":"4fe75bbc5a674f4f9b356b5c90567da5",
 "AppCategories":["public","games","applications"],"bIsIncompleteInstall":false}
""");
Check("Epic gelesen", epic != null && epic.DisplayName == "Fortnite" && epic.LaunchUri.StartsWith("com.epicgames.launcher://apps/fn%3A4fe75bbc5a674f4f9b356b5c90567da5%3AFortnite?action=launch"));
Check("Epic Unreal Engine kein Spiel", EpicParser.Parse("""{"AppName":"UE_5.4","DisplayName":"Unreal Engine","InstallLocation":"C:\\UE","AppCategories":["engines"]}""") == null);
Check("Epic unvollständig", EpicParser.Parse("""{"AppName":"X","DisplayName":"X","InstallLocation":"C:\\X","bIsIncompleteInstall":true}""") == null);

var riot = RiotParser.ParseUninstall("\"C:\\Riot Games\\Riot Client\\RiotClientServices.exe\" --uninstall-product=valorant --uninstall-patchline=live");
Check("Riot gelesen", riot != null && riot.ClientExe == @"C:\Riot Games\Riot Client\RiotClientServices.exe" && riot.Product == "valorant" && riot.Patchline == "live");
Check("Riot Einschleusen abgelehnt", RiotParser.ParseUninstall("\"C:\\R\\RiotClientServices.exe\" --uninstall-product=x&calc") == null);
Check("Kein Riot", RiotParser.ParseUninstall("C:\\foo\\uninstall.exe") == null);

var entries = new[]
{
    new LibraryEntry("steam:730", "CS2", "Steam", @"D:\SteamLibrary\steamapps\common\Counter-Strike Global Offensive", "steam://rungameid/730"),
    new LibraryEntry("x:1", "Sub", "Steam", @"D:\SteamLibrary\steamapps\common", "x"),
    new LibraryEntry("x:2", "Laufwerk", "Eigenes", @"D:\", "y"),
    new LibraryEntry("exe:mc", "MC", "Erkannt", null, @"C:\Games\mc.exe"),
};
Check("Zuordnung längster Ordner", GameMatcher.Find(entries, @"d:\steamlibrary\steamapps\common\Counter-Strike Global Offensive\game\bin\win64\cs2.exe")?.Id == "steam:730");
Check("Zuordnung exe", GameMatcher.Find(entries, @"C:\Games\mc.exe")?.Id == "exe:mc");
Check("Laufwerk zählt nicht", GameMatcher.Find(entries, @"D:\Other\a.exe") == null);

var book = new PlayTimeBook();
var monday = new DateTime(2026, 12, 7, 18, 0, 0);
book.Add("a", 500, monday.AddDays(-1));  // Sonntag (letzte Woche)
book.Add("a", 120, monday);
book.Add("b", 300, monday.AddDays(2));
book.Add("a", 99999, monday); // Ausreißer
Check("Spielzeit gesamt", Near(book.Seconds("a"), 620));
Check("Spielzeit Woche", Near(book.WeekSeconds(monday.AddDays(2)), 420));
Check("Spielzeit Tag", Near(book.DaySeconds(monday), 120));
book.Prune(monday.AddDays(60));
Check("Alte Tage gelöscht", book.Games["a"].Days.Count == 0 && Near(book.Seconds("a"), 620));
Check("Format", PlayTimeBook.Format(3720) == "1 Std 2 Min" && PlayTimeBook.Format(600) == "10 Min" && PlayTimeBook.Format(7200) == "2 Std");

// --- Screenshots ---
Check("Ordnername Doppelpunkt", ScreenshotNaming.SafeFolderName("Tom Clancy's Rainbow Six®: Siege") == "Tom Clancy's Rainbow Six Siege");
Check("Ordnername leer", ScreenshotNaming.SafeFolderName("  ") == "Desktop");
Check("Ordnername reserviert", ScreenshotNaming.SafeFolderName("CON") == "_CON");
Check("Ordnername Punkt am Ende", ScreenshotNaming.SafeFolderName("Game...") == "Game");
Check("Ordnername Pfad-Trick", !ScreenshotNaming.SafeFolderName(@"..\..\Windows").Contains('\\'));
var t0 = new DateTime(2026, 12, 7, 18, 32, 5);
Check("Dateiname", ScreenshotNaming.FileName("Fortnite", t0, "png") == "Fortnite_2026-12-07_18-32-05.png");
Check("Dateiname doppelt", ScreenshotNaming.FileName("Fortnite", t0, "png", n => n == "Fortnite_2026-12-07_18-32-05.png") == "Fortnite_2026-12-07_18-32-05_2.png");
var gb = ScreenshotNaming.ParseGameBarName("Fortnite 2026-12-07 18-32-05.png");
Check("Game Bar neu", gb.Game == "Fortnite" && gb.Time == t0);
var gb2 = ScreenshotNaming.ParseGameBarName("Counter-Strike 2 12_7_2026 6_32_05 PM.png");
Check("Game Bar alt", gb2.Game == "Counter-Strike 2" && gb2.Time == t0);
Check("Game Bar unbekannt", ScreenshotNaming.ParseGameBarName("irgendwas.png").Game == "irgendwas");
Check("Bild erkannt", ScreenshotNaming.IsImage("a.JPG") && !ScreenshotNaming.IsImage("a.mp4"));

// --- Sitzungen & Wochenrückblick ---
var rec = new SessionRecorder();
var st = new DateTime(2026, 12, 1, 17, 0, 0);
rec.Start("steam:730", "CS2", st);
for (int i = 0; i < 600; i++) rec.Add(1, i < 10 ? 0 : 144, 90, 70, i == 300 ? 83 : 75, 25);
var sess = rec.Finish();
Check("Sitzung 10 Min", sess != null && Near(sess.Minutes, 10));
Check("Sitzung FPS ohne Ladebildschirm", sess!.AvgFps == 144 && sess.AvgLow == 90);
Check("Sitzung Max-Temp", sess.MaxGpuTemp == 83 && sess.MaxCpuTemp == 70 && sess.AvgPing == 25);
rec.Start("x", "X", st);
rec.Add(1, 60, 50, null, null, null);
Check("Kurze Sitzung verworfen", rec.Finish() == null);
Check("Wochenstart", WeeklyReview.WeekStartOf(new DateTime(2026, 12, 6)) == new DateTime(2026, 11, 30) && WeeklyReview.WeekStartOf(new DateTime(2026, 12, 7)) == new DateTime(2026, 12, 7));
Check("Letzte Woche", WeeklyReview.LastWeekStart(new DateTime(2026, 12, 7, 9, 0, 0)) == new DateTime(2026, 11, 30));
var sessions = new List<GameSession>
{
    new() { GameId = "a", GameName = "A", Start = new DateTime(2026, 12, 1, 18, 0, 0), Minutes = 60, AvgFps = 100, MaxGpuTemp = 70, AvgPing = 30 },
    new() { GameId = "a", GameName = "A", Start = new DateTime(2026, 12, 2, 18, 0, 0), Minutes = 30, AvgFps = 160, MaxGpuTemp = 88, AvgPing = 20 },
    new() { GameId = "b", GameName = "B", Start = new DateTime(2026, 12, 3, 18, 0, 0), Minutes = 45 },
    new() { GameId = "b", GameName = "B", Start = new DateTime(2026, 12, 8, 18, 0, 0), Minutes = 500 }, // nächste Woche
};
var wk = WeeklyReview.Build(sessions, new DateTime(2026, 11, 30));
Check("Woche Summe", Near(wk.TotalMinutes, 135));
Check("Woche Reihenfolge", wk.Games[0].GameId == "a" && wk.Games[0].Sessions == 2 && Near(wk.Games[0].Minutes, 90));
Check("Woche FPS gewichtet", wk.Games[0].AvgFps == 120 && wk.Games[1].AvgFps == null);
Check("Woche heißester/bester Ping", wk.Hottest?.MaxGpuTemp == 88 && wk.BestPing?.AvgPing == 20 && wk.Longest?.Minutes == 60);
var trend = Enumerable.Range(0, 8).Select(i => new GameSession { GameId = "c", Start = st.AddDays(i), Minutes = 30, AvgFps = i < 5 ? 100 : 80 });
Check("FPS-Trend schlechter", WeeklyReview.FpsTrendPercent(trend) == -20);
Check("FPS-Trend zu wenig Daten", WeeklyReview.FpsTrendPercent(trend.Take(3)) == null);
Check("Profil leer", new GameProfile().IsEmpty && !new GameProfile { Overlay = true }.IsEmpty);

// --- Fortnite-Turnier-Check ---
var okState = new SecurityState(FirmwareMode.Uefi, true, 2, true, "ASUSTeK COMPUTER INC.", "ROG STRIX B550-F", "AMD");
var tr = TournamentCheck.Evaluate(okState);
Check("Turnier bereit", tr.Ready && tr.Steps.Count == 0 && !tr.LegacyBlocker);
var sbOff = TournamentCheck.Evaluate(okState with { SecureBoot = false });
Check("Secure Boot fehlt", !sbOff.Ready && sbOff.Steps.Any(x => x.StartsWith("Secure Boot einschalten")) && !sbOff.Steps.Any(x => x.StartsWith("TPM einschalten")));
Check("ASUS-Anleitung AMD", sbOff.Steps.Any(x => x.Contains("Install Default Secure Boot keys")));
var tpmOff = TournamentCheck.Evaluate(okState with { TpmVersion = 0, BoardVendor = "Micro-Star International Co., Ltd.", CpuVendor = "Intel" });
Check("TPM fehlt MSI Intel", !tpmOff.Ready && tpmOff.Steps.Any(x => x.StartsWith("TPM einschalten") && x.Contains("PTT")) && tpmOff.Rows.Any(r => r.Detail.Contains("Intel PTT")));
var legacy = TournamentCheck.Evaluate(okState with { Firmware = FirmwareMode.LegacyBios, SecureBoot = false });
Check("Legacy blockiert", legacy.LegacyBlocker && !legacy.Ready && legacy.Steps[0].Contains("NICHT"));
var unk = TournamentCheck.Evaluate(okState with { TpmVersion = null });
Check("Unbekannt nicht bereit", !unk.Ready && unk.Verdict.StartsWith("?"));
Check("Firmware unbekannt + Secure Boot an = bereit", TournamentCheck.Evaluate(okState with { Firmware = FirmwareMode.Unknown }).Ready);
var unkFw = TournamentCheck.Evaluate(okState with { Firmware = FirmwareMode.Unknown, SecureBoot = false });
Check("CSM nur nach msinfo32-Prüfung", unkFw.Steps.Any(x => x.StartsWith("Erst prüfen")) && !unkFw.Steps.Any(x => x.StartsWith("CSM ausschalten")));
Check("TPM unbekannt: kein Einschalt-Schritt", !unk.Steps.Any(x => x.StartsWith("TPM einschalten")) && unk.Steps.Any(x => x.Contains("tpm.msc")));
Check("Legacy mit BitLocker-Hinweis", legacy.Steps.Any(x => x.Contains("BitLocker")));
Check("Hersteller normalisiert", BiosGuide.NormalizeVendor("Gigabyte Technology Co., Ltd.") == "Gigabyte" && BiosGuide.NormalizeVendor("HP") == "HP" && BiosGuide.NormalizeVendor("Foo") == "");
Check("Unbekannter Hersteller", BiosGuide.For("Foo", "").Name == "Mainboard");

Console.WriteLine($"{passed} Tests ok, {failed} fehlgeschlagen");
return failed == 0 ? 0 : 1;
