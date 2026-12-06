using System.Diagnostics;
using System.Management;
using System.Security.Principal;
using GamingHub.Core;
using Microsoft.Win32;

namespace GamingHub.Services;

/// <summary>
/// Setzt die Windows-Akzentfarbe und zeigt sie auf Start und Taskleiste
/// (dieselbe Einstellung wie Einstellungen › Personalisierung › Farben).
///
/// Wichtig: Der Hub läuft als Admin. Bestätigt ein Elternteil die Admin-Abfrage mit dem eigenen Konto,
/// wäre „HKEY_CURRENT_USER“ das Profil der Eltern. Deshalb schreiben wir in das Profil des Benutzers,
/// dem die Taskleiste (explorer.exe) gehört.
/// </summary>
public static class TaskbarColor
{
    public sealed record Result(bool Ok, string Message);

    public static Result Apply(string hex)
    {
        var (r, g, b) = AccentMath.ParseHex(hex);
        var palette = AccentMath.BuildPalette(r, g, b);
        int baseAbgr = AccentMath.ToAbgr(r, g, b);
        var dark = AccentMath.Mix((r, g, b), (0, 0, 0), 0.25);
        int darkAbgr = AccentMath.ToAbgr(dark.Item1, dark.Item2, dark.Item3);
        int argb = unchecked((int)(0xC4000000u | (uint)r << 16 | (uint)g << 8 | b));

        var (root, userName, isOther) = TaskbarUserRoot();
        using (root)
        {
            using (var accent = root.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent"))
            {
                accent.SetValue("AccentPalette", palette, RegistryValueKind.Binary);
                accent.SetValue("AccentColorMenu", baseAbgr, RegistryValueKind.DWord);
                accent.SetValue("StartColorMenu", darkAbgr, RegistryValueKind.DWord);
            }
            using (var dwm = root.CreateSubKey(@"Software\Microsoft\Windows\DWM"))
            {
                dwm.SetValue("AccentColor", baseAbgr, RegistryValueKind.DWord);
                dwm.SetValue("ColorizationColor", argb, RegistryValueKind.DWord);
                dwm.SetValue("ColorizationAfterglow", argb, RegistryValueKind.DWord);
                dwm.SetValue("ColorPrevalence", 1, RegistryValueKind.DWord);
            }
            using (var personalize = root.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
            {
                // „Akzentfarbe auf Start und Taskleiste“ gibt es nur im dunklen Windows-Modus
                personalize.SetValue("SystemUsesLightTheme", 0, RegistryValueKind.DWord);
                personalize.SetValue("ColorPrevalence", 1, RegistryValueKind.DWord);
            }
            using (var desktop = root.CreateSubKey(@"Control Panel\Desktop"))
            {
                // Farbe nicht mehr automatisch aus dem Hintergrundbild ableiten
                desktop.SetValue("AutoColorization", "0", RegistryValueKind.String);
            }
        }

        Broadcast("ImmersiveColorSet");
        Broadcast("WindowsThemeElement");

        var who = isOther ? $" (für das Konto „{userName}“)" : "";
        return new Result(true, $"Farbe gespeichert{who}. Taskleiste noch alt? Dann „Taskleiste neu laden“ klicken.");
    }

    /// <summary>
    /// Startet die Taskleiste neu, damit Windows die Farbe übernimmt. Windows startet explorer.exe
    /// danach automatisch im richtigen Benutzerkonto neu (offene Explorer-Ordner gehen dabei zu).
    /// </summary>
    public static async Task<bool> RestartTaskbarAsync()
    {
        int session = Process.GetCurrentProcess().SessionId;
        IntPtr userToken = IntPtr.Zero; // Konto des Taskleisten-Besitzers, für den Notfall-Neustart
        foreach (var p in Process.GetProcessesByName("explorer"))
        {
            try
            {
                if (p.SessionId != session) continue;
                if (userToken == IntPtr.Zero &&
                    Native.OpenProcessToken(p.Handle, Native.TOKEN_DUPLICATE | Native.TOKEN_QUERY | Native.TOKEN_ASSIGN_PRIMARY, out var t))
                {
                    Native.DuplicateTokenEx(t, Native.MAXIMUM_ALLOWED, IntPtr.Zero, Native.SecurityImpersonation, Native.TokenPrimary, out userToken);
                    Native.CloseHandle(t);
                }
                p.Kill();
            }
            catch { /* egal */ }
            finally { p.Dispose(); }
        }

        try
        {
            // Normalerweise startet Windows die Taskleiste selbst wieder
            if (await WaitForExplorer(session, 8)) return true;

            // Ohne Admin-Rechte läuft der Hub schon im Konto des Benutzers – einfach starten
            if (!new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))
            {
                Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
                { UseShellExecute = true });
                return await WaitForExplorer(session, 8);
            }

            // Sonst selbst starten – im Konto des Benutzers, nicht als Admin
            if (userToken != IntPtr.Zero)
            {
                var si = new Native.STARTUPINFO { cb = System.Runtime.InteropServices.Marshal.SizeOf<Native.STARTUPINFO>(), lpDesktop = @"winsta0\default" };
                var exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                if (Native.CreateProcessWithTokenW(userToken, Native.LOGON_WITH_PROFILE, exe, null, 0, IntPtr.Zero, null, ref si, out var pi))
                {
                    Native.CloseHandle(pi.hProcess);
                    Native.CloseHandle(pi.hThread);
                    return await WaitForExplorer(session, 8);
                }
            }
            return false;
        }
        finally
        {
            if (userToken != IntPtr.Zero) Native.CloseHandle(userToken);
        }
    }

