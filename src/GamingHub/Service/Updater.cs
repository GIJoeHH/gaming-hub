using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace GamingHub.Service;

public sealed record ReleaseInfo(Version Version, string Tag, string DownloadUrl, string? Sha256);

/// <summary>
/// Updates über GitHub-Releases.
///
/// Sicherheit: Installiert wird von der bereits installierten .exe in C:\Programme\GamingHub (nur Admins
/// können sie ändern). Sie lädt die neue Version selbst über HTTPS in einen Admin-Ordner, prüft die
/// SHA-256-Prüfsumme von GitHub und installiert dann. Nichts davon liegt zwischendurch in einem Ordner,
/// in dem ein normaler Benutzer Dateien austauschen könnte.
/// </summary>
public static class Updater
{
    public const string Repo = "GIJoeHH/gaming-hub";
    public static string LatestDownloadUrl => $"https://github.com/{Repo}/releases/latest/download/GamingHub.zip";

    public static Version CurrentVersion
    {
        get
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);
            return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        }
    }

    private static HttpClient NewClient(TimeSpan timeout)
    {
        var http = new HttpClient { Timeout = timeout };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"GamingHub/{CurrentVersion}");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return http;
    }

    /// <summary>Neueste Version auf GitHub, oder null bei Fehler.</summary>
    public static async Task<ReleaseInfo?> CheckAsync()
    {
        using var http = NewClient(TimeSpan.FromSeconds(15));
        var json = await http.GetStringAsync($"https://api.github.com/repos/{Repo}/releases/latest");
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var tag = root.GetProperty("tag_name").GetString() ?? "";
        if (!Version.TryParse(tag.TrimStart('v', 'V'), out var version)) return null;

        foreach (var asset in root.GetProperty("assets").EnumerateArray())
        {
            if (asset.GetProperty("name").GetString() != "GamingHub.zip") continue;
            var url = asset.GetProperty("browser_download_url").GetString();
            string? sha = null;
            if (asset.TryGetProperty("digest", out var d) && d.GetString() is string digest && digest.StartsWith("sha256:"))
                sha = digest["sha256:".Length..].ToLowerInvariant();
            if (url != null && url.StartsWith($"https://github.com/{Repo}/releases/download/"))
                return new ReleaseInfo(new Version(version.Major, version.Minor, Math.Max(0, version.Build)), tag, url, sha);
        }
        return null;
    }

    public static bool IsNewer(ReleaseInfo r) => r.Version > CurrentVersion;

    /// <summary>
    /// Läuft mit Admin-Rechten als „GamingHub.exe --update“ aus dem Programmordner.
    /// </summary>
    public static int ApplyElevated()
    {
        try
        {
            var release = CheckAsync().GetAwaiter().GetResult()
                          ?? throw new InvalidOperationException("Keine Version auf GitHub gefunden.");

            var work = Path.Combine(ServiceInfo.InstallDir, "update");
            if (Directory.Exists(work)) Directory.Delete(work, true);
            Directory.CreateDirectory(work);
            var zip = Path.Combine(work, "GamingHub.zip");

            using (var http = NewClient(TimeSpan.FromMinutes(10)))
            using (var stream = http.GetStreamAsync(release.DownloadUrl).GetAwaiter().GetResult())
            using (var file = File.Create(zip))
                stream.CopyTo(file);

            if (release.Sha256 != null)
            {
                using var f = File.OpenRead(zip);
                var hash = Convert.ToHexString(SHA256.HashData(f)).ToLowerInvariant();
                if (hash != release.Sha256) throw new InvalidOperationException("Prüfsumme stimmt nicht – Download beschädigt. Bitte später erneut versuchen.");
            }

            var extract = Path.Combine(work, "x");
            ZipFile.ExtractToDirectory(zip, extract);
            var source = Directory.Exists(Path.Combine(extract, "GamingHub")) ? Path.Combine(extract, "GamingHub") : extract;

            int code = Installer.InstallFrom(source);
            try { Directory.Delete(work, true); } catch { /* egal */ }
            return code;
        }
        catch (Exception ex)
        {
            PipeServer.Log("Update: " + ex);
            System.Windows.MessageBox.Show("Update fehlgeschlagen:\n" + ex.Message, "Gaming Hub",
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
            return Installer.ExitFailed;
        }
    }
}
