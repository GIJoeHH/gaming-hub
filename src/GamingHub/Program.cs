using GamingHub.Service;

namespace GamingHub;

/// <summary>
/// Einstieg. Dieselbe .exe hat drei Rollen:
///   (ohne Argument)  Gaming Hub für den Spieler, ohne Admin-Rechte
///   --service        Hintergrunddienst mit Systemrechten (startet Windows automatisch)
///   --install / --uninstall   einmalige Einrichtung, wird mit Admin-Abfrage gestartet
/// </summary>
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Contains("--service"))
        {
            ServiceHost.Run();
            return 0;
        }
        if (args.Contains("--install")) return Installer.Install();
        if (args.Contains("--uninstall")) return Installer.Uninstall();

        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }
}