    private static async Task<bool> WaitForExplorer(int session, int halfSeconds)
    {
        for (int i = 0; i < halfSeconds; i++)
        {
            await Task.Delay(500);
            var all = Process.GetProcessesByName("explorer");
            bool back = all.Any(p => p.SessionId == session);
            foreach (var p in all) p.Dispose();
            if (back) return true;
        }
        return false;
    }

    /// <summary>
    /// Ist Windows aktiviert? Ohne Aktivierung sperrt Windows die Farb-Einstellungen.
    /// null = unbekannt.
    /// </summary>
    public static bool? IsWindowsActivated()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT LicenseStatus FROM SoftwareLicensingProduct WHERE PartialProductKey IS NOT NULL " +
                "AND ApplicationID='55c92734-d682-4d71-983e-d6ec3f16059f'");
            bool any = false;
            foreach (var o in searcher.Get())
            {
                any = true;
                if (Convert.ToInt32(o["LicenseStatus"]) == 1) return true;
            }
            return any ? false : null;
        }
        catch { return null; }
    }

    /// <summary>Registry-Profil des Benutzers, dem die Taskleiste gehört.</summary>
    private static (RegistryKey root, string userName, bool isOther) TaskbarUserRoot()
    {
        var me = WindowsIdentity.GetCurrent();
        int session = Process.GetCurrentProcess().SessionId;
        foreach (var p in Process.GetProcessesByName("explorer"))
        {
            try
            {
                if (p.SessionId != session) continue;
                if (!Native.OpenProcessToken(p.Handle, Native.TOKEN_QUERY | Native.TOKEN_DUPLICATE, out var token)) continue;
                try
                {
                    using var owner = new WindowsIdentity(token);
                    if (owner.User == null || owner.User == me.User) break;
                    var hive = Registry.Users.OpenSubKey(owner.User.Value, writable: true);
                    if (hive != null) return (hive, owner.Name, true);
                }
                finally { Native.CloseHandle(token); }
            }
            catch { /* nächsten versuchen */ }
            finally { p.Dispose(); }
        }
        return (Registry.CurrentUser.OpenSubKey("", writable: true) ?? Registry.CurrentUser, me.Name, false);
    }

    private static void Broadcast(string what) =>
        Native.SendMessageTimeout(Native.HWND_BROADCAST, Native.WM_SETTINGCHANGE, IntPtr.Zero, what,
            Native.SMTO_ABORTIFHUNG, 1000, out _);
}
