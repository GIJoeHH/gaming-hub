using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using GamingHub.Services;

namespace GamingHub.Service;

/// <summary>
/// Läuft im Dienst (Systemkonto). Beantwortet über eine lokale Named Pipe genau vier Fragen:
///   "hello"      -> Protokollversion
///   "hw"         -> Sensorwerte (JSON)
///   "fps &lt;pid&gt;" -> Frame-Werte für diesen Prozess (JSON), 0 = Messung beenden
///   "net"        -> Datenverkehr der Programme (JSON), nur solange gefragt wird
/// Mehr kann man den Dienst nicht fragen – er führt keine Befehle aus und startet nichts außer PresentMon.
/// </summary>
internal sealed class PipeServer : IDisposable
{
    private readonly CancellationTokenSource _cts = new();
    private readonly HardwareService _hw = new();
    private readonly FpsService _fps = new("GamingHubSvc");
    private readonly NetUsageMonitor _net = new();
    private long _lastRequestTicks = DateTime.UtcNow.Ticks;
    private long _lastNetTicks;
    private int _trackedPid;   // was PresentMon gerade misst
    private int _wantedPid;    // was der Hub zuletzt wollte

    private bool ClientActive => DateTime.UtcNow.Ticks - Interlocked.Read(ref _lastRequestTicks) < TimeSpan.FromSeconds(10).Ticks;

    public void Start()
    {
        // Sensoren nur lesen, solange der Hub fragt – sonst schläft der Dienst
        _hw.ShouldRead = () => ClientActive;
        _hw.Start();

        for (int i = 0; i < 3; i++) Task.Run(AcceptLoop);
        Task.Run(TrackLoop);
        Task.Run(NetLoop);
    }

    private static PipeSecurity Security()
    {
        var sec = new PipeSecurity();
        sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        // Lesen + Schreiben. Achtung: Der Client öffnet mit GENERIC_READ|GENERIC_WRITE – Windows verlangt dafür
        // das komplette ReadWrite-Recht. Engere Rechte führen zu „Zugriff verweigert“ (Fehler in 1.1.0/1.1.1).
        sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
            PipeAccessRights.ReadWrite, AccessControlType.Allow));
        // Kein Zugriff übers Netzwerk
        sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        return sec;
    }

    private async Task AcceptLoop()
    {
        while (!_cts.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = NamedPipeServerStreamAcl.Create(ServiceInfo.PipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 4096, 65536, Security());
                await pipe.WaitForConnectionAsync(_cts.Token);
                var conn = pipe;
                pipe = null;
                _ = Task.Run(() => Serve(conn));
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                Log("Pipe: " + ex.Message);
                await Task.Delay(1000);
            }
            finally { pipe?.Dispose(); }
        }
    }

    private async Task Serve(NamedPipeServerStream pipe)
    {
        using (pipe)
        using (var reader = new StreamReader(pipe, new UTF8Encoding(false)))
        using (var writer = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true })
        {
            try
            {
                while (!_cts.IsCancellationRequested && pipe.IsConnected)
                {
                    var line = await ReadShortLine(reader, 64, _cts.Token);
                    if (line == null) break; // Ende oder zu lang
                    Interlocked.Exchange(ref _lastRequestTicks, DateTime.UtcNow.Ticks);
                    await writer.WriteLineAsync(Answer(line.Trim()));
                }
            }
            catch { /* Hub geschlossen */ }
        }
    }

    private string Answer(string cmd)
    {
        if (cmd == "hello") return $"ok {ServiceInfo.ProtocolVersion}";
        if (cmd == "hw") return JsonSerializer.Serialize(_hw.Current, ServiceInfo.Json);
        if (cmd.StartsWith("fps ") && int.TryParse(cmd.AsSpan(4), out int pid) && pid >= 0)
        {
            Volatile.Write(ref _wantedPid, pid); // TrackLoop setzt das der Reihe nach um
            var snap = _fps.Snapshot();
            return JsonSerializer.Serialize(new FpsReply(snap.Fps, snap.OnePercentLow, snap.AvgFrameMs, snap.History, _fps.Error), ServiceInfo.Json);
        }
        if (cmd == "net")
        {
            Interlocked.Exchange(ref _lastNetTicks, DateTime.UtcNow.Ticks);
            return JsonSerializer.Serialize(_net.Current, ServiceInfo.Json);
        }
        return "error";
    }

    /// <summary>Datenverkehr messen – nur solange der Hub die Netzwerk-Seite offen hat.</summary>
    private async Task NetLoop()
    {
        while (!_cts.IsCancellationRequested)
        {
            try { await Task.Delay(1000, _cts.Token); } catch (OperationCanceledException) { break; }
            if (DateTime.UtcNow.Ticks - Interlocked.Read(ref _lastNetTicks) > TimeSpan.FromSeconds(5).Ticks)
            {
                _net.Reset();
                continue;
            }
            try { _net.Sample(); }
            catch (Exception ex) { Log("Netz: " + ex.Message); }
        }
    }

    /// <summary>
    /// Setzt Mess-Wünsche nacheinander um (keine Überholungen) und stoppt PresentMon,
    /// wenn der Hub geschlossen wurde.
    /// </summary>
    private async Task TrackLoop()
    {
        while (!_cts.IsCancellationRequested)
        {
            try { await Task.Delay(500, _cts.Token); } catch (OperationCanceledException) { break; }
            int want = ClientActive ? Volatile.Read(ref _wantedPid) : 0;
            if (want == _trackedPid) continue;
            _trackedPid = want;
            try { _fps.Track(want == 0 ? null : want); }
            catch (Exception ex) { Log("PresentMon: " + ex.Message); }
        }
    }

    /// <summary>Liest eine Zeile, aber höchstens maxChars Zeichen (Schutz vor Speicher-Überlauf).</summary>
    private static async Task<string?> ReadShortLine(StreamReader reader, int maxChars, CancellationToken ct)
    {
        var sb = new StringBuilder();
        var buf = new char[1];
        while (true)
        {
            int n = await reader.ReadAsync(buf.AsMemory(), ct);
            if (n == 0) return null;
            char c = buf[0];
            if (c == '\n') return sb.ToString().TrimEnd('\r');
            if (sb.Length >= maxChars) return null;
            sb.Append(c);
        }
    }

    public static void Log(string text)
    {
        try
        {
            // Im Programmordner (nur Admins dürfen dort schreiben) – nicht in einem für alle beschreibbaren Ordner
            var file = Path.Combine(AppContext.BaseDirectory, "dienst.log");
            if (File.Exists(file) && new FileInfo(file).Length > 1_000_000) File.Delete(file);
            File.AppendAllText(file, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {text}\n");
        }
        catch { /* egal */ }
    }

    public void Dispose()
    {
        _cts.Cancel();
        _fps.Dispose();
        _hw.Dispose();
    }
}

public sealed record FpsReply(double Fps, double OnePercentLow, double AvgFrameMs, double[] History, string? Error);
