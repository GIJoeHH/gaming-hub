using System.Text.Json;

namespace GamingHub.Services;

/// <summary>Einstellungen, gespeichert unter %AppData%\GamingHub\settings.json.</summary>
public sealed class Settings
{
    public string AccentHex { get; set; } = "#1E90FF";
    public bool RgbEffect { get; set; } = true;
    public bool OverlayEnabled { get; set; } = false;
    public int OverlayCorner { get; set; } = 0; // 0 oben links, 1 oben rechts, 2 unten links, 3 unten rechts
    public double CpuTempLimit { get; set; } = 90;
    public double GpuTempLimit { get; set; } = 85;
    public string PingFallbackHost { get; set; } = "1.1.1.1";
    public List<string>? KillList { get; set; }
    public List<string> CustomKillCandidates { get; set; } = new();

    // Screenshots
    public string ScreenshotKey { get; set; } = "Strg+F12";
    public bool ScreenshotJpg { get; set; } = true;
    public string? ScreenshotFolder { get; set; }
    public bool ScreenshotOtherSources { get; set; } = true;
    public bool ScreenshotSound { get; set; } = true;

    private static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GamingHub");
    private static string FilePath => Path.Combine(Dir, "settings.json");

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
        }
        catch { /* kaputte Datei -> Standardwerte */ }
        return new Settings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { /* nicht kritisch */ }
    }
}
