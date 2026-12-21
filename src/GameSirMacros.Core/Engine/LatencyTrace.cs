using System.Diagnostics;

namespace GameSirMacros.Core.Engine;

/// <summary>
/// Lock-free latency histogram for the input path (read loop, pad handling, virtual pad queue/submit, keyboard hook).
/// Hot threads only call <see cref="Record"/> (a few interlocked operations, no allocation, no logging); the watchdog
/// takes a <see cref="Snapshot"/> every few seconds and writes one log line. Buckets: 25 µs wide up to 10 ms, then
/// one overflow bucket (the exact max is kept apart), so p50/p99 are accurate to 25 µs where it matters.
/// </summary>
public sealed class LatencyMetric(string name, double spikeMs)
{
    const int BucketMicros = 25, Buckets = 400; // 0–10 ms
    readonly long[] counts = new long[Buckets + 1];
    long n, sumMicros, maxMicros, spikes, lastSpikeMicros;

    public string Name { get; } = name;
    /// <summary>A sample at or above this is a spike: counted and reported right away by the watchdog.</summary>
    public double SpikeMs { get; } = spikeMs;

    public static long Now() => Stopwatch.GetTimestamp();
    public static long MicrosSince(long start) => (Stopwatch.GetTimestamp() - start) * 1_000_000 / Stopwatch.Frequency;

    public void RecordSince(long start) => Record(MicrosSince(start));

    public void Record(long micros)
    {
        if (micros < 0) micros = 0;
        int b = (int)Math.Min(micros / BucketMicros, Buckets);
        Interlocked.Increment(ref counts[b]);
        Interlocked.Increment(ref n);
        Interlocked.Add(ref sumMicros, micros);
        long m;
        while (micros > (m = Interlocked.Read(ref maxMicros)) && Interlocked.CompareExchange(ref maxMicros, micros, m) != m) { }
        if (micros >= SpikeMs * 1000) { Interlocked.Increment(ref spikes); Interlocked.Exchange(ref lastSpikeMicros, micros); }
    }

    /// <summary>Reads and resets the window. Samples recorded during the read may land in either window; fine for a trace.</summary>
    public LatencyStats Snapshot()
    {
        var c = new long[Buckets + 1];
        long total = 0;
        for (int i = 0; i <= Buckets; i++) { c[i] = Interlocked.Exchange(ref counts[i], 0); total += c[i]; }
        Interlocked.Exchange(ref n, 0);
        long sum = Interlocked.Exchange(ref sumMicros, 0), max = Interlocked.Exchange(ref maxMicros, 0);
        long sp = Interlocked.Exchange(ref spikes, 0), last = Interlocked.Exchange(ref lastSpikeMicros, 0);
        double P(double q)
        {
            if (total == 0) return 0;
            long target = (long)Math.Ceiling(total * q), acc = 0;
            for (int i = 0; i <= Buckets; i++) { acc += c[i]; if (acc >= target) return i == Buckets ? max / 1000.0 : (i + 1) * BucketMicros / 1000.0; }
            return max / 1000.0;
        }
        return new LatencyStats(Name, total, total == 0 ? 0 : sum / 1000.0 / total, P(0.50), P(0.99), max / 1000.0, sp, last / 1000.0);
    }
}

/// <summary>One window of a metric, in milliseconds. P50/P99 are bucket upper bounds (25 µs resolution).</summary>
public readonly record struct LatencyStats(string Name, long Count, double AvgMs, double P50Ms, double P99Ms, double MaxMs, long Spikes, double LastSpikeMs)
{
    public override string ToString() => Count == 0 ? $"{Name}: —"
        : $"{Name}: méd {AvgMs:0.00} · p50 {P50Ms:0.00} · p99 {P99Ms:0.00} · máx {MaxMs:0.00} ms ({Count}){(Spikes > 0 ? $" · {Spikes} picos" : "")}";
}

/// <summary>The input path's metrics, shared by the agent's components (one per process).</summary>
public static class LatencyTrace
{
    /// <summary>Real time between two reads of the controller (target 1 or 4 ms in games). Spikes = the PC delayed the read thread.</summary>
    public static readonly LatencyMetric PollGap = new("intervalo de leitura", 12);
    /// <summary>XInputGetState call (driver).</summary>
    public static readonly LatencyMetric Read = new("leitura XInput", 3);
    /// <summary>A new controller state handled: RB fix, Shift layer, mixer, posting to the virtual pad.</summary>
    public static readonly LatencyMetric Handle = new("processamento", 2);
    /// <summary>A state waiting in the queue before the virtual pad thread picks it up.</summary>
    public static readonly LatencyMetric Queue = new("fila p/ controle virtual", 3);
    /// <summary>ViGEm SubmitReport.</summary>
    public static readonly LatencyMetric Submit = new("envio ViGEm", 3);
    /// <summary>Read finished → state accepted by ViGEm (processing + queue + submit): what the game feels on top of the controller.</summary>
    public static readonly LatencyMetric EndToEnd = new("leitura→jogo", 5);
    /// <summary>Low-level keyboard hook callback (Windows drops the hook if it is slow).</summary>
    public static readonly LatencyMetric Hook = new("gancho de teclado", 5);
    /// <summary>Back-button key seen by the hook → handled by the macro engine.</summary>
    public static readonly LatencyMetric KeyToMacro = new("pá→macro", 5);

    public static readonly LatencyMetric[] All = [PollGap, Read, Handle, Queue, Submit, EndToEnd, Hook, KeyToMacro];

    /// <summary>Timestamp (Stopwatch) of the read whose state is being handled on this thread, or 0.</summary>
    [ThreadStatic] public static long CurrentReadAt;
}
