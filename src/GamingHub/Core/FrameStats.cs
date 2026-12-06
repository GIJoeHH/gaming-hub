namespace GamingHub.Core;

/// <summary>
/// Sammelt Frame-Zeiten (ms) und berechnet FPS, 1%-Low und Verlauf.
/// Gibt es mehrere Swapchains (z. B. Overlay + Spiel), zählt die mit den meisten Frames.
/// Threadsicher: PresentMon schreibt aus einem Hintergrund-Thread.
/// </summary>
public sealed class FrameStats
{
    private readonly object _lock = new();
    private readonly Dictionary<string, List<(double t, double ms)>> _chains = new();
    private readonly double _windowSeconds;

    public FrameStats(double windowSeconds = 10) => _windowSeconds = windowSeconds;

    /// <param name="nowSeconds">Monotone Zeit in Sekunden (Empfangszeitpunkt).</param>
    public void Add(string swapChain, double frameMs, double nowSeconds)
    {
        if (double.IsNaN(frameMs) || frameMs <= 0 || frameMs > 5000) return;
        lock (_lock)
        {
            if (!_chains.TryGetValue(swapChain, out var list))
                _chains[swapChain] = list = new List<(double, double)>();
            list.Add((nowSeconds, frameMs));
            Prune(nowSeconds);
        }
    }

    public void Clear()
    {
        lock (_lock) _chains.Clear();
    }

    private void Prune(double now)
    {
        double limit = now - _windowSeconds;
        foreach (var key in _chains.Keys.ToList())
        {
            var l = _chains[key];
            int idx = l.FindIndex(x => x.t >= limit);
            if (idx < 0) _chains.Remove(key);
            else if (idx > 0) l.RemoveRange(0, idx);
        }
    }

    public FrameSnapshot Snapshot(double nowSeconds, int historyCount = 180)
    {
        lock (_lock)
        {
            Prune(nowSeconds);
            if (_chains.Count == 0) return FrameSnapshot.Empty;

            var main = _chains.Values.OrderByDescending(l => l.Count).First();
            var lastSecond = main.Where(x => x.t >= nowSeconds - 1.0).Select(x => x.ms).ToList();
            if (lastSecond.Count == 0) return FrameSnapshot.Empty with { History = Tail(main, historyCount) };

            double fps = 1000.0 / lastSecond.Average();

            var all = main.Select(x => x.ms).OrderByDescending(x => x).ToList();
            int n = Math.Max(1, (int)Math.Ceiling(all.Count * 0.01));
            double low1 = 1000.0 / all.Take(n).Average();

            return new FrameSnapshot(fps, low1, lastSecond.Average(), Tail(main, historyCount));
        }
    }

    private static double[] Tail(List<(double t, double ms)> l, int count) =>
        l.Skip(Math.Max(0, l.Count - count)).Select(x => x.ms).ToArray();
}

public sealed record FrameSnapshot(double Fps, double OnePercentLow, double AvgFrameMs, double[] History)
{
    public static readonly FrameSnapshot Empty = new(0, 0, 0, Array.Empty<double>());
    public bool HasData => Fps > 0;
}
