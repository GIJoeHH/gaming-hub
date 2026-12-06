using System.Text.Json;
using System.Text.Json.Serialization;

namespace GamingHub.Service;

/// <summary>Gemeinsame Konstanten für Hub (Client) und Hintergrunddienst (Server).</summary>
public static class ServiceInfo
{
    public const string ServiceName = "GamingHubService";
    public const string DisplayName = "Gaming Hub Sensoren";
    public const string Description = "Liefert CPU-Temperatur und FPS an den Gaming Hub, damit dieser ohne Admin-Rechte laufen kann.";
    public const string PipeName = "GamingHubService";
    public const int ProtocolVersion = 1;

    public static string InstallDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "GamingHub");

    public static string InstalledExe => Path.Combine(InstallDir, "GamingHub.exe");

    public static readonly JsonSerializerOptions Json = new()
    {
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals
    };
}
