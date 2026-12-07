using System.Text;
using System.Text.Json;

namespace GamingHub.Core;

/// <summary>Ein Spiel in der Bibliothek.</summary>
/// <param name="Id">Eindeutig, z. B. "steam:730", "epic:Fortnite", "exe:c:\games\foo.exe".</param>
/// <param name="Source">Steam, Epic, GOG, Riot, Ubisoft, Xbox, Eigenes, Erkannt.</param>
/// <param name="InstallDir">Ordner des Spiels (für Spielzeit-Zuordnung), oder null.</param>
/// <param name="Launch">URL (steam://…) oder Pfad zur .exe.</param>
/// <param name="LaunchArgs">Argumente, nur bei .exe.</param>
/// <param name="IconPath">.exe oder .ico für das Symbol, wenn kein Cover da ist.</param>
public sealed record LibraryEntry(string Id, string Name, string Source, string? InstallDir, string Launch,
    string? LaunchArgs = null, string? IconPath = null, string? SteamAppId = null, long? SizeBytes = null);

/// <summary>Einfacher Leser für Valves KeyValues-Format (libraryfolders.vdf, appmanifest_*.acf).</summary>
public sealed class VdfNode
{
    public Dictionary<string, string> Values { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, VdfNode> Children { get; } = new(StringComparer.OrdinalIgnoreCase);

    public string? Get(string key) => Values.TryGetValue(key, out var v) ? v : null;
    public VdfNode? Child(string key) => Children.TryGetValue(key, out var c) ? c : null;

    public static VdfNode Parse(string text)
    {
        int i = 0;
        var root = new VdfNode();
        ParseInto(root, text, ref i, 0);
        return root;
    }

    private static void ParseInto(VdfNode node, string s, ref int i, int depth)
    {
        if (depth > 32) throw new FormatException("VDF zu tief verschachtelt");
        while (true)
        {
            var key = NextToken(s, ref i);
            if (key == null || key == "}") return;
            if (key == "{") continue; // unerwartet – überspringen
            var next = NextToken(s, ref i);
            if (next == null) return;
            if (next == "{")
            {
                var child = new VdfNode();
                ParseInto(child, s, ref i, depth + 1);
                node.Children[key] = child;
            }
            else if (next == "}")
            {
                return;
            }
            else
            {
                node.Values[key] = next;
            }
        }
    }

    /// <summary>Nächstes Wort: "text in Anführungszeichen", { oder }. Kommentare (//) werden übersprungen.</summary>
    private static string? NextToken(string s, ref int i)
    {
        while (i < s.Length)
        {
            char c = s[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (c == '/' && i + 1 < s.Length && s[i + 1] == '/')
            {
                while (i < s.Length && s[i] != '\n') i++;
                continue;
            }
            if (c == '{' || c == '}') { i++; return c.ToString(); }
            if (c == '"')
            {
                i++;
                var sb = new StringBuilder();
                while (i < s.Length && s[i] != '"')
                {
                    if (s[i] == '\\' && i + 1 < s.Length)
                    {
                        char e = s[i + 1];
                        sb.Append(e switch { 'n' => '\n', 't' => '\t', _ => e });
                        i += 2;
                        continue;
                    }
                    sb.Append(s[i++]);
                }
                i++; // schließendes "
                return sb.ToString();
            }
            // Wort ohne Anführungszeichen
            int start = i;
            while (i < s.Length && !char.IsWhiteSpace(s[i]) && s[i] != '{' && s[i] != '}' && s[i] != '"') i++;
            return s[start..i];
        }
        return null;
    }
}

public sealed record SteamApp(string AppId, string Name, string InstallDir, bool FullyInstalled, long SizeOnDisk = 0);

public static class SteamParser
{
    /// <summary>Alle Steam-Bibliotheksordner aus steamapps/libraryfolders.vdf (neues und altes Format).</summary>
    public static List<string> LibraryPaths(string vdfText)
    {
        var list = new List<string>();
        var root = VdfNode.Parse(vdfText);
        var lf = root.Child("libraryfolders") ?? root.Child("LibraryFolders");
        if (lf == null) return list;
        foreach (var (key, child) in lf.Children)
            if (int.TryParse(key, out _) && child.Get("path") is string p && p.Length > 0) list.Add(p);
        foreach (var (key, value) in lf.Values)
            if (int.TryParse(key, out _) && value.Length > 0) list.Add(value); // altes Format: "1" "D:\\SteamLibrary"
        return list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static SteamApp? ParseAppManifest(string acfText)
    {
        var state = VdfNode.Parse(acfText).Child("AppState");
        if (state == null) return null;
        var id = state.Get("appid");
        var name = state.Get("name");
        var dir = state.Get("installdir");
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(dir)) return null;
        int.TryParse(state.Get("StateFlags"), out int flags);
        long.TryParse(state.Get("SizeOnDisk"), out long size);
        return new SteamApp(id, name, dir, (flags & 4) != 0, size);
    }

    private static readonly HashSet<string> ToolIds = new() { "228980", "1070560", "1391110", "1628350", "1493710", "2180100", "250820", "1826330" };
    private static readonly string[] ToolWords =
        { "redistributable", "steam linux runtime", "proton", "steamvr", "dedicated server", " sdk", "soundtrack", "wallpaper engine" };

    /// <summary>Werkzeuge und Laufzeitumgebungen, die keine Spiele sind.</summary>
    public static bool IsTool(string appId, string name)
    {
        if (ToolIds.Contains(appId)) return true;
        var n = " " + name.ToLowerInvariant();
        return ToolWords.Any(n.Contains);
    }
}

public sealed record EpicGame(string AppName, string DisplayName, string InstallLocation, string? LaunchExecutable, string LaunchUri);

public static class EpicParser
{
    /// <summary>Liest eine Epic-Manifest-Datei (*.item). null, wenn kein (fertig installiertes) Spiel.</summary>
    public static EpicGame? Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        string? S(string k) => r.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        if (r.TryGetProperty("bIsIncompleteInstall", out var inc) && inc.ValueKind == JsonValueKind.True) return null;
        if (r.TryGetProperty("AppCategories", out var cats) && cats.ValueKind == JsonValueKind.Array)
        {
            var list = cats.EnumerateArray().Select(c => c.GetString() ?? "").ToList();
            if (list.Count > 0 && !list.Contains("games", StringComparer.OrdinalIgnoreCase)) return null; // z. B. Unreal Engine
        }
        var app = S("AppName");
        var main = S("MainGameAppName");
        if (!string.IsNullOrEmpty(main) && !string.Equals(main, app, StringComparison.OrdinalIgnoreCase)) return null; // Zusatzinhalt
        var name = S("DisplayName");
        var loc = S("InstallLocation");
        if (string.IsNullOrWhiteSpace(app) || string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(loc)) return null;

        var ns = S("CatalogNamespace") ?? "";
        var item = S("CatalogItemId") ?? "";
        string uri = ns.Length > 0 && item.Length > 0
            ? $"com.epicgames.launcher://apps/{Uri.EscapeDataString(ns)}%3A{Uri.EscapeDataString(item)}%3A{Uri.EscapeDataString(app)}?action=launch&silent=true"
            : $"com.epicgames.launcher://apps/{Uri.EscapeDataString(app)}?action=launch&silent=true";
        return new EpicGame(app, name, loc, S("LaunchExecutable"), uri);
    }
}

public sealed record RiotProduct(string ClientExe, string Product, string Patchline);

public static class RiotParser
{
    /// <summary>
    /// Aus dem Deinstallations-Befehl des Riot Clients, z. B.
    /// "C:\Riot Games\Riot Client\RiotClientServices.exe" --uninstall-product=valorant --uninstall-patchline=live
    /// </summary>
    public static RiotProduct? ParseUninstall(string? cmd)
    {
        if (string.IsNullOrWhiteSpace(cmd)) return null;
        int exeEnd = cmd.IndexOf("RiotClientServices.exe", StringComparison.OrdinalIgnoreCase);
        if (exeEnd < 0) return null;
        string exe = cmd[..(exeEnd + "RiotClientServices.exe".Length)].Trim().TrimStart('"');
        string? Arg(string name)
        {
            int k = cmd.IndexOf(name + "=", StringComparison.OrdinalIgnoreCase);
            if (k < 0) return null;
            int s = k + name.Length + 1;
            int e = s;
            while (e < cmd.Length && !char.IsWhiteSpace(cmd[e]) && cmd[e] != '"') e++;
            var v = cmd[s..e];
            return v.All(ch => char.IsLetterOrDigit(ch) || ch == '_' || ch == '-' || ch == '.') && v.Length > 0 ? v : null;
        }
        var product = Arg("--uninstall-product");
        if (product == null) return null;
        return new RiotProduct(exe, product, Arg("--uninstall-patchline") ?? "live");
    }
}

public static class GameMatcher
{
    /// <summary>Welches Bibliotheks-Spiel gehört zu dieser .exe? Längster passender Installationsordner gewinnt.</summary>
    public static LibraryEntry? Find(IEnumerable<LibraryEntry> entries, string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return null;
        var exe = Norm(exePath);
        LibraryEntry? best = null;
        int bestLen = 0;
        foreach (var e in entries)
        {
            if (string.Equals(Norm(e.Launch), exe, StringComparison.OrdinalIgnoreCase)) return e;
            if (string.IsNullOrWhiteSpace(e.InstallDir)) continue;
            var dir = Norm(e.InstallDir).TrimEnd('\\') + "\\";
            if (dir.Length < 4) continue; // nie ganze Laufwerke wie "C:\"
            if (exe.StartsWith(dir, StringComparison.OrdinalIgnoreCase) && dir.Length > bestLen)
            {
                best = e;
                bestLen = dir.Length;
            }
        }
        return best;
    }

