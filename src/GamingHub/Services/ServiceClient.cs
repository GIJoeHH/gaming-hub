using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using GamingHub.Core;
using GamingHub.Service;

namespace GamingHub.Services;

/// <summary>
/// Fragt im Hintergrund jede Sekunde den Gaming-Hub-Dienst nach Sensor- und FPS-Werten.
/// Läuft der Dienst nicht, ist Connected = false und der Hub misst selbst.
/// </summary>
public sealed class ServiceClient : IDisposable
{
    private readonly CancellationTokenSource _cts = new();
    private volatile int _pid;
    private volatile HardwareSnapshot? _hw;
    private volatile FpsReply? _fps;
    private volatile bool _connected;
    private volatile NetReply? _net;
    private volatile bool _netUnsupported;

    public bool Connected => _connected;

    /// <summary>Warum zuletzt keine Verbindung zustande kam (für Einstellungen › System).</summary>
    public string? LastError { get; private set; }
    public HardwareSnapshot? Hardware => _connected ? _hw : null;
    public FpsReply? Frames => _connected ? _fps : null;

    public void Track(int? pid) => _pid = pid ?? 0;

    /// <summary>Nur wenn true, fragt der Hub den Dienst nach dem Datenverkehr der Programme.</summary>
    public bool WantNet
    {
        get => _wantNet;
        set { _wantNet = value; if (!value) _net = null; }
    }
    private volatile bool _wantNet;
    public NetReply? Net => _connected ? _net : null;
    /// <summary>Alter Dienst (vor 1.3) kennt "net" noch nicht.</summary>
    public bool NetUnsupported => _netUnsupported;

    public void Start() => Task.Run(Loop);

    private async Task Loop()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeClientStream(".", ServiceInfo.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous,
                    System.Security.Principal.TokenImpersonationLevel.Identification);
                await pipe.ConnectAsync(500, _cts.Token);
                using var reader = new StreamReader(pipe, new UTF8Encoding(false));
                using var writer = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true };

                await writer.WriteLineAsync("hello");
                var hello = await reader.ReadLineAsync(_cts.Token);
                if (hello == null || !hello.StartsWith("ok ")) throw new IOException("Falscher Dienst");
                _connected = true;
                _netUnsupported = false; // nach Dienst-Update neu probieren
                LastError = null;

                while (!_cts.IsCancellationRequested && pipe.IsConnected)
                {
                    // Antwortet der Dienst nicht binnen 3 s, gilt er als weg
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
                    timeout.CancelAfter(3000);
                    await writer.WriteLineAsync("hw".AsMemory(), timeout.Token);
                    var hwLine = await reader.ReadLineAsync(timeout.Token);
                    await writer.WriteLineAsync($"fps {_pid}".AsMemory(), timeout.Token);
                    var fpsLine = await reader.ReadLineAsync(timeout.Token);
                    if (hwLine == null || fpsLine == null) break;

                    _hw = JsonSerializer.Deserialize<HardwareSnapshot>(hwLine, ServiceInfo.Json);
                    _fps = JsonSerializer.Deserialize<FpsReply>(fpsLine, ServiceInfo.Json);

                    if (WantNet && !_netUnsupported)
                    {
                        await writer.WriteLineAsync("net".AsMemory(), timeout.Token);
                        var netLine = await reader.ReadLineAsync(timeout.Token);
                        if (netLine == null) break;
                        if (netLine == "error") _netUnsupported = true;
                        else _net = JsonSerializer.Deserialize<NetReply>(netLine, ServiceInfo.Json);
                    }
                    await Task.Delay(1000, _cts.Token);
                }
            }
            catch (OperationCanceledException) when (_cts.IsCancellationRequested) { break; }
            catch (UnauthorizedAccessException) { LastError = "Zugriff verweigert"; }
            catch (TimeoutException) { LastError = "Dienst nicht erreichbar (läuft er?)"; }
            catch (Exception ex) { LastError = ex.GetType().Name + ": " + ex.Message; }

            _connected = false;
            try { await Task.Delay(3000, _cts.Token); } catch (OperationCanceledException) { break; }
        }
    }

    public static FrameSnapshot ToSnapshot(FpsReply r) => new(r.Fps, r.OnePercentLow, r.AvgFrameMs, r.History ?? Array.Empty<double>());

    public void Dispose() => _cts.Cancel();
}
