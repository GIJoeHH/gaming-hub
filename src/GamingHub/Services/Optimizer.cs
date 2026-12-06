using System.Diagnostics;
using System.Text.RegularExpressions;
using GamingHub.Core;
using Microsoft.Win32;

namespace GamingHub.Services;

public sealed record KillCandidate(string ProcessName, string Label, bool DefaultOn);

/// <summary>
/// Optimize: Spiel priorisieren, Höchstleistung, Spielmodus, ausgewählte Hintergrund-Apps schließen.
/// Systemprozesse sind über GameRules.IsProtected immer ausgeschlossen.
/// </summary>
public sealed class Optimizer
{
    private const string HighPerformance = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";
    private const string UltimatePerformance = "e9a42b02-d5df-448d-aa00-03f14749eb61";
    private string? _previousPlan;
    private readonly Dictionary<int, ProcessPriorityClass> _boosted = new();
    private static readonly int OwnSession = Process.GetCurrentProcess().SessionId;
    private static readonly string WinDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\') + "\\";

    public bool IsActive => _previousPlan != null || _boosted.Count > 0;

    /// <summary>
    /// Darf dieser Prozess beendet werden? Nur Programme des angemeldeten Benutzers,
    /// nichts aus dem Windows-Ordner, nichts Geschütztes.
    /// </summary>
    public static bool MayClose(Process p)
    {
        try
        {
            if (p.Id == Environment.ProcessId || p.SessionId != OwnSession) return false;
            if (GameRules.IsProtected(p.ProcessName)) return false;
            var path = Native.GetProcessPath(p.Id);
            if (path == null || path.StartsWith(WinDir, StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        }
        catch { return false; }
    }

    /// <summary>Laufende Programme, die man zur Optimize-Liste hinzufügen darf.</summary>
    public static List<string> ClosableProcessNames()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses())
        {
            try { if (MayClose(p)) names.Add(p.ProcessName); }
            catch { /* weg */ }
            finally { p.Dispose(); }
        }
        return names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Vorschlagsliste: bekannte Hintergrund-Apps, die beim Zocken stören können.</summary>
    public static readonly KillCandidate[] Candidates =
    {
        new("OneDrive", "OneDrive (Cloud-Sync)", true),
        new("ms-teams", "Microsoft Teams", true),
        new("Teams", "Microsoft Teams (alt)", true),
        new("Widgets", "Windows-Widgets", true),
        new("PhoneExperienceHost", "Smartphone-Link", true),
        new("Copilot", "Copilot", true),
        new("Skype", "Skype", true),
        new("Dropbox", "Dropbox", true),
        new("GoogleDriveFS", "Google Drive", true),
        new("Creative Cloud", "Adobe Creative Cloud", true),
        new("CCXProcess", "Adobe Hintergrunddienst", true),
        new("AdobeIPCBroker", "Adobe IPC", true),
        new("msedge", "Microsoft Edge", true),
        new("chrome", "Google Chrome", false),
        new("firefox", "Firefox", false),
        new("opera", "Opera / Opera GX", false),
        new("Spotify", "Spotify", false),
        new("Discord", "Discord", false),
        new("EpicGamesLauncher", "Epic Games Launcher", false),
        new("steam", "Steam (nicht bei Steam-Spielen!)", false),
    };

    public static List<string> RunningProcessNames() =>
        Process.GetProcesses().Select(p => { try { return p.ProcessName; } catch { return ""; } finally { p.Dispose(); } })
               .Where(n => n != "").Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Welche der gewünschten Apps laufen gerade (und dürfen beendet werden)?</summary>
    public static List<string> RunningFromList(IEnumerable<string> wanted, GameInfo? game)
    {
        var running = new HashSet<string>(RunningProcessNames(), StringComparer.OrdinalIgnoreCase);
        return wanted.Where(w => running.Contains(w) && !GameRules.IsProtected(w)
                                 && !string.Equals(w, game?.Name, StringComparison.OrdinalIgnoreCase))
                     .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public List<string> Optimize(GameInfo? game, IEnumerable<string> toClose)
    {
        var log = new List<string>();

        // 1) Hintergrund-Apps schließen
        int closed = 0;
        foreach (var name in toClose)
        {
            if (GameRules.IsProtected(name)) continue;
            foreach (var p in Process.GetProcessesByName(name))
            {
                try
                {
                    if (p.Id == game?.Pid || !MayClose(p)) continue;
                    p.Kill();
                    closed++;
                }
                catch { /* Zugriff verweigert oder schon beendet */ }
                finally { p.Dispose(); }
            }
        }
        log.Add($"✔ {closed} Hintergrund-Prozesse beendet");

        // 2) Spiel priorisieren
        if (game != null)
        {
            try
            {
                using var gp = Process.GetProcessById(game.Pid);
                if (!_boosted.ContainsKey(game.Pid)) _boosted[game.Pid] = gp.PriorityClass;
                gp.PriorityClass = ProcessPriorityClass.High;
                log.Add($"✔ {game.Name} läuft mit hoher Priorität");
            }
            catch (Exception ex)
            {
                log.Add($"✖ Priorität nicht änderbar ({ex.Message}) – manche Anti-Cheats verhindern das");
            }
        }
        else log.Add("• Kein Spiel erkannt – Priorität wird gesetzt, sobald du Optimize mit laufendem Spiel drückst");

        // 3) Energieplan Höchstleistung
        var current = ActivePowerPlan();
        if (current != null && current != HighPerformance && current != UltimatePerformance)
        {
            if (PowerCfg($"/setactive {HighPerformance}") || PowerCfg($"/setactive {UltimatePerformance}"))
            {
                _previousPlan ??= current;
                log.Add("✔ Energieplan „Höchstleistung“ aktiv");
            }
            else log.Add("• Energieplan „Höchstleistung“ auf diesem PC nicht verfügbar");
        }
        else if (current != null) log.Add("✔ Energieplan war schon auf Höchstleistung");

        // 4) Windows-Spielmodus
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\GameBar");
            key.SetValue("AutoGameModeEnabled", 1, RegistryValueKind.DWord);
            key.SetValue("AllowAutoGameMode", 1, RegistryValueKind.DWord);
            log.Add("✔ Windows-Spielmodus an");
        }
        catch { log.Add("• Spielmodus konnte nicht gesetzt werden"); }

        return log;
    }

    public List<string> Restore()
    {
        var log = new List<string>();
        foreach (var (pid, original) in _boosted)
        {
            try
            {
                using var gp = Process.GetProcessById(pid);
                gp.PriorityClass = original;
                log.Add($"✔ {gp.ProcessName}: Priorität zurückgesetzt");
            }
            catch { /* Spiel läuft nicht mehr */ }
        }
        _boosted.Clear();
        if (_previousPlan != null)
        {
            log.Add(PowerCfg($"/setactive {_previousPlan}") ? "✔ Vorheriger Energieplan wiederhergestellt" : "✖ Energieplan nicht zurückgesetzt");
            _previousPlan = null;
        }
        if (log.Count == 0) log.Add("Nichts zurückzusetzen");
        log.Add("Beendete Programme startest du bei Bedarf einfach neu.");
        return log;
    }

    private static string? ActivePowerPlan()
    {
        var output = Run("powercfg", "/getactivescheme");
        var m = Regex.Match(output ?? "", "[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}");
        return m.Success ? m.Value.ToLowerInvariant() : null;
    }

    private static bool PowerCfg(string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("powercfg", args) { UseShellExecute = false, CreateNoWindow = true });
            p?.WaitForExit(5000);
            return p?.ExitCode == 0;
        }
        catch { return false; }
    }

    private static string? Run(string file, string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(file, args)
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true });
            var o = p?.StandardOutput.ReadToEnd();
            p?.WaitForExit(5000);
            return o;
        }
        catch { return null; }
    }
}
