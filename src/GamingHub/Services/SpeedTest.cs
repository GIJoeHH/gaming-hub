using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using GamingHub.Service;

namespace GamingHub.Services;

/// <param name="IdlePingMs">Ping ohne Last.</param>
/// <param name="LoadedPingMs">Ping während des Downloads – steigt er stark, wird beim Spielen + Download alles laggy („Bufferbloat“).</param>
public sealed record SpeedResult(double DownMbps, double UpMbps, double? IdlePingMs, double? LoadedPingMs);

/// <summary>
/// Geschwindigkeitstest über den öffentlichen Speedtest von Cloudflare (speed.cloudflare.com).
/// Misst Download, Upload und wie stark der Ping unter Last ansteigt.
/// </summary>
public static class SpeedTest
{
    private const string Base = "https://speed.cloudflare.com";
    private const string PingHost = "1.1.1.1";

    /// <param name="progress">Zwischenstand für die Anzeige (Phase, aktuelle Mbit/s).</param>
    public static async Task<SpeedResult> RunAsync(Action<string, double> progress, CancellationToken ct)
    {
        using var http = new HttpClient(new SocketsHttpHandler { MaxConnectionsPerServer = 8, AutomaticDecompression = DecompressionMethods.None })
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"GamingHub/{Updater.CurrentVersion}");

        progress("Ping", 0);
        var idle = await MedianPing(8, 150, ct);

        // ---- Download: 6 parallele Ströme, 8 Sekunden, dabei Ping messen ----
        long downBytes = 0;
        var loadedPings = new List<double>();
        double down;
        using (var phase = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            var tok = phase.Token;
            var sw = Stopwatch.StartNew();
            var workers = Enumerable.Range(0, 6).Select(_ => Task.Run(async () =>
            {
                var buf = new byte[64 * 1024];
                while (!tok.IsCancellationRequested)
                {
                    using var resp = await http.GetAsync($"{Base}/__down?bytes=25000000", HttpCompletionOption.ResponseHeadersRead, tok);
                    resp.EnsureSuccessStatusCode();
                    await using var s = await resp.Content.ReadAsStreamAsync(tok);
                    int n;
                    while ((n = await s.ReadAsync(buf, tok)) > 0) Interlocked.Add(ref downBytes, n);
                }
            })).ToList();
            var pinger = Task.Run(async () =>
            {
                using var ping = new Ping();
                await Task.Delay(1500, tok);
                while (!tok.IsCancellationRequested)
                {
                    try
                    {
                        var r = await ping.SendPingAsync(PingHost, 1000);
                        if (r.Status == IPStatus.Success) lock (loadedPings) loadedPings.Add(r.RoundtripTime);
                    }
                    catch (PingException) { }
                    await Task.Delay(250, tok);
                }
            });

            try
            {
                down = await Measure(sw, () => Interlocked.Read(ref downBytes), 8, "Download", progress, tok);
            }
            finally
            {
                // Ströme immer beenden und abwarten, bevor HttpClient/CTS freigegeben werden
                phase.Cancel();
                await Settle(workers.Append(pinger));
            }
            ct.ThrowIfCancellationRequested();
            if (Interlocked.Read(ref downBytes) == 0) throw FirstError(workers, "Download");
        }

        // ---- Upload: 4 parallele Ströme, 6 Sekunden ----
        long upBytes = 0;
        double up;
        using (var phase = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            var tok = phase.Token;
            var sw = Stopwatch.StartNew();
            var workers = Enumerable.Range(0, 4).Select(_ => Task.Run(async () =>
            {
                while (!tok.IsCancellationRequested)
                {
                    using var content = new CountingContent(10_000_000, n => Interlocked.Add(ref upBytes, n), tok);
                    using var resp = await http.PostAsync($"{Base}/__up", content, tok);
                    resp.EnsureSuccessStatusCode();
                }
            })).ToList();
            try
            {
                up = await Measure(sw, () => Interlocked.Read(ref upBytes), 6, "Upload", progress, tok);
            }
            finally
            {
                phase.Cancel();
                await Settle(workers);
            }
            ct.ThrowIfCancellationRequested();
            if (workers.All(w => w.IsFaulted && w.Exception?.InnerException is not OperationCanceledException))
                throw FirstError(workers, "Upload");
        }

