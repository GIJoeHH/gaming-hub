namespace GamingHub.Core;

/// <summary>
/// Gleitendes Fenster der letzten Ping-Messungen: Durchschnitt, Jitter, Paketverlust.
/// null = Paket verloren.
/// </summary>
public sealed class PingStats
{
    private readonly Queue<double?> _samples = new();
    private readonly int _capacity;
    private readonly object _lock = new();

    public PingStats(int capacity = 30) => _capacity = capacity;

    public void Add(double? rttMs)
    {
        lock (_lock)
        {
            _samples.Enqueue(rttMs);
            while (_samples.Count > _capacity) _samples.Dequeue();
        }
    }

    public void Clear()
    {
        lock (_lock) _samples.Clear();
    }

    /// <summary>Wie viele der letzten Messungen in Folge verloren gingen.</summary>
    public int ConsecutiveLosses
    {
        get
        {
            lock (_lock)
            {
                int n = 0;
                foreach (var s in _samples.Reverse())
                {
                    if (s.HasValue) break;
                    n++;
                }
                return n;
            }
        }
    }

    public PingSnapshot Snapshot()
    {
        lock (_lock)
        {
            if (_samples.Count == 0) return PingSnapshot.Empty;
            var ok = _samples.Where(s => s.HasValue).Select(s => s!.Value).ToList();
            double loss = 100.0 * (_samples.Count - ok.Count) / _samples.Count;
            if (ok.Count == 0) return new PingSnapshot(null, 0, loss, null, _samples.Count);

            // Jitter = mittlere Abweichung aufeinanderfolgender Messungen (wie RFC 3550, vereinfacht)
            double jitter = 0;
            if (ok.Count > 1)
            {
                double sum = 0;
                for (int i = 1; i < ok.Count; i++) sum += Math.Abs(ok[i] - ok[i - 1]);
                jitter = sum / (ok.Count - 1);
            }
            var last = _samples.Last();
            return new PingSnapshot(ok.Average(), jitter, loss, last, _samples.Count);
        }
    }
}

public sealed record PingSnapshot(double? AvgMs, double JitterMs, double LossPercent, double? LastMs, int Count = 0)
{
    public static readonly PingSnapshot Empty = new(null, 0, 0, null);
}
