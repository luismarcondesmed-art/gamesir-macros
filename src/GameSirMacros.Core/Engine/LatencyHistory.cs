using System.Text.Json;

namespace GameSirMacros.Core.Engine;

/// <summary>One game session of the latency trace, as shown in Status → Saúde.</summary>
/// <param name="TypicalP99Ms">Median of the 10 s p99s of read→game ("p99 típico" of the 5.0 plan).</param>
/// <param name="PollTypicalP99Ms">Same for the time between reads of the controller.</param>
public sealed record LatencySession(
    string Game, DateTime Start, DateTime End, int Windows, long Samples,
    double AvgMs, double TypicalP99Ms, double WorstP99Ms, double MaxMs, long Spikes,
    double PollTypicalP99Ms, double PollMaxMs, long PollSpikes)
{
    public TimeSpan Duration => End - Start;
    /// <summary>The 5.0 criteria: p99 under 0.5 ms and no spike over 5 ms (read→game); no read gap over 12 ms.</summary>
    public bool MeetsTarget => TypicalP99Ms < 0.5 && MaxMs < 5 && PollMaxMs <= 12;
}

/// <summary>
/// Keeps the latency trace per game session for the last 7 days (5.0-b, "Saúde" in Status). The agent feeds it the
/// 10 s windows it already logs; a session ends when the game changes or no window arrived for a minute. Saved as
/// JSON next to the logs when a session ends, so it survives restarts.
/// </summary>
public sealed class LatencyHistory(string? file)
{
    public static readonly TimeSpan Keep = TimeSpan.FromDays(7);
    static readonly TimeSpan Gap = TimeSpan.FromMinutes(1);
    const int MinWindows = 3, MaxSessions = 300;

    readonly object gate = new();
    readonly List<LatencySession> sessions = new();
    Open? open;

    sealed class Open
    {
        public required string Game;
        public DateTime Start, Last;
        public long Samples, PollSpikes, Spikes;
        public double SumMs, Max, PollMax;
        public readonly List<double> P99 = new(), PollP99 = new();
    }

    /// <summary>One 10 s window while a game is in front.</summary>
    public void Add(string game, LatencyStats endToEnd, LatencyStats pollGap, DateTime now)
    {
        if (endToEnd.Count == 0 && pollGap.Count == 0) return;
        lock (gate)
        {
            if (open is not null && (!open.Game.Equals(game, StringComparison.OrdinalIgnoreCase) || now - open.Last > Gap)) CloseLocked();
            open ??= new Open { Game = game, Start = now - TimeSpan.FromSeconds(10), Last = now };
            open.Last = now;
            if (endToEnd.Count > 0)
            {
                open.Samples += endToEnd.Count;
                open.SumMs += endToEnd.AvgMs * endToEnd.Count;
                open.P99.Add(endToEnd.P99Ms);
                open.Max = Math.Max(open.Max, endToEnd.MaxMs);
                open.Spikes += endToEnd.Spikes;
            }
            if (pollGap.Count > 0)
            {
                open.PollP99.Add(pollGap.P99Ms);
                open.PollMax = Math.Max(open.PollMax, pollGap.MaxMs);
                open.PollSpikes += pollGap.Spikes;
            }
        }
    }

    /// <summary>No game in front: ends the session once the gap is over a minute.</summary>
    public void Idle(DateTime now)
    {
        lock (gate) if (open is not null && now - open.Last > Gap) CloseLocked();
    }

    /// <summary>Ends the open session now (agent exiting).</summary>
    public void Flush() { lock (gate) if (open is not null) CloseLocked(); }

    /// <summary>Last 7 days, newest first; the session still running comes first.</summary>
    public IReadOnlyList<LatencySession> Recent(DateTime now)
    {
        lock (gate)
        {
            var list = sessions.Where(s => now - s.End <= Keep).Reverse().ToList();
            if (open is not null && open.P99.Count > 0) list.Insert(0, Summarize(open));
            return list;
        }
    }

    void CloseLocked()
    {
        var o = open!;
        open = null;
        if (o.P99.Count < MinWindows) return; // under 30 s of actual input: a quick alt-tab, or a game played without the controller
        sessions.Add(Summarize(o));
        var cutoff = o.Last - Keep;
        sessions.RemoveAll(s => s.End < cutoff);
        if (sessions.Count > MaxSessions) sessions.RemoveRange(0, sessions.Count - MaxSessions);
        Save();
    }

    static LatencySession Summarize(Open o) => new(
        o.Game, o.Start, o.Last, Math.Max(o.P99.Count, o.PollP99.Count), o.Samples,
        o.Samples == 0 ? 0 : o.SumMs / o.Samples, Median(o.P99), o.P99.Count == 0 ? 0 : o.P99.Max(), o.Max, o.Spikes,
        Median(o.PollP99), o.PollMax, o.PollSpikes);

    static double Median(List<double> v)
    {
        if (v.Count == 0) return 0;
        var s = v.OrderBy(x => x).ToArray();
        return s.Length % 2 == 1 ? s[s.Length / 2] : (s[s.Length / 2 - 1] + s[s.Length / 2]) / 2;
    }

    public void Load()
    {
        if (file is null || !File.Exists(file)) return;
        try
        {
            var loaded = JsonSerializer.Deserialize<List<LatencySession>>(File.ReadAllText(file));
            if (loaded is null) return;
            lock (gate) { sessions.Clear(); sessions.AddRange(loaded.Where(s => s.Samples > 0).OrderBy(s => s.End)); }
        }
        catch { } // a damaged history only costs the old sessions
    }

    void Save()
    {
        if (file is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var tmp = file + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(sessions));
            File.Move(tmp, file, overwrite: true);
        }
        catch { }
    }
}
