using System.Diagnostics;
using GamingHub.Core;

namespace GamingHub.Services;

/// <summary>
/// Startet PresentMon (Intel, Open Source) für den Spielprozess und wertet die Frame-Zeiten aus.
/// PresentMon nutzt Windows-Ereignisse (ETW) – es greift nicht ins Spiel ein, Anti-Cheat bleibt ruhig.
/// </summary>
public sealed class FpsService : IDisposable
{
    private readonly string SessionName;
    private readonly FrameStats _stats = new(10);
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private Process? _proc;
    private int? _pid;
    private readonly object _lock = new();

    public string? Error { get; private set; }

    public FpsService(string sessionName = "GamingHub") => SessionName = sessionName;

    public static string ToolPath => Path.Combine(AppContext.BaseDirectory, "Tools", "PresentMon.exe");
    public static bool ToolAvailable => File.Exists(ToolPath);

    public FrameSnapshot Snapshot() => _stats.Snapshot(_clock.Elapsed.TotalSeconds);

    public void Track(int? pid)
    {
        lock (_lock)
        {
            if (pid == _pid && _proc is { HasExited: false }) return;
            StopProcess();
            _stats.Clear();
            _pid = pid;
            Error = null;
            if (pid == null) return;
            if (!ToolAvailable)
            {
                Error = "PresentMon.exe fehlt im Ordner Tools";
                return;
            }

            var psi = new ProcessStartInfo(ToolPath)
            {
                Arguments = $"--process_id {pid} --output_stdout --no_console_stats --stop_existing_session " +
                            $"--session_name {SessionName} --terminate_on_proc_exit",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            try
            {
                var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
                var parser = new PresentMonParser();
                proc.OutputDataReceived += (_, e) =>
                {
                    if (parser.TryParse(e.Data, out var chain, out var ms))
                        _stats.Add(chain, ms, _clock.Elapsed.TotalSeconds);
                };
                proc.ErrorDataReceived += (_, e) =>
                {
                    if (!string.IsNullOrWhiteSpace(e.Data) && e.Data.Contains("error", StringComparison.OrdinalIgnoreCase))
                        Error = e.Data.Trim();
                };
                proc.Start();
                proc.BeginOutputReadLine();
                proc.BeginErrorReadLine();
                _proc = proc;
            }
            catch (Exception ex)
            {
                Error = "FPS-Messung konnte nicht starten: " + ex.Message;
            }
        }
    }

    private void StopProcess()
    {
        if (_proc == null) return;
        try { if (!_proc.HasExited) _proc.Kill(); } catch { /* schon weg */ }
        _proc.Dispose();
        _proc = null;
        // ETW-Sitzung sicher beenden, falls PresentMon hart beendet wurde
        try
        {
            using var stop = Process.Start(new ProcessStartInfo(ToolPath, $"--terminate_existing_session --session_name {SessionName}")
            { UseShellExecute = false, CreateNoWindow = true });
            stop?.WaitForExit(2000);
        }
        catch { /* nicht kritisch */ }
    }

    public void Dispose()
    {
        lock (_lock) StopProcess();
    }
}
