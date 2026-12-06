using System.Diagnostics;
using Microsoft.Win32;

namespace GamingHub.Service;

/// <summary>
/// Einmalige Installation (mit Eltern-Passwort):
///  1. Programm nach C:\Program Files\GamingHub kopieren (dort kann nur ein Admin etwas ändern –
///     wichtig, weil der Dienst mit Systemrechten läuft)
///  2. Dienst „Gaming Hub Sensoren“ einrichten und starten
///  3. Verknüpfungen auf dem Desktop und im Startmenü für alle Benutzer
/// </summary>
internal static class Installer
{
    public const int ExitOk = 0, ExitFailed = 1;

    private static string Sc(string args)
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "sc.exe"), args)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        using var p = Process.Start(psi)!;
        var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit(15000);
        return output;
    }

    private static bool ServiceExists() => Sc($"query {ServiceInfo.ServiceName}").Contains("SERVICE_NAME", StringComparison.OrdinalIgnoreCase);

    private static void StopService()
    {
        if (!ServiceExists()) return;
        Sc($"stop {ServiceInfo.ServiceName}");
        // Warten, bis der Dienst wirklich steht (sonst ist die .exe noch gesperrt)
        for (int i = 0; i < 30; i++)
        {
            if (Sc($"query {ServiceInfo.ServiceName}").Contains("STOPPED")) return;
            Thread.Sleep(500);
        }
    }

    public static int Install()
    {
        var sourceExe = Environment.ProcessPath;
        if (sourceExe == null) return ExitFailed;
        return InstallFrom(Path.GetDirectoryName(sourceExe)!);
    }

    /// <summary>Installiert bzw. aktualisiert aus einem Ordner, der GamingHub.exe und Tools\ enthält.</summary>
    public static int InstallFrom(string sourceDir)
    {
        try
        {
            var sourceExe = Path.Combine(sourceDir, "GamingHub.exe");
            if (!File.Exists(sourceExe)) throw new FileNotFoundException("GamingHub.exe fehlt", sourceExe);
            var target = ServiceInfo.InstallDir;

            StopService();
            TryDelete(Path.Combine(target, "GamingHub.old.exe")); // Rest vom letzten Update

            if (!string.Equals(Path.GetFullPath(sourceDir).TrimEnd('\\'), Path.GetFullPath(target).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            {
                Directory.CreateDirectory(Path.Combine(target, "Tools"));
                ReplaceFile(sourceExe, ServiceInfo.InstalledExe);
                var pm = Path.Combine(sourceDir, "Tools", "PresentMon.exe");
                if (File.Exists(pm)) ReplaceFile(pm, Path.Combine(target, "Tools", "PresentMon.exe"));
                var readme = Path.Combine(sourceDir, "LIESMICH.txt");
                if (File.Exists(readme)) File.Copy(readme, Path.Combine(target, "LIESMICH.txt"), true);
            }

            var bin = $"\\\"{ServiceInfo.InstalledExe}\\\" --service";
            if (ServiceExists())
                Sc($"config {ServiceInfo.ServiceName} binPath= \"{bin}\" start= auto");
            else
                Sc($"create {ServiceInfo.ServiceName} binPath= \"{bin}\" start= auto obj= LocalSystem DisplayName= \"{ServiceInfo.DisplayName}\"");
            Sc($"description {ServiceInfo.ServiceName} \"{ServiceInfo.Description}\"");

            // Die .exe entpackt beim Start ein paar DLLs. Für den Dienst in einen Ordner, den nur Admins
            // ändern dürfen – nicht ins allgemeine Temp-Verzeichnis.
            var extractDir = Path.Combine(target, "runtime");
            Directory.CreateDirectory(extractDir);
            using (var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{ServiceInfo.ServiceName}", writable: true))
                key?.SetValue("Environment", new[] { "DOTNET_BUNDLE_EXTRACT_BASE_DIR=" + extractDir }, RegistryValueKind.MultiString);
            Sc($"failure {ServiceInfo.ServiceName} reset= 86400 actions= restart/5000/restart/10000/none/0");
            Sc($"start {ServiceInfo.ServiceName}");

            CreateShortcuts();

            if (!ServiceExists()) throw new InvalidOperationException("Der Dienst wurde nicht angelegt.");
            return ExitOk;
        }
        catch (Exception ex)
        {
            PipeServer.Log("Installation: " + ex);
            System.Windows.MessageBox.Show("Installation fehlgeschlagen:\n" + ex.Message, "Gaming Hub",
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
            return ExitFailed;
        }
    }

    public static int Uninstall()
    {
        try
        {
            StopService();
            if (ServiceExists()) Sc($"delete {ServiceInfo.ServiceName}");
            foreach (var lnk in ShortcutPaths()) if (File.Exists(lnk)) File.Delete(lnk);

            // Programmordner nach dem Beenden löschen (die laufende .exe kann sich nicht selbst löschen)
            var dir = ServiceInfo.InstallDir;
            if (Directory.Exists(dir))
                Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                    // bis zu 60 s wiederholen, bis auch der geöffnete Hub geschlossen ist
                    $"/c for /l %i in (1,1,30) do (timeout /t 2 /nobreak >nul & rmdir /s /q \"{dir}\" 2>nul & if not exist \"{dir}\" exit)")
                { UseShellExecute = false, CreateNoWindow = true });
            return ExitOk;
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show("Entfernen fehlgeschlagen:\n" + ex.Message, "Gaming Hub");
            return ExitFailed;
        }
    }

    public static bool IsServiceInstalled()
    {
        try { return ServiceExists(); }
        catch { return false; }
    }

    /// <summary>
    /// Kopiert eine Datei. Ist das Ziel gesperrt, weil die .exe gerade läuft (z. B. der geöffnete Hub),
    /// wird sie umbenannt – das erlaubt Windows auch bei laufenden Programmen – und die neue daneben gelegt.
    /// </summary>
    private static void ReplaceFile(string from, string to)
    {
        for (int i = 0; ; i++)
        {
            try { File.Copy(from, to, true); return; }
            catch (IOException) when (i < 6) { Thread.Sleep(500); }
            catch (IOException) when (File.Exists(to))
            {
                var old = Path.Combine(Path.GetDirectoryName(to)!, Path.GetFileNameWithoutExtension(to) + ".old" + Path.GetExtension(to));
                TryDelete(old);
                File.Move(to, old);
                File.Copy(from, to, true);
                return;
            }
        }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch { /* noch in Benutzung – beim nächsten Mal */ }
    }

    private static IEnumerable<string> ShortcutPaths()
    {
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), "Gaming Hub.lnk");
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "Gaming Hub.lnk");
    }

    private static void CreateShortcuts()
    {
        var shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType == null) return;
        dynamic shell = Activator.CreateInstance(shellType)!;
        foreach (var path in ShortcutPaths())
        {
            try
            {
                dynamic lnk = shell.CreateShortcut(path);
                lnk.TargetPath = ServiceInfo.InstalledExe;
                lnk.WorkingDirectory = ServiceInfo.InstallDir;
                lnk.IconLocation = ServiceInfo.InstalledExe + ",0";
                lnk.Description = "Gaming Hub";
                lnk.Save();
            }
            catch (Exception ex) { PipeServer.Log("Verknüpfung: " + ex.Message); }
        }
    }
}
