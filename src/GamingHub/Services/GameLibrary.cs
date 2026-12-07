using System.Diagnostics;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GamingHub.Core;
using Microsoft.Win32;

namespace GamingHub.Services;

public sealed class ManualGame
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Exe { get; set; } = "";
    /// <summary>Gesetzt bei Store-/Xbox-Spielen: Start über shell:AppsFolder.</summary>
    public string? Aumid { get; set; }
}

/// <summary>Gespeichert unter %AppData%\GamingHub\library.json.</summary>
public sealed class LibraryData
{
    public HashSet<string> Favorites { get; set; } = new();
    public HashSet<string> Hidden { get; set; } = new();
    public List<ManualGame> Manual { get; set; } = new();
    public List<ManualGame> Detected { get; set; } = new();
    public PlayTimeBook PlayTime { get; set; } = new();
    public Dictionary<string, GameProfile> Profiles { get; set; } = new();
    public List<GameSession> Sessions { get; set; } = new();
    /// <summary>Montag der Woche, deren Rückblick zuletzt angesehen wurde.</summary>
    public DateTime? ReviewSeenWeek { get; set; }
    /// <summary>Treiberversion, für die der Hinweis „veraltet“ weggeklickt wurde.</summary>
    public string? DriverHintDismissed { get; set; }
}

/// <summary>
/// Spielebibliothek: liest installierte Spiele aus Steam, Epic, GOG, Riot und Ubisoft,
/// ergänzt von Hand hinzugefügte und vom Hub erkannte Spiele, startet sie und zählt die Spielzeit.
/// </summary>
public sealed class GameLibrary
{
    private static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GamingHub");
    private static string FilePath => Path.Combine(Dir, "library.json");
    private static string CoverDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GamingHub", "covers");

    private readonly object _lock = new();
    private List<LibraryEntry> _scanned = new();
    private string? _steamPath;
    public string? SteamPath => _steamPath;

    public LibraryData Data { get; private set; } = new();
    public List<string> ScanNotes { get; } = new();
    public bool Dirty { get; set; }

    // ===================== Laden / Speichern =====================

    public void Load()
    {
        try
        {
            if (File.Exists(FilePath))
                Data = JsonSerializer.Deserialize<LibraryData>(File.ReadAllText(FilePath)) ?? new LibraryData();
        }
        catch (IOException)
        {
            // Datei gerade gesperrt (z. B. Virenscanner): nicht speichern, sonst wäre die Bibliothek weg
            Data = new LibraryData();
            _readOnly = true;
        }
        catch (UnauthorizedAccessException)
        {
            Data = new LibraryData();
            _readOnly = true;
        }
        catch (JsonException)
        {
            // Kaputte Datei aufheben statt überschreiben
            try { File.Copy(FilePath, FilePath + ".kaputt", true); } catch { /* egal */ }
            Data = new LibraryData();
        }
        Data.Favorites ??= new();
        Data.Hidden ??= new();
        Data.Manual ??= new();
        Data.Detected ??= new();
        Data.PlayTime ??= new();
        Data.Profiles ??= new();
        Data.Sessions ??= new();
        Data.Sessions.RemoveAll(x => x == null);
        Data.PlayTime.Games ??= new();
        foreach (var g in Data.PlayTime.Games.Values) g.Days ??= new();
        Data.Manual.RemoveAll(m => m == null || string.IsNullOrWhiteSpace(m.Exe));
        Data.Detected.RemoveAll(m => m == null || string.IsNullOrWhiteSpace(m.Exe));
        Data.PlayTime.Prune(DateTime.Now);
    }

    private bool _readOnly;

