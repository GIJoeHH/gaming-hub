using GamingHub.Core;
using Microsoft.Win32;

namespace GamingHub.Services;

/// <summary>Speichert Screenshots nach Spiel sortiert und sammelt alle Bilder (Hub, Steam, Xbox Game Bar) für die Galerie.</summary>
public static class ScreenshotService
{
    public static readonly string[] KeyChoices = { "Strg+F12", "Alt+F12", "F12", "Druck" };

    public static (uint Mod, uint Vk) KeyOf(string choice) => choice switch
    {
        "F12" => (0u, 0x7Bu),
        "Strg+F12" => (Native.MOD_CONTROL, 0x7Bu),
        "Alt+F12" => (0x1u /* MOD_ALT */, 0x7Bu),
        "Druck" => (0u, 0x2Cu),
        _ => (Native.MOD_CONTROL, 0x7Bu), // Strg+F12 (Standard)
    };

    public static string DefaultFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Gaming Hub");

    public static string FolderOf(Settings s) =>
        !string.IsNullOrWhiteSpace(s.ScreenshotFolder) && Path.IsPathFullyQualified(s.ScreenshotFolder) ? s.ScreenshotFolder : DefaultFolder;

    /// <summary>Foto machen und speichern. Gibt den Dateipfad zurück.</summary>
    public static async Task<string> TakeAsync(string game, Settings s)
    {
        var bmp = await ScreenCapture.CaptureForegroundMonitorAsync();
        var dir = Path.Combine(FolderOf(s), ScreenshotNaming.SafeFolderName(game));
        var name = ScreenshotNaming.FileName(game, DateTime.Now, s.ScreenshotJpg ? "jpg" : "png", n => File.Exists(Path.Combine(dir, n)));
        var file = Path.Combine(dir, name);
        await Task.Run(() => ScreenCapture.Save(bmp, file, s.ScreenshotJpg));
        return file;
    }

    /// <summary>Alle Bilder, neueste zuerst (höchstens 3000). Im Hintergrund aufrufen.</summary>
    public static List<Shot> Collect(Settings s, IReadOnlyDictionary<string, string> steamNames, string? steamPath)
    {
        var shots = new List<Shot>();

        // 1. Eigene Screenshots: Unterordner = Spiel
        var root = FolderOf(s);
        if (Directory.Exists(root))
        {
            foreach (var dir in SafeDirs(root))
            {
                var game = Path.GetFileName(dir);
                foreach (var (f, t) in SafeFiles(dir))
                    shots.Add(new Shot(f, game, t, "Hub"));
            }
        }

        if (s.ScreenshotOtherSources)
        {
            // 2. Xbox Game Bar (Win + Alt + Druck)
            foreach (var dir in GameBarFolders())
            {
                foreach (var (f, t) in SafeFiles(dir))
                {
                    var (game, time) = ScreenshotNaming.ParseGameBarName(Path.GetFileName(f));
                    shots.Add(new Shot(f, game, time ?? t, "Game Bar"));
                }
            }

            // 3. Steam (F12 im Spiel): userdata\<Konto>\760\remote\<AppId>\screenshots
            if (steamPath != null)
            {
                var userdata = Path.Combine(steamPath, "userdata");
                foreach (var account in SafeDirs(userdata))
                {
                    var remote = Path.Combine(account, "760", "remote");
                    foreach (var appDir in SafeDirs(remote))
                    {
                        var appId = Path.GetFileName(appDir);
                        var game = steamNames.TryGetValue(appId, out var n) ? n : $"Steam-Spiel {appId}";
                        foreach (var (f, t) in SafeFiles(Path.Combine(appDir, "screenshots")))
                            shots.Add(new Shot(f, game, t, "Steam"));
                    }
                }
            }
        }

        return shots.OrderByDescending(x => x.Time).Take(3000).ToList();
    }

    private static IEnumerable<string> GameBarFolders()
    {
        var list = new List<string>();
        // Eigener Speicherort, falls in den Windows-Einstellungen geändert
        if (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureFolder", null) is string custom
            && Directory.Exists(custom))
            list.Add(custom);
        var def = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Captures");
        if (Directory.Exists(def)) list.Add(def);
        return list.Distinct(StringComparer.OrdinalIgnoreCase);
    }

    private static IEnumerable<string> SafeDirs(string dir)
    {
        try { return Directory.Exists(dir) ? Directory.GetDirectories(dir) : Array.Empty<string>(); }
        catch { return Array.Empty<string>(); }
    }

    private static IEnumerable<(string File, DateTime Time)> SafeFiles(string dir)
    {
        try
        {
            if (!Directory.Exists(dir)) return Array.Empty<(string, DateTime)>();
            // FileInfo bringt die Zeit gleich aus der Ordnerliste mit (schnell auch bei tausenden Bildern)
            return new DirectoryInfo(dir).EnumerateFiles()
                .Where(f => ScreenshotNaming.IsImage(f.Name))
                .Select(f => (f.FullName, f.LastWriteTime))
                .ToList();
        }
        catch { return Array.Empty<(string, DateTime)>(); }
    }
}
