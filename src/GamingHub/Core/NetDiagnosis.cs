namespace GamingHub.Core;

public enum NetLevel { Unknown, Good, Warn, Bad }

public sealed record NetVerdict(NetLevel Level, string Title, string Detail);

/// <summary>
/// „Woher kommt der Lag?“ – vergleicht Ping zum Router (Heimnetz) mit Ping ins Internet.
/// Ist schon der Router langsam, liegt es am WLAN/Kabel zu Hause; sonst am Anbieter oder Server.
/// </summary>
public static class NetDiagnosis
{
    public static NetLevel RateRouter(PingSnapshot r, bool wifi)
    {
        if (r.Count is > 0 and < 5) return NetLevel.Unknown; // zu wenige Messungen
        if (r.AvgMs is not double avg) return NetLevel.Unknown;
        // WLAN ist von Natur aus etwas langsamer als Kabel (Kabel: meist unter 2 ms)
        double badAvg = wifi ? 30 : 10, warnAvg = wifi ? 10 : 4;
        double badJit = wifi ? 15 : 5, warnJit = wifi ? 6 : 2;
        // Einzelne verlorene Pings sind normal (Router drosseln Ping-Antworten) -> erst ab mehreren Verlusten
        if (avg > badAvg || r.JitterMs > badJit || r.LossPercent >= 10) return NetLevel.Bad;
        if (avg > warnAvg || r.JitterMs > warnJit || r.LossPercent >= 5) return NetLevel.Warn;
        return NetLevel.Good;
    }

    public static NetLevel RateInternet(PingSnapshot i)
    {
        if (i.Count is > 0 and < 5) return NetLevel.Unknown;
        if (i.AvgMs is not double avg) return i.LossPercent >= 50 ? NetLevel.Bad : NetLevel.Unknown;
        if (avg > 120 || i.JitterMs > 30 || i.LossPercent >= 6) return NetLevel.Bad;
        if (avg > 70 || i.JitterMs > 15 || i.LossPercent >= 3) return NetLevel.Warn;
        return NetLevel.Good;
    }

    /// <param name="downloadMbps">Aktueller Gesamt-Download, um „etwas lädt gerade“ zu erkennen.</param>
    public static NetVerdict Evaluate(PingSnapshot router, PingSnapshot internet, bool wifi, double downloadMbps = 0)
    {
        var r = RateRouter(router, wifi);
        var i = RateInternet(internet);
        string busy = downloadMbps >= 20
            ? $" Gerade laufen {downloadMbps:0} Mbit/s Download – ein Update oder Download kann den Ping hochtreiben (siehe Datenverkehr)."
            : "";

        if (r == NetLevel.Unknown && i == NetLevel.Unknown)
            return new NetVerdict(NetLevel.Unknown, "Messung läuft …", "Router und Internet werden angepingt.");

        if (r == NetLevel.Bad)
            return new NetVerdict(NetLevel.Bad, "Problem im Heimnetz",
                (wifi
                    ? "Schon die Verbindung zum Router ist langsam oder verliert Pakete. Näher an den Router, 5-GHz-WLAN nutzen – am besten ein LAN-Kabel."
                    : "Schon die Verbindung zum Router hakt. Kabel und Stecker prüfen, Router neu starten.") + busy);

        if (i == NetLevel.Bad)
            return new NetVerdict(NetLevel.Bad, "Problem außerhalb des Heimnetzes",
                "Zum Router ist alles schnell, aber ins Internet nicht. Das liegt am Internetanbieter oder am Server." + busy);

        if (r == NetLevel.Warn)
            return new NetVerdict(NetLevel.Warn, "Heimnetz etwas unruhig",
                (wifi ? "Das WLAN schwankt leicht. Für Shooter ist ein LAN-Kabel besser." : "Die Verbindung zum Router schwankt leicht.") + busy);

        if (i == NetLevel.Warn)
            return new NetVerdict(NetLevel.Warn, "Internet etwas langsam",
                "Heimnetz ist gut, der Weg ins Internet schwankt leicht." + busy);

        if (r == NetLevel.Unknown)
            return new NetVerdict(i == NetLevel.Good ? NetLevel.Good : i, "Internet gut",
                "Der Router antwortet nicht auf Ping (manche Router machen das nicht) – das Internet ist aber in Ordnung." + busy);

        return new NetVerdict(NetLevel.Good, "Alles im grünen Bereich",
            "Heimnetz und Internet sind schnell und stabil." + busy);
    }
}

/// <summary>
/// Feste Anzahl der letzten Messwerte (z. B. 120 Sekunden) für Diagramme.
/// null = Paket verloren, NaN = keine Messung (Lücke ohne Verlust-Markierung).
/// </summary>
public sealed class RollingSeries
{
    private readonly Queue<double?> _q = new();
    private readonly int _capacity;
    private readonly object _lock = new();

    public RollingSeries(int capacity = 120) => _capacity = capacity;

    public void Add(double? v)
    {
        lock (_lock)
        {
            _q.Enqueue(v);
            while (_q.Count > _capacity) _q.Dequeue();
        }
    }

    public void Clear()
    {
        lock (_lock) _q.Clear();
    }

    /// <summary>Die letzten n Verluste waren keine echten (z. B. Server blockt Ping) – als Lücke markieren.</summary>
    public void MarkTrailingLossAsGap(int n)
    {
        lock (_lock)
        {
            var a = _q.ToArray();
            for (int i = a.Length - 1; i >= 0 && n > 0 && a[i] == null; i--, n--) a[i] = double.NaN;
            _q.Clear();
            foreach (var v in a) _q.Enqueue(v);
        }
    }

    public double?[] ToArray()
    {
        lock (_lock) return _q.ToArray();
    }
}
