using System.Windows;
using System.Windows.Threading;

namespace GamingHub;

public partial class App : Application
{
    private Mutex? _single;

    protected override void OnStartup(StartupEventArgs e)
    {
        // Nur eine Instanz gleichzeitig
        _single = new Mutex(false, "GamingHub_SingleInstance");
        bool first;
        try { first = _single.WaitOne(TimeSpan.FromSeconds(4)); }
        catch (AbandonedMutexException) { first = true; }
        if (!first)
        {
            MessageBox.Show("Gaming Hub läuft schon.", "Gaming Hub", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        base.OnStartup(e);
        try
        {
            new MainWindow().Show();
        }
        catch (Exception ex)
        {
            Log(ex);
            MessageBox.Show("Gaming Hub konnte nicht starten:\n" + ex.Message +
                            "\n\nDetails stehen in %AppData%\\GamingHub\\fehler.log", "Gaming Hub", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
            return;
        }
        DispatcherUnhandledException += OnUnhandled;
    }

    private static void Log(Exception ex)
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GamingHub");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "fehler.log"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {ex}\n\n");
        }
        catch { /* egal */ }
    }

    private static void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log(e.Exception);
        MessageBox.Show("Ein Fehler ist aufgetreten:\n" + e.Exception.Message +
                        "\n\nDetails stehen in %AppData%\\GamingHub\\fehler.log", "Gaming Hub", MessageBoxButton.OK, MessageBoxImage.Warning);
        e.Handled = true;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _single?.ReleaseMutex(); } catch { /* nicht gehalten */ }
        _single?.Dispose();
        base.OnExit(e);
    }
}