        double? loaded;
        lock (loadedPings) loaded = loadedPings.Count >= 3 ? Median(loadedPings) : null;
        return new SpeedResult(down, up, idle, loaded);
    }

    /// <summary>Wartet die Dauer ab, meldet laufend die Rate und gibt die Rate nach der Anlaufphase zurück.</summary>
    private static async Task<double> Measure(Stopwatch sw, Func<long> bytes, double seconds, string phase,
        Action<string, double> progress, CancellationToken ct)
    {
        // Die erste Sekunde zählt nicht (TCP läuft erst an)
        long startBytes = 0;
        double startTime = 0;
        bool started = false;
        while (sw.Elapsed.TotalSeconds < seconds)
        {
            await Task.Delay(250, ct);
            double t = sw.Elapsed.TotalSeconds;
            if (!started && t >= 1) { started = true; startBytes = bytes(); startTime = t; }
            if (started && t - startTime > 0.2) progress(phase, (bytes() - startBytes) * 8 / (t - startTime) / 1_000_000);
        }
        double dt = sw.Elapsed.TotalSeconds - startTime;
        return started && dt > 0 ? (bytes() - startBytes) * 8 / dt / 1_000_000 : 0;
    }

    private static Exception FirstError(IEnumerable<Task> workers, string phase)
    {
        var inner = workers.Select(w => w.Exception?.InnerException)
            .FirstOrDefault(e => e != null && e is not OperationCanceledException);
        return new HttpRequestException($"{phase} fehlgeschlagen" + (inner != null ? ": " + inner.Message : "."), inner);
    }

    private static async Task Settle(IEnumerable<Task> tasks)
    {
        try { await Task.WhenAll(tasks); } catch { /* abgebrochene Ströme sind normal */ }
    }

    private static async Task<double?> MedianPing(int count, int gapMs, CancellationToken ct)
    {
        var list = new List<double>();
        using var ping = new Ping();
        for (int i = 0; i < count; i++)
        {
            try
            {
                var r = await ping.SendPingAsync(PingHost, 1000);
                if (r.Status == IPStatus.Success) list.Add(r.RoundtripTime);
            }
            catch (PingException) { }
            await Task.Delay(gapMs, ct);
        }
        return list.Count > 0 ? Median(list) : null;
    }

    private static double Median(List<double> v)
    {
        var s = v.OrderBy(x => x).ToList();
        return s.Count % 2 == 1 ? s[s.Count / 2] : (s[s.Count / 2 - 1] + s[s.Count / 2]) / 2;
    }

    /// <summary>Upload-Daten, die beim Senden mitzählen, wie viel schon raus ist.</summary>
    private sealed class CountingContent : HttpContent
    {
        private static readonly byte[] Chunk = MakeChunk();
        private readonly long _length;
        private readonly Action<int> _sent;
        private readonly CancellationToken _ct;

        public CountingContent(long length, Action<int> sent, CancellationToken ct)
        {
            _length = length;
            _sent = sent;
            _ct = ct;
            Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
        }

        private static byte[] MakeChunk()
        {
            var b = new byte[64 * 1024];
            new Random(42).NextBytes(b); // nicht komprimierbar
            return b;
        }

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            long left = _length;
            while (left > 0)
            {
                int n = (int)Math.Min(Chunk.Length, left);
                await stream.WriteAsync(Chunk.AsMemory(0, n), _ct);
                _sent(n);
                left -= n;
            }
        }

        protected override bool TryComputeLength(out long length)
        {
            length = _length;
            return true;
        }
    }
}