    public void Save()
    {
        if (_readOnly) return;
        try
        {
            Directory.CreateDirectory(Dir);
            string json;
            lock (_lock) json = JsonSerializer.Serialize(Data, new JsonSerializerOptions { WriteIndented = true });
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, FilePath, true);
            Dirty = false;
        }
        catch { /* nicht kritisch */ }
    }

    // ===================== Alle Spiele =====================

    /// <summary>Eingelesene + eigene + erkannte Spiele (ohne Doppelte).</summary>
    public List<LibraryEntry> All()
    {
        lock (_lock)
        {
            var list = new List<LibraryEntry>(_scanned);
            foreach (var m in Data.Manual) list.Add(ToEntry(m, "Eigenes"));
            foreach (var d in Data.Detected)
                if (GameMatcher.Find(list, d.Exe) == null) list.Add(ToEntry(d, "Erkannt"));
            return list
                .GroupBy(e => e.Id, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .ToList();
        }
    }

    private static LibraryEntry ToEntry(ManualGame m, string source) => m.Aumid != null
        ? new LibraryEntry(m.Id, m.Name, "Xbox", SafeDir(m.Exe), @"shell:AppsFolder\" + m.Aumid, null, m.Exe)
        : new LibraryEntry(m.Id, m.Name, source, null, m.Exe, null, m.Exe);

    private static string? SafeDir(string exe)
    {
        try { return Path.GetDirectoryName(exe); } catch { return null; }
    }

    /// <summary>Liest alle Launcher neu ein (dauert etwas – im Hintergrund aufrufen).</summary>
    public void Scan()
    {
        var found = new List<LibraryEntry>();
        var notes = new List<string>();
        void Try(string name, Action<List<LibraryEntry>> scan)
        {
            try { scan(found); }
            catch (Exception ex) { notes.Add($"{name}: {ex.Message}"); }
        }
        Try("Steam", ScanSteam);
        Try("Epic", ScanEpic);
        Try("GOG", ScanGog);
        Try("Riot", ScanRiot);
        Try("Ubisoft", ScanUbisoft);

        // Dasselbe Spiel aus zwei Launchern (z. B. Ubisoft-Spiel über Steam gekauft) nur einmal zeigen
        var seenDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        found = found.Where(e => e.InstallDir == null || seenDirs.Add(GameMatcher.Norm(e.InstallDir).TrimEnd('\\'))).ToList();

        lock (_lock)
        {
            _scanned = found;
            ScanNotes.Clear();
            ScanNotes.AddRange(notes);
        }
    }

    private void ScanSteam(List<LibraryEntry> list)
    {
        var steam = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string
                    ?? Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath", null) as string;
        if (string.IsNullOrWhiteSpace(steam)) return;
        steam = steam.Replace('/', '\\');
        _steamPath = steam;

        var libs = new List<string> { steam };
        var vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
        if (File.Exists(vdf)) libs.AddRange(SteamParser.LibraryPaths(File.ReadAllText(vdf)));

        foreach (var lib in libs.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var apps = Path.Combine(lib, "steamapps");
            if (!Directory.Exists(apps)) continue;
            foreach (var acf in Directory.EnumerateFiles(apps, "appmanifest_*.acf"))
            {
                SteamApp? app;
                try { app = SteamParser.ParseAppManifest(File.ReadAllText(acf)); }
                catch { continue; }
                if (app == null || !app.FullyInstalled || SteamParser.IsTool(app.AppId, app.Name)) continue;
                if (!app.AppId.All(char.IsDigit)) continue;
                var dir = Path.Combine(apps, "common", app.InstallDir);
                list.Add(new LibraryEntry("steam:" + app.AppId, app.Name, "Steam", dir, "steam://rungameid/" + app.AppId,
                    SteamAppId: app.AppId, SizeBytes: app.SizeOnDisk > 0 ? app.SizeOnDisk : null));
            }
        }
    }

    private static void ScanEpic(List<LibraryEntry> list)
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Epic", "EpicGamesLauncher", "Data", "Manifests");
        if (!Directory.Exists(dir)) return;
        foreach (var file in Directory.EnumerateFiles(dir, "*.item"))
        {
            EpicGame? g;
            try { g = EpicParser.Parse(File.ReadAllText(file)); }
            catch { continue; }
            if (g == null || !Directory.Exists(g.InstallLocation)) continue;
            string? exe = g.LaunchExecutable != null ? Path.Combine(g.InstallLocation, g.LaunchExecutable.Replace('/', '\\')) : null;
            list.Add(new LibraryEntry("epic:" + g.AppName, g.DisplayName, "Epic", g.InstallLocation, g.LaunchUri, null,
                exe != null && File.Exists(exe) ? exe : null));
        }
    }

    private static void ScanGog(List<LibraryEntry> list)
    {
        using var root = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\GOG.com\Games");
        if (root == null) return;
        foreach (var id in root.GetSubKeyNames())
        {
            using var k = root.OpenSubKey(id);
            if (k?.GetValue("gameName") is not string name || k.GetValue("exe") is not string exe || !File.Exists(exe)) continue;
            if (k.GetValue("dependsOn") is string dep && dep.Trim().Length > 0) continue; // Zusatzinhalt
            var path = k.GetValue("path") as string;
            list.Add(new LibraryEntry("gog:" + id, name, "GOG", path, exe, k.GetValue("launchParam") as string, exe));
        }
    }

    private static void ScanRiot(List<LibraryEntry> list)
    {
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            using var root = hive.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall");
            if (root == null) continue;
            foreach (var sub in root.GetSubKeyNames())
            {
                if (!sub.StartsWith("Riot Game", StringComparison.OrdinalIgnoreCase)) continue;
                using var k = root.OpenSubKey(sub);
                var p = RiotParser.ParseUninstall(k?.GetValue("UninstallString") as string);
                if (p == null || p.Product.Equals("riot_client", StringComparison.OrdinalIgnoreCase) || !File.Exists(p.ClientExe)) continue;
                var name = k!.GetValue("DisplayName") as string ?? p.Product;
                var icon = StripIconIndex(k.GetValue("DisplayIcon") as string);
                list.Add(new LibraryEntry($"riot:{p.Product}.{p.Patchline}", name, "Riot", k.GetValue("InstallLocation") as string,
                    p.ClientExe, $"--launch-product={p.Product} --launch-patchline={p.Patchline}",
                    icon != null && File.Exists(icon) ? icon : null));
            }
        }
    }

    /// <summary>"C:\x\game.ico,0" -> C:\x\game.ico</summary>
    private static string? StripIconIndex(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Trim();
        int comma = s.LastIndexOf(',');
        if (comma > 0 && int.TryParse(s.AsSpan(comma + 1), out _)) s = s[..comma];
        return s.Trim().Trim('"');
    }

    private static void ScanUbisoft(List<LibraryEntry> list)
    {
        using var root = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Ubisoft\Launcher\Installs");
        if (root == null) return;
        foreach (var id in root.GetSubKeyNames())
        {
            if (!id.All(char.IsDigit)) continue;
            using var k = root.OpenSubKey(id);
            if (k?.GetValue("InstallDir") is not string dir) continue;
            dir = dir.Replace('/', '\\').TrimEnd('\\');
            if (!Directory.Exists(dir)) continue;
            list.Add(new LibraryEntry("ubisoft:" + id, Path.GetFileName(dir), "Ubisoft", dir, $"uplay://launch/{id}/0"));
        }
    }

    // ===================== Spiele hinzufügen / erkennen =====================

    public LibraryEntry AddManual(string exe)
    {
        var m = new ManualGame { Id = "exe:" + exe.ToLowerInvariant(), Name = NiceName(exe), Exe = exe };
        lock (_lock)
        {
            Data.Manual.RemoveAll(x => x.Id == m.Id);
            Data.Manual.Add(m);
            Data.Hidden.Remove(m.Id);
        }
        Dirty = true;
        return ToEntry(m, "Eigenes");
    }

    /// <summary>
    /// Vom Hub erkanntes laufendes Spiel: zugehöriger Bibliothekseintrag, oder – falls unbekannt – neu aufnehmen.
    /// </summary>
    /// <param name="allowAdd">false bei von Hand gewählten Programmen – die kommen nicht in die Bibliothek.</param>
    public LibraryEntry? EntryForRunningGame(GameInfo game, bool allowAdd, out bool added)
    {
        added = false;
        if (string.IsNullOrWhiteSpace(game.Path)) return null;
        var all = All();
        var hit = GameMatcher.Find(all, game.Path);
        if (hit != null || !allowAdd) return hit;

        // Java (Minecraft Java Edition) & Co. lassen sich nicht direkt starten
        var proc = GameRules.Strip(game.Name).ToLowerInvariant();
        if (proc is "java" or "javaw" || GameRules.IsNeverGame(proc)) return null;
        // Steam-Werkzeuge und Installer (Spiele selbst hat das Einlesen schon gefunden)
        var lower = game.Path.ToLowerInvariant();
        if (lower.Contains(@"\steamapps\common\") || lower.Contains("_commonredist") || lower.Contains(@"\redist")) return null;

        var m = new ManualGame
        {
            Id = "exe:" + game.Path.ToLowerInvariant(),
            Name = NiceName(game.Path, game.Name),
            Exe = game.Path,
            Aumid = AumidOf(game.Pid),
        };
        lock (_lock)
        {
            if (Data.Detected.Count >= 100) Data.Detected.RemoveAt(0);
            Data.Detected.Add(m);
        }
        Dirty = true;
        added = true;
        return ToEntry(m, "Erkannt");
    }

    public void AddPlayTime(string id, double seconds)
    {
        lock (_lock) Data.PlayTime.Add(id, seconds, DateTime.Now);
        Dirty = true;
    }

    public GameProfile? ProfileOf(string id)
    {
        lock (_lock) return Data.Profiles.TryGetValue(id, out var p) ? p : null;
    }

    public void SetProfile(string id, GameProfile p)
    {
        lock (_lock)
        {
            if (p.IsEmpty) Data.Profiles.Remove(id);
            else Data.Profiles[id] = p;
        }
        Dirty = true;
    }

    public void AddSession(GameSession s)
    {
        lock (_lock)
        {
            Data.Sessions.Add(s);
            if (Data.Sessions.Count > 500) Data.Sessions.RemoveRange(0, Data.Sessions.Count - 500);
        }
        Dirty = true;
    }

    public List<GameSession> SessionsSnapshot()
    {
        lock (_lock) return Data.Sessions.ToList();
    }

    public void ToggleFavorite(string id)
    {
        lock (_lock) { if (!Data.Favorites.Remove(id)) Data.Favorites.Add(id); }
        Dirty = true;
    }

    public void Hide(string id)
    {
        lock (_lock)
        {
            Data.Hidden.Add(id);
        }
        Dirty = true;
    }

    public void UnhideAll()
    {
        lock (_lock) Data.Hidden.Clear();
        Dirty = true;
    }

    private static string NiceName(string exe, string? fallback = null)
    {
        try
        {
            var vi = FileVersionInfo.GetVersionInfo(exe);
            foreach (var cand in new[] { vi.ProductName, vi.FileDescription })
            {
                var c = cand?.Trim();
                if (string.IsNullOrEmpty(c) || c.Length > 60) continue;
                if (c.Contains("Windows", StringComparison.OrdinalIgnoreCase) || c.Contains("Launcher", StringComparison.OrdinalIgnoreCase)) continue;
                return c;
            }
        }
        catch { /* egal */ }
        return fallback ?? Path.GetFileNameWithoutExtension(exe);
    }

    // ===================== Starten =====================

    private static readonly string[] AllowedSchemes = { "steam://", "com.epicgames.launcher://", "uplay://" };

    /// <summary>Startet das Spiel. Gibt eine Fehlermeldung zurück oder null.</summary>
    public static string? Launch(LibraryEntry e)
    {
        try
        {
            if (AllowedSchemes.Any(s => e.Launch.StartsWith(s, StringComparison.OrdinalIgnoreCase)))
            {
                Process.Start(new ProcessStartInfo(e.Launch) { UseShellExecute = true })?.Dispose();
                return null;
            }
            if (e.Launch.StartsWith(@"shell:AppsFolder\", StringComparison.OrdinalIgnoreCase))
            {
                var aumid = e.Launch[@"shell:AppsFolder\".Length..];
                if (!aumid.All(c => char.IsLetterOrDigit(c) || c is '.' or '_' or '!' or '-')) return "Ungültiger Store-Eintrag.";
                Process.Start(new ProcessStartInfo("explorer.exe", e.Launch) { UseShellExecute = false })?.Dispose();
                return null;
            }
            if (!File.Exists(e.Launch)) return "Spiel nicht gefunden – wurde es deinstalliert oder verschoben?";
            Process.Start(new ProcessStartInfo(e.Launch, e.LaunchArgs ?? "")
            {
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(e.Launch) ?? "",
            })?.Dispose();
            return null;
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return "Abgebrochen.";
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    public static void OpenFolder(LibraryEntry e)
    {
        var dir = e.InstallDir ?? (File.Exists(e.Launch) ? Path.GetDirectoryName(e.Launch) : null);
        if (dir == null || !Directory.Exists(dir)) return;
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = false })?.Dispose(); }
        catch { /* egal */ }
    }

    // ===================== Cover & Symbole =====================

    /// <summary>Lokales Cover-Bild (Hochformat), falls vorhanden.</summary>
    public string? CoverFile(LibraryEntry e)
    {
        if (e.SteamAppId == null) return null;
        var cached = Path.Combine(CoverDir, $"steam_{e.SteamAppId}.jpg");
        if (File.Exists(cached)) return cached;
        if (_steamPath == null) return null;
        try
        {
            var cache = Path.Combine(_steamPath, "appcache", "librarycache");
            var old = Path.Combine(cache, $"{e.SteamAppId}_library_600x900.jpg");
            if (File.Exists(old)) return old;
            var appDir = Path.Combine(cache, e.SteamAppId);
            if (Directory.Exists(appDir))
                return Directory.EnumerateFiles(appDir, "library_600x900*.jpg", SearchOption.AllDirectories).FirstOrDefault();
        }
        catch { /* egal */ }
        return null;
    }

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    /// <summary>Lädt fehlende Steam-Cover vom offiziellen Steam-Server (nur die Spiel-Nummer wird übertragen).</summary>
    public async Task<string?> DownloadSteamCoverAsync(LibraryEntry e)
    {
        if (e.SteamAppId == null || !e.SteamAppId.All(char.IsDigit)) return null;
        try
        {
            Directory.CreateDirectory(CoverDir);
            var file = Path.Combine(CoverDir, $"steam_{e.SteamAppId}.jpg");
            byte[]? bytes = null;
            foreach (var host in new[] { "https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps", "https://cdn.cloudflare.steamstatic.com/steam/apps" })
            {
                try { bytes = await Http.GetByteArrayAsync($"{host}/{e.SteamAppId}/library_600x900.jpg"); }
                catch (HttpRequestException) { continue; }
                if (bytes.Length >= 1000 && bytes.Length <= 5_000_000) break;
                bytes = null;
            }
            if (bytes == null) return null;
            await File.WriteAllBytesAsync(file, bytes);
            return file;
        }
        catch { return null; }
    }

    public static ImageSource? LoadImage(string file, int decodeWidth)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bmp.DecodePixelWidth = decodeWidth;
            bmp.UriSource = new Uri(file);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint PrivateExtractIcons(string file, int index, int cx, int cy, IntPtr[] icons, uint[]? ids, uint count, uint flags);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);

    /// <summary>Symbol einer .exe oder .ico in hoher Auflösung (nur im UI-Thread aufrufen).</summary>
    public static ImageSource? LoadIcon(string? file, int size = 96)
    {
        if (string.IsNullOrWhiteSpace(file) || !File.Exists(file)) return null;
        var icons = new IntPtr[1];
        try
        {
            if (PrivateExtractIcons(file, 0, size, size, icons, null, 1, 0) == 0 || icons[0] == IntPtr.Zero) return null;
            var src = Imaging.CreateBitmapSourceFromHIcon(icons[0], Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            src.Freeze();
            return src;
        }
        catch { return null; }
        finally { if (icons[0] != IntPtr.Zero) DestroyIcon(icons[0]); }
    }

    // ===================== Store-Spiele =====================

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetApplicationUserModelId(IntPtr process, ref uint length, StringBuilder? id);

    /// <summary>App-ID von Store-/Xbox-Spielen (die lassen sich nicht über die .exe starten).</summary>
    private static string? AumidOf(int pid)
    {
        var h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            uint len = 0;
            if (GetApplicationUserModelId(h, ref len, null) != 122 || len == 0 || len > 512) return null; // 122 = Puffer zu klein
            var sb = new StringBuilder((int)len);
            return GetApplicationUserModelId(h, ref len, sb) == 0 ? sb.ToString() : null;
        }
        catch { return null; }
        finally { Native.CloseHandle(h); }
    }
}