    public static string Norm(string path) => path.Trim().Trim('"').Replace('/', '\\');
}

public sealed class GameStats
{
    public double TotalSeconds { get; set; }
    public DateTime? LastPlayed { get; set; }
    /// <summary>Sekunden pro Tag ("yyyy-MM-dd"), nur die letzten Wochen.</summary>
    public Dictionary<string, double> Days { get; set; } = new();
}

/// <summary>Spielzeit-Buch: wie lange welches Spiel gespielt wurde (gesamt und pro Tag).</summary>
public sealed class PlayTimeBook
{
    public Dictionary<string, GameStats> Games { get; set; } = new();

    public void Add(string id, double seconds, DateTime now)
    {
        if (seconds <= 0 || seconds > 600) return; // Ausreißer ignorieren (der Aufrufer begrenzt zusätzlich)
        if (!Games.TryGetValue(id, out var g)) Games[id] = g = new GameStats();
        g.TotalSeconds += seconds;
        g.LastPlayed = now;
        var day = now.ToString("yyyy-MM-dd");
        g.Days[day] = g.Days.GetValueOrDefault(day) + seconds;
    }

    public double Seconds(string id) => Games.TryGetValue(id, out var g) ? g.TotalSeconds : 0;
    public DateTime? LastPlayed(string id) => Games.TryGetValue(id, out var g) ? g.LastPlayed : null;

