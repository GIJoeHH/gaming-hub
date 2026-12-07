namespace GamingHub.Core;

/// <summary>Eine Spielsitzung mit Leistungswerten.</summary>
public sealed class GameSession
{
    public string GameId { get; set; } = "";
    public string GameName { get; set; } = "";
    public DateTime Start { get; set; }
    public double Minutes { get; set; }
    public double? AvgFps { get; set; }
    public double? AvgLow { get; set; }
    public double? MaxCpuTemp { get; set; }
    public double? MaxGpuTemp { get; set; }
    public double? AvgPing { get; set; }
}

/// <summary>Was soll beim Start eines Spiels automatisch passieren?</summary>
public sealed class GameProfile
{
    /// <summary>Optimize ohne Rückfrage (schließt die angehakten Apps) und beim Spielende zurücksetzen.</summary>
    public bool AutoOptimize { get; set; }
    /// <summary>Overlay während des Spiels einblenden.</summary>
    public bool Overlay { get; set; }
    /// <summary>Monitore auf die höchste Bildwiederholrate stellen.</summary>
    public bool MaxHz { get; set; }

    public bool IsEmpty => !AutoOptimize && !Overlay && !MaxHz;
}

/// <summary>Sammelt während einer Sitzung jede Sekunde Werte und fasst sie am Ende zusammen.</summary>
public sealed class SessionRecorder
{
    private string _id = "", _name = "";
    private DateTime _start;
    private double _activeSeconds;
    private double _fpsSum, _lowSum, _pingSum;
    private int _fpsN, _lowN, _pingN;
    private double? _maxCpu, _maxGpu;

    public bool Running { get; private set; }
    public string GameId => _id;

    public void Start(string id, string name, DateTime now)
    {
        _id = id;
        _name = name;
        _start = now;
        _activeSeconds = 0;
        _fpsSum = _lowSum = _pingSum = 0;
        _fpsN = _lowN = _pingN = 0;
        _maxCpu = _maxGpu = null;
        Running = true;
    }

    /// <param name="seconds">Seit dem letzten Aufruf vergangene Zeit.</param>
    public void Add(double seconds, double fps, double low, double? cpuTemp, double? gpuTemp, double? ping)
    {
        if (!Running) return;
        _activeSeconds += Math.Clamp(seconds, 0, 30);
        // FPS nur werten, wenn wirklich Bilder kommen (Ladebildschirm/minimiert = 0)
        if (fps > 0 && fps < 2000) { _fpsSum += fps; _fpsN++; }
        if (low > 0 && low < 2000) { _lowSum += low; _lowN++; }
        if (ping is double p && p >= 0 && p < 5000) { _pingSum += p; _pingN++; }
        if (cpuTemp is double c && c > 0 && c < 130) _maxCpu = Math.Max(_maxCpu ?? 0, c);
        if (gpuTemp is double g && g > 0 && g < 130) _maxGpu = Math.Max(_maxGpu ?? 0, g);
    }

    /// <summary>Sitzung beenden. null, wenn kürzer als minMinutes (z. B. nur kurz ins Menü geschaut).</summary>
    public GameSession? Finish(double minMinutes = 2)
    {
        if (!Running) return null;
        Running = false;
        double minutes = _activeSeconds / 60;
        if (minutes < minMinutes) return null;
        return new GameSession
        {
            GameId = _id,
            GameName = _name,
            Start = _start,
            Minutes = Math.Round(minutes, 1),
            AvgFps = _fpsN >= 30 ? Math.Round(_fpsSum / _fpsN, 1) : null,
            AvgLow = _lowN >= 30 ? Math.Round(_lowSum / _lowN, 1) : null,
            MaxCpuTemp = _maxCpu,
            MaxGpuTemp = _maxGpu,
            AvgPing = _pingN >= 30 ? Math.Round(_pingSum / _pingN, 0) : null,
        };
    }
}

public sealed record WeekGame(string GameId, string Name, double Minutes, int Sessions, double? AvgFps);

public sealed record WeekSummary(
    DateTime WeekStart,
    double TotalMinutes,
    List<WeekGame> Games,
    GameSession? Hottest,
    GameSession? BestPing,
    GameSession? Longest);

public static class WeeklyReview
{
    /// <summary>Montag 0:00 der Woche, in der „day“ liegt.</summary>
    public static DateTime WeekStartOf(DateTime day) => day.Date.AddDays(-(((int)day.DayOfWeek + 6) % 7));

    /// <summary>Montag der letzten abgeschlossenen Woche.</summary>
    public static DateTime LastWeekStart(DateTime now) => WeekStartOf(now).AddDays(-7);

    public static WeekSummary Build(IEnumerable<GameSession> sessions, DateTime weekStart)
    {
        var end = weekStart.AddDays(7);
        var week = sessions.Where(s => s.Start >= weekStart && s.Start < end).ToList();

        var games = week
            .GroupBy(s => s.GameId)
            .Select(g =>
            {
                var withFps = g.Where(s => s.AvgFps.HasValue).ToList();
                double? fps = withFps.Count > 0
                    ? Math.Round(withFps.Sum(s => s.AvgFps!.Value * s.Minutes) / withFps.Sum(s => s.Minutes), 0)
                    : null;
                return new WeekGame(g.Key, g.OrderByDescending(s => s.Start).First().GameName, g.Sum(s => s.Minutes), g.Count(), fps);
            })
            .OrderByDescending(g => g.Minutes)
            .ToList();

        var hottest = week.Where(s => s.MaxGpuTemp.HasValue || s.MaxCpuTemp.HasValue)
            .OrderByDescending(s => Math.Max(s.MaxGpuTemp ?? 0, s.MaxCpuTemp ?? 0)).FirstOrDefault();
        var bestPing = week.Where(s => s.AvgPing.HasValue).OrderBy(s => s.AvgPing).FirstOrDefault();
        var longest = week.OrderByDescending(s => s.Minutes).FirstOrDefault();

        return new WeekSummary(weekStart, week.Sum(s => s.Minutes), games, hottest, bestPing, longest);
    }

    /// <summary>
    /// Leistungs-Trend eines Spiels: Vergleich der letzten 3 Sitzungen mit den 5 davor.
    /// Gibt die Veränderung der Ø-FPS in Prozent zurück (negativ = schlechter) oder null.
    /// </summary>
    public static double? FpsTrendPercent(IEnumerable<GameSession> sessionsOfGame)
    {
        var list = sessionsOfGame.Where(s => s.AvgFps.HasValue).OrderByDescending(s => s.Start).ToList();
        if (list.Count < 5) return null;
        var recent = list.Take(3).Average(s => s.AvgFps!.Value);
        var before = list.Skip(3).Take(5).Average(s => s.AvgFps!.Value);
        if (before <= 0) return null;
        return Math.Round((recent - before) / before * 100, 0);
    }
}
