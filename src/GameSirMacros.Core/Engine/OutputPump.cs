using GameSirMacros.Core.Domain;

namespace GameSirMacros.Core.Engine;

/// <summary>
/// Hands controller states to the virtual pad on its own thread, in order, so the controller read loop and the macro
/// threads never wait on the driver (a slow ViGEm call used to hold the pad lock and delay the next read).
/// Every state is submitted (a 1 ms macro tap is not merged away); only if the driver falls behind by more than
/// <see cref="MaxBacklog"/> states are the queued ones collapsed to the newest.
/// </summary>
public sealed class OutputPump : IDisposable
{
    public const int MaxBacklog = 256;
    readonly Action<PadState> submit;
    readonly Queue<(PadState State, long PostedAt, long ReadAt)> queue = new();
    readonly AutoResetEvent signal = new(false);
    readonly Thread thread;
    volatile bool stopping;
    long busySince, collapsed, submitted;
    Action<Exception>? onError;
    readonly Action? threadInit;

    /// <param name="threadInit">Runs once on the pump thread before it starts (e.g. MMCSS registration).</param>
    public OutputPump(Action<PadState> submit, Action<Exception>? onError = null, string name = "VirtualPadSubmit", Action? threadInit = null)
    {
        this.submit = submit;
        this.onError = onError;
        this.threadInit = threadInit;
        thread = new Thread(Run) { IsBackground = true, Name = name, Priority = ThreadPriority.Highest };
        thread.Start();
    }

    /// <summary>Milliseconds the current submission has taken so far (0 = idle). For the watchdog.</summary>
    public long BusyMs { get { long b = Interlocked.Read(ref busySince); return b == 0 ? 0 : Environment.TickCount64 - b; } }
    public long Collapsed => Interlocked.Read(ref collapsed);
    public long Submitted => Interlocked.Read(ref submitted);
    public int Backlog { get { lock (queue) return queue.Count; } }

    public void Post(PadState s)
    {
        if (stopping) return;
        lock (queue)
        {
            if (queue.Count >= MaxBacklog) { Interlocked.Add(ref collapsed, queue.Count); queue.Clear(); }
            queue.Enqueue((s, LatencyMetric.Now(), LatencyTrace.CurrentReadAt));
        }
        signal.Set();
    }

    /// <summary>Waits until everything posted so far was submitted (tests, shutdown).</summary>
    public bool Drain(int timeoutMs = 1000)
    {
        var until = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < until)
        {
            lock (queue) if (queue.Count == 0 && Interlocked.Read(ref busySince) == 0) return true;
            Thread.Sleep(1);
        }
        return false;
    }

    void Run()
    {
        try { threadInit?.Invoke(); } catch (Exception ex) { onError?.Invoke(ex); }
        while (!stopping)
        {
            signal.WaitOne();
            while (true)
            {
                PadState s; long postedAt, readAt;
                lock (queue)
                {
                    if (queue.Count == 0) break;
                    (s, postedAt, readAt) = queue.Dequeue();
                    Interlocked.Exchange(ref busySince, Environment.TickCount64);
                }
                LatencyTrace.Queue.RecordSince(postedAt);
                try
                {
                    long t0 = LatencyMetric.Now();
                    submit(s);
                    LatencyTrace.Submit.RecordSince(t0);
                    if (readAt != 0) LatencyTrace.EndToEnd.RecordSince(readAt);
                    Interlocked.Increment(ref submitted);
                }
                catch (Exception ex) { onError?.Invoke(ex); }
                finally { Interlocked.Exchange(ref busySince, 0); }
            }
        }
    }

    public void Dispose()
    {
        if (stopping) return;
        Drain(200);
        stopping = true;
        signal.Set();
        thread.Join(500);
        onError = null;
    }
}
