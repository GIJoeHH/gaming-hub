namespace GamingHub.Core;

/// <summary>
/// Regeln: Was ist ein Spiel? Welche Prozesse dürfen nie beendet werden?
/// </summary>
public static class GameRules
{
    /// <summary>Ordner, in denen Spiele typischerweise installiert sind.</summary>
    private static readonly string[] GamePathHints =
    {
        @"\steamapps\common\", @"\epic games\", @"\riot games\", @"\battle.net\", @"\blizzard",
        @"\ea games\", @"\electronic arts\", @"\ubisoft\", @"\xboxgames\", @"\gog galaxy\games\",
        @"\games\", @"\rockstar games\", @"\minecraft"
    };

    /// <summary>Bekannte Spiel-Prozesse (ohne .exe, klein geschrieben).</summary>
    private static readonly HashSet<string> KnownGames = new(StringComparer.OrdinalIgnoreCase)
    {
        "fortniteclient-win64-shipping", "valorant-win64-shipping", "cs2", "csgo", "rocketleague",
        "minecraft.windows", "javaw", "robloxplayerbeta", "league of legends", "r5apex", "r5apex_dx12",
        "overwatch", "gta5", "gta5_enhanced", "rdr2", "fc25", "fc26", "fc27", "eafc25", "eafc26",
        "cod", "modernwarfare", "blackops6", "destiny2", "dota2", "pubg", "tslgame", "eldenring",
        "cyberpunk2077", "rainbowsix", "rainbowsix_vulkan", "witcher3", "palworld-win64-shipping",
        "marvel-win64-shipping", "deltaforceclient-win64-shipping", "thefinals", "helldivers2"
    };

    /// <summary>Programme, die nie als Spiel gelten (auch im Vollbild nicht).</summary>
    private static readonly HashSet<string> NeverGames = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "gaminghub", "chrome", "msedge", "firefox", "opera", "brave", "vivaldi",
        "vlc", "mpc-hc64", "applicationframehost", "shellexperiencehost", "startmenuexperiencehost",
        "searchhost", "textinputhost", "lockapp", "discord", "spotify", "steam", "steamwebhelper",
        "epicgameslauncher", "riotclientservices", "battle.net", "eadesktop", "obs64", "taskmgr",
        "systemsettings", "devenv", "code", "powerpnt", "winword", "excel", "teams", "ms-teams",
        "presentmon", "dwm", "nvcontainer", "nvidia overlay", "gamebar", "xboxpcapp",
        // Launcher sind keine Spiele
        "riotclientux", "riotclientuxrender", "riot client", "upc", "ubisoftconnect", "ubisoftgamelauncher",
        "ubisoftgamelauncher64", "uplaywebcore", "launcher", "launcherpatcher", "socialclubhelper", "minecraftlauncher",
        "galaxyclient", "galaxyclient helper", "epicwebhelper", "eabackgroundservice", "origin", "playnite.desktopapp"
    };

    /// <summary>System- und Sicherheitsprozesse: werden von Optimize nie beendet.</summary>
    private static readonly HashSet<string> Protected = new(StringComparer.OrdinalIgnoreCase)
    {
        "system", "idle", "registry", "smss", "csrss", "wininit", "winlogon", "services", "lsass",
        "lsaiso", "svchost", "dwm", "explorer", "fontdrvhost", "sihost", "ctfmon", "audiodg",
        "msmpeng", "nissrv", "securityhealthservice", "securityhealthsystray", "mpdefendercoreservice",
        "spoolsv", "taskhostw", "runtimebroker", "conhost", "dllhost", "wudfhost", "memory compression",
        "searchindexer", "shellexperiencehost", "startmenuexperiencehost", "textinputhost",
        "applicationframehost", "systemsettings", "lockapp", "logonui", "userinit", "smartscreen",
        "gaminghub", "presentmon", "nvcontainer", "nvdisplay.container", "atiesrxx", "atieclxx",
        "amdrsserv", "igfxem", "rtkaudiouniversalservice", "wlanext", "vgc", "vgtray",
        "easyanticheat", "easyanticheat_eos", "beservice", "battleye", "faceit", "faceitservice"
    };

    public static bool IsProtected(string processName) => Protected.Contains(Strip(processName));

    public static bool IsNeverGame(string processName) => NeverGames.Contains(Strip(processName));

    /// <summary>
    /// Bewertet, ob ein Vordergrund-Programm ein Spiel ist.
    /// </summary>
    public static bool LooksLikeGame(string processName, string? exePath, bool coversMonitor)
    {
        var name = Strip(processName);
        if (IsNeverGame(name)) return false;
        if (KnownGames.Contains(name)) return true;
        var path = (exePath ?? "").ToLowerInvariant();
        if (GamePathHints.Any(path.Contains)) return true;
        // Vollbild/randlos und nicht aus Windows-Systemordnern -> wahrscheinlich ein Spiel
        if (coversMonitor && !path.Contains(@"\windows\")) return true;
        return false;
    }

    public static string Strip(string name)
    {
        var n = name.Trim();
        return n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? n[..^4] : n;
    }
}
