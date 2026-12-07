using System.Management;
using GamingHub.Core;

namespace GamingHub.Services;

public sealed record DriveStatus(string Name, string Label, long FreeBytes, long TotalBytes)
{
    /// <summary>Unter 10 % oder unter 20 GB frei.</summary>
    public bool IsLow => TotalBytes > 0 && (FreeBytes < TotalBytes / 10 || FreeBytes < 20L * 1024 * 1024 * 1024);
}

/// <summary>Laufwerke und Spielgrößen.</summary>
public static class StorageCheck
{
    public static List<DriveStatus> Drives()
    {
        var list = new List<DriveStatus>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (d.DriveType != DriveType.Fixed || !d.IsReady || d.TotalSize <= 0) continue;
                list.Add(new DriveStatus(d.Name.TrimEnd('\\'), d.VolumeLabel, d.AvailableFreeSpace, d.TotalSize));
            }
            catch { /* Laufwerk nicht lesbar */ }
        }
        return list;
    }

    /// <summary>Größe jedes Spiels (Steam: aus dem Manifest, sonst Ordner zählen – höchstens 20 s insgesamt).</summary>
    public static List<(LibraryEntry Entry, long Bytes)> GameSizes(IEnumerable<LibraryEntry> entries)
    {
        var result = new List<(LibraryEntry, long)>();
        var deadline = DateTime.UtcNow.AddSeconds(20);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in entries)
        {
            if (e.SizeBytes is long known) { result.Add((e, known)); continue; }
            var dir = e.InstallDir;
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir) || !seen.Add(dir)) continue;
            if (dir.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase)) continue; // Store-Ordner sind gesperrt
            if (IsTooBroad(dir)) continue; // z. B. Spiel direkt in D:\ oder auf dem Desktop – dann nicht den ganzen Ordner zählen
            if (DateTime.UtcNow > deadline) continue;
            result.Add((e, DirSize(dir, deadline)));
        }
        return result;
    }

    private static bool IsTooBroad(string dir)
    {
        var full = Path.GetFullPath(dir).TrimEnd('\\');
        if (Path.GetPathRoot(full)?.TrimEnd('\\').Equals(full, StringComparison.OrdinalIgnoreCase) == true) return true;
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\');
        if (full.Equals(profile, StringComparison.OrdinalIgnoreCase)) return true;
        foreach (var sf in new[] { Environment.SpecialFolder.Desktop, Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
            if (full.Equals(Environment.GetFolderPath(sf).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return true;
        if (full.EndsWith(@"\Downloads", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static long DirSize(string dir, DateTime deadline)
    {
        long sum = 0;
        try
        {
            var opts = new System.IO.EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", opts))
            {
                sum += f.Length;
                if (DateTime.UtcNow > deadline) break;
            }
        }
        catch { /* teilweise gezählt */ }
        return sum;
    }

    public static string Format(long bytes)
    {
        double gb = bytes / 1024d / 1024 / 1024;
        if (gb >= 1000) return $"{gb / 1024:0.0} TB";
        if (gb >= 10) return $"{gb:0} GB";
        if (gb >= 1) return $"{gb:0.0} GB";
        return $"{bytes / 1024d / 1024:0} MB";
    }
}

public sealed record GpuDriver(string Name, string Version, DateTime? Date, string Vendor)
{
    public int? AgeDays => Date is DateTime d ? (int)(DateTime.Now - d).TotalDays : null;
    public bool IsOld => AgeDays > 120;

    public string DownloadUrl => Vendor switch
    {
        "NVIDIA" => "https://www.nvidia.com/de-de/software/nvidia-app/",
        "AMD" => "https://www.amd.com/de/support/download/drivers.html",
        _ => "https://www.intel.de/content/www/de/de/support/detect.html",
    };
}

/// <summary>Grafiktreiber-Alter über WMI (Win32_VideoController).</summary>
public static class DriverCheck
{
    public static GpuDriver? Read()
    {
        var all = new List<GpuDriver>();
        using var searcher = new ManagementObjectSearcher("SELECT Name, DriverVersion, DriverDate FROM Win32_VideoController");
        using var results = searcher.Get();
        foreach (ManagementObject mo in results)
        {
            using (mo)
            {
                var name = mo["Name"] as string ?? "";
                var vendor = name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) ? "NVIDIA"
                    : name.Contains("AMD", StringComparison.OrdinalIgnoreCase) || name.Contains("Radeon", StringComparison.OrdinalIgnoreCase) ? "AMD"
                    : name.Contains("Intel", StringComparison.OrdinalIgnoreCase) ? "Intel" : null;
                if (vendor == null) continue; // virtuelle Adapter (Parsec, Remote Desktop …)
                DateTime? date = null;
                if (mo["DriverDate"] is string ds && ds.Length >= 8)
                {
                    try { date = ManagementDateTimeConverter.ToDateTime(ds); } catch { /* Format unbekannt */ }
                }
                all.Add(new GpuDriver(name, mo["DriverVersion"] as string ?? "?", date, vendor));
            }
        }
        // Die „richtige“ Grafikkarte zuerst: NVIDIA/AMD vor Intel (Laptop/Onboard)
        return all.OrderBy(d => d.Vendor == "Intel" ? 1 : 0).FirstOrDefault();
    }
}