    public double DaySeconds(DateTime day)
    {
        var key = day.ToString("yyyy-MM-dd");
        return Games.Values.Sum(g => g.Days.GetValueOrDefault(key));
    }

    /// <summary>Spielzeit seit Montag dieser Woche.</summary>
    public double WeekSeconds(DateTime now)
    {
        int sinceMonday = ((int)now.DayOfWeek + 6) % 7;
        double sum = 0;
        for (int d = 0; d <= sinceMonday; d++) sum += DaySeconds(now.Date.AddDays(-d));
        return sum;
    }

    /// <summary>Tageswerte älter als die angegebene Anzahl Tage löschen.</summary>
    public void Prune(DateTime now, int keepDays = 35)
    {
        var limit = now.Date.AddDays(-keepDays).ToString("yyyy-MM-dd");
        foreach (var g in Games.Values)
            foreach (var k in g.Days.Keys.Where(k => string.CompareOrdinal(k, limit) < 0).ToList())
                g.Days.Remove(k);
    }

    public static string Format(double seconds)
    {
        var m = (int)(seconds / 60);
        if (m < 1) return seconds > 0 ? "< 1 Min" : "–";
        if (m < 60) return $"{m} Min";
        return m % 60 == 0 ? $"{m / 60} Std" : $"{m / 60} Std {m % 60} Min";
    }
}
