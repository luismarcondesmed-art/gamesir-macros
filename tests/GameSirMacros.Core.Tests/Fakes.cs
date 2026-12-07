using System.Collections.Concurrent;
using GameSirMacros.Core.Abstractions;
using GameSirMacros.Core.Domain;

namespace GameSirMacros.Core.Tests;

/// <summary>Records every output call in order.</summary>
sealed class RecordingOutput : IMacroOutput
{
    public readonly ConcurrentQueue<string> Log = new();
    public void Press(PadButtons b) => Log.Enqueue("+" + b);
    public void Release(PadButtons b) => Log.Enqueue("-" + b);
    public void SetAxis(PadAxis a, int v) => Log.Enqueue($"{a}={v}");
    public void ResetAxis(PadAxis a) => Log.Enqueue($"{a}=0");
    public string[] Snapshot => Log.ToArray();
}

/// <summary>Real time, but scaled down so tests stay fast.</summary>
sealed class FastDelay(double scale = 0.1) : IPrecisionDelay
{
    public bool Wait(int ms, CancellationToken token)
    {
        if (ms <= 0) return !token.IsCancellationRequested;
        return !token.WaitHandle.WaitOne(TimeSpan.FromMilliseconds(Math.Max(1, ms * scale)));
    }
}

static class Wait
{
    public static void Until(Func<bool> cond, int timeoutMs = 3000)
    {
        var end = Environment.TickCount64 + timeoutMs;
        while (!cond())
        {
            if (Environment.TickCount64 > end) throw new TimeoutException("condition not met");
            Thread.Sleep(2);
        }
    }
}
