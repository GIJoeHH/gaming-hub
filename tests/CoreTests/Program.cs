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

Console.WriteLine($"{passed} Tests ok, {failed} fehlgeschlagen");
return failed == 0 ? 0 : 1;
