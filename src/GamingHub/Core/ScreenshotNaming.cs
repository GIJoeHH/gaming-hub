using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace GamingHub.Core;

/// <summary>Ein Bild in der Galerie.</summary>
/// <param name="Source">Hub, Steam oder Game Bar.</param>
public sealed record Shot(string File, string Game, DateTime Time, string Source);

/// <summary>Ordner- und Dateinamen für Screenshots, und Spielnamen aus fremden Dateinamen lesen.</summary>
public static class ScreenshotNaming
{
    private static readonly HashSet<char> Invalid = new(new[] { '<', '>', ':', '"', '/', '\\', '|', '?', '*' });
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    /// <summary>Spielname als gültiger Windows-Ordnername (z. B. "Tom Clancy's: R6" -> "Tom Clancy's R6").</summary>
    public static string SafeFolderName(string? game)
    {
        var sb = new StringBuilder();
        foreach (var c in (game ?? "").Normalize(NormalizationForm.FormC))
        {
            if (char.IsControl(c) || Invalid.Contains(c)) { if (c == ':' || c == '/' || c == '\\' || c == '|') sb.Append(' '); continue; }
            if (c is '®' or '™' or '©') continue;
            sb.Append(c);
        }
        var s = Regex.Replace(sb.ToString(), @"\s+", " ").Trim().TrimEnd('.', ' ');
        if (s.Length > 60) s = s[..60].TrimEnd('.', ' ');
        if (s.Length == 0) s = "Desktop";
        if (Reserved.Contains(s)) s = "_" + s;
        return s;
    }

    /// <summary>z. B. "Fortnite_2026-12-07_18-32-05.png"; bei gleicher Sekunde "_2", "_3" … über exists.</summary>
    public static string FileName(string game, DateTime time, string ext, Func<string, bool>? exists = null)
    {
        var baseName = $"{SafeFolderName(game)}_{time:yyyy-MM-dd_HH-mm-ss}";
        var name = $"{baseName}.{ext}";
        for (int i = 2; exists != null && exists(name) && i < 100; i++) name = $"{baseName}_{i}.{ext}";
        return name;
    }

    private static readonly Regex GameBarIso = new(@"^(?<game>.+?)\s+(?<d>\d{4}-\d{2}-\d{2}) (?<t>\d{2}-\d{2}-\d{2})$", RegexOptions.Compiled);
    private static readonly Regex GameBarUs = new(@"^(?<game>.+?)\s+(?<d>\d{1,2}_\d{1,2}_\d{4}) (?<t>\d{1,2}_\d{2}_\d{2})(?: (?<ap>[AP]M))?$", RegexOptions.Compiled);

    /// <summary>
    /// Xbox-Game-Bar-Dateinamen wie "Fortnite 2026-12-07 18-32-05.png" oder (älter) "Fortnite 12_7_2026 6_32_05 PM.png".
    /// </summary>
    public static (string Game, DateTime? Time) ParseGameBarName(string fileName)
    {
        var stem = StripExtension(fileName);
        var m = GameBarIso.Match(stem);
        if (m.Success)
        {
            DateTime.TryParseExact($"{m.Groups["d"].Value} {m.Groups["t"].Value}", "yyyy-MM-dd HH-mm-ss",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var t);
            return (m.Groups["game"].Value.Trim(), t == default ? null : t);
        }
        m = GameBarUs.Match(stem);
        if (m.Success)
        {
            var s = $"{m.Groups["d"].Value} {m.Groups["t"].Value}" + (m.Groups["ap"].Success ? " " + m.Groups["ap"].Value : "");
            var fmt = m.Groups["ap"].Success ? "M_d_yyyy h_mm_ss tt" : "M_d_yyyy H_mm_ss";
            DateTime.TryParseExact(s, fmt, CultureInfo.InvariantCulture, DateTimeStyles.None, out var t);
            return (m.Groups["game"].Value.Trim(), t == default ? null : t);
        }
        return (stem.Trim(), null);
    }

    public static string StripExtension(string fileName)
    {
        int dot = fileName.LastIndexOf('.');
        return dot > 0 ? fileName[..dot] : fileName;
    }

    public static bool IsImage(string file)
    {
        var f = file.ToLowerInvariant();
        return f.EndsWith(".png") || f.EndsWith(".jpg") || f.EndsWith(".jpeg");
    }
}
