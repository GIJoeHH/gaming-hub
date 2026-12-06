using System.Diagnostics;
using GamingHub.Core;

namespace GamingHub.Services;

public sealed record GameInfo(int Pid, string Name, string? Path, string Title);

public sealed record ProcessChoice(int Pid, string Display)
{
    public override string ToString() => Display;
}

/// <summary>
/// Erkennt das laufende Spiel: Vordergrundfenster, das im Vollbild läuft oder
/// aus einem Spiele-Ordner stammt. Alternativ manuell gewählt.
/// </summary>
public sealed class GameDetector
{
    private GameInfo? _current;
    private int? _manualPid;
    private readonly int _ownPid = Environment.ProcessId;

    public GameInfo? Current => _current;
    public bool IsManual => _manualPid.HasValue;

    public void SetManual(int? pid)
    {
        _manualPid = pid;
        if (pid == null) _current = null;
    }

    /// <summary>Gibt true zurück, wenn sich das Spiel geändert hat.</summary>
    public bool Poll()
    {
        var before = _current?.Pid;

        if (_manualPid is int mp)
        {
            _current = IsAlive(mp) ? Describe(mp) ?? _current : null;
            if (_current == null) _manualPid = null;
            return before != _current?.Pid;
        }

        // Bisheriges Spiel beendet?
        if (_current != null && !IsAlive(_current.Pid)) _current = null;

        var hwnd = Native.GetForegroundWindow();
        if (hwnd != IntPtr.Zero && hwnd != Native.GetShellWindow() && hwnd != Native.GetDesktopWindow())
        {
            Native.GetWindowThreadProcessId(hwnd, out uint upid);
            int pid = (int)upid;
            if (pid != 0 && pid != _ownPid && pid != _current?.Pid)
            {
                var info = Describe(pid);
                if (info != null && GameRules.LooksLikeGame(info.Name, info.Path, CoversMonitor(hwnd)))
                    _current = info;
            }
        }
        return before != _current?.Pid;
    }

    private static bool CoversMonitor(IntPtr hwnd)
    {
        // Maximierte Programme oder Fenster mit Titelleiste sind kein Spiel-Vollbild
        if (Native.IsZoomed(hwnd)) return false;
        if ((Native.GetWindowLong(hwnd, Native.GWL_STYLE) & Native.WS_CAPTION) == Native.WS_CAPTION) return false;
        if (!Native.GetWindowRect(hwnd, out var r)) return false;
        var mon = Native.MonitorFromWindow(hwnd, Native.MONITOR_DEFAULTTONEAREST);
        var mi = new Native.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.MONITORINFO>() };
        if (!Native.GetMonitorInfo(mon, ref mi)) return false;
        var m = mi.rcMonitor;
        return r.Left <= m.Left && r.Top <= m.Top && r.Right >= m.Right && r.Bottom >= m.Bottom;
    }

    private static bool IsAlive(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch { return false; }
    }

    private static GameInfo? Describe(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            string title = "";
            try { title = p.MainWindowTitle; } catch { /* geschützt */ }
            return new GameInfo(pid, p.ProcessName, Native.GetProcessPath(pid), title);
        }
        catch { return null; }
    }

    /// <summary>Alle Programme mit sichtbarem Fenster – für die manuelle Auswahl.</summary>
    public static List<ProcessChoice> WindowedProcesses()
    {
        var list = new List<ProcessChoice>();
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (p.Id == Environment.ProcessId || p.MainWindowHandle == IntPtr.Zero) continue;
                if (GameRules.IsProtected(p.ProcessName)) continue;
                var title = string.IsNullOrWhiteSpace(p.MainWindowTitle) ? "" : $" – {Shorten(p.MainWindowTitle)}";
                list.Add(new ProcessChoice(p.Id, p.ProcessName + title));
            }
            catch { /* Zugriff verweigert */ }
            finally { p.Dispose(); }
        }
        return list.OrderBy(x => x.Display, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string Shorten(string s) => s.Length > 40 ? s[..40] + "…" : s;
}
