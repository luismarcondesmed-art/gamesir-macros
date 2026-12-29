using GameSirMacros.Core.Abstractions;
using GameSirMacros.Infrastructure.Native;

namespace GameSirMacros.Infrastructure.Timing;

/// <summary>
/// ~0.5 ms precision waits using a per-thread high-resolution waitable timer (Windows 10 1803+),
/// cancellable through the token's wait handle. Falls back to a 1 ms system timer.
/// Allocation-free after the first wait on each thread.
/// </summary>
public sealed class HighResolutionDelay : IPrecisionDelay
{
    sealed class TimerHandle : WaitHandle
    {
        public TimerHandle(Microsoft.Win32.SafeHandles.SafeWaitHandle h) { SafeWaitHandle = h; }
    }

    static int periodRaised;

    [ThreadStatic] static TimerHandle? timer;
    [ThreadStatic] static bool timerTried;
    [ThreadStatic] static WaitHandle[]? handles;
    [ThreadStatic] static CancellationToken handlesToken;

    static TimerHandle? Timer()
    {
        if (timerTried) return timer;
        timerTried = true;
        var h = Win32.CreateWaitableTimerExW(IntPtr.Zero, null, Win32.CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, Win32.TIMER_ALL_ACCESS);
        if (!h.IsInvalid) return timer = new TimerHandle(h);
        // Only the fallback needs the global 1 ms timer resolution (it costs power system-wide).
        if (Interlocked.Exchange(ref periodRaised, 1) == 0) Win32.timeBeginPeriod(1);
        return null;
    }

    /// <summary>Waits a span in 100 ns units (sub-millisecond; for fixed-rate loops). False when cancelled.</summary>
    public bool WaitTicks(long ticks100ns, CancellationToken token)
    {
        if (token.IsCancellationRequested) return false;
        if (ticks100ns <= 0) return true;
        var t = Timer();
        if (t is null) return !token.WaitHandle.WaitOne((int)Math.Max(1, ticks100ns / 10_000));
        long due = -ticks100ns;
        if (!Win32.SetWaitableTimer(t.SafeWaitHandle, ref due, 0, IntPtr.Zero, IntPtr.Zero, false))
            return !token.WaitHandle.WaitOne((int)Math.Max(1, ticks100ns / 10_000));
        if (handles is null || handlesToken != token) { handles = new[] { t, token.WaitHandle }; handlesToken = token; }
        return WaitHandle.WaitAny(handles) == 0;
    }

    [ThreadStatic] static WaitHandle[]? handles3;
    [ThreadStatic] static WaitHandle? handles3Signal;
    [ThreadStatic] static CancellationToken handles3Token;

    /// <summary>Waits for <paramref name="signal"/> or a span in 100 ns units, whichever comes first.
    /// 1 = signalled, 0 = time elapsed, -1 = cancelled.</summary>
    public int WaitTicksOr(WaitHandle signal, long ticks100ns, CancellationToken token)
    {
        if (token.IsCancellationRequested) return -1;
        var t = Timer();
        long due = -Math.Max(1, ticks100ns);
        if (t is null || !Win32.SetWaitableTimer(t.SafeWaitHandle, ref due, 0, IntPtr.Zero, IntPtr.Zero, false))
            return WaitHandle.WaitAny(new[] { signal, token.WaitHandle }, (int)Math.Max(1, ticks100ns / 10_000)) switch { 0 => 1, 1 => -1, _ => 0 };
        if (handles3 is null || handles3Signal != signal || handles3Token != token) { handles3 = new[] { signal, t, token.WaitHandle }; handles3Signal = signal; handles3Token = token; }
        return WaitHandle.WaitAny(handles3) switch { 0 => 1, 1 => 0, _ => -1 };
    }

    public bool Wait(int milliseconds, CancellationToken token)
    {
        if (token.IsCancellationRequested) return false;
        if (milliseconds <= 0) return true;
        var t = Timer();
        if (t is null) return !token.WaitHandle.WaitOne(milliseconds);
        long due = -10_000L * milliseconds; // relative, 100 ns units
        if (!Win32.SetWaitableTimer(t.SafeWaitHandle, ref due, 0, IntPtr.Zero, IntPtr.Zero, false))
            return !token.WaitHandle.WaitOne(milliseconds);
        if (handles is null || handlesToken != token) { handles = new[] { t, token.WaitHandle }; handlesToken = token; }
        return WaitHandle.WaitAny(handles) == 0;
    }
}
