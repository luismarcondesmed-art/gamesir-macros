using GameSirMacros.Core.Abstractions;
using GameSirMacros.Core.Domain;
using GameSirMacros.Core.Engine;
using Microsoft.Extensions.Logging;

namespace GameSirMacros.Infrastructure.Output;

/// <summary>
/// Forwards the game's vibration (received by the virtual Xbox 360) to the real controller on its own thread:
/// coalesces bursts (games resend ~50×/s) to at most one write every <see cref="MinIntervalMs"/>, mixes in the trigger
/// motors (following the triggers in automatic mode), plays feedback pulses over it, and never writes the same value twice.
/// <see cref="Stop"/> silences everything at once (pause, exit, game switch, controller or virtual pad gone).
/// </summary>
public sealed class HapticsPump : IDisposable
{
    public const int MinIntervalMs = 8;
    readonly IHaptics haptics;
    readonly Func<HapticsSettings> settings;
    readonly ILogger log;
    readonly AutoResetEvent wake = new(false);
    readonly Thread thread;
    readonly object gate = new();
    volatile bool disposed;
    byte large, small, lt, rt;
    /// <summary>Pulses and tests: (start, end, motors), in Environment.TickCount64 time.</summary>
    readonly List<(long Start, long End, Rumble R, bool Exclusive)> overlays = new();
    Rumble written;
    long writtenAt;
    bool forceWrite;
    long writes;

    public HapticsPump(IHaptics haptics, Func<HapticsSettings> settings, ILogger log)
    {
        this.haptics = haptics; this.settings = settings; this.log = log;
        haptics.BackendChanged += () => { lock (gate) forceWrite = true; wake.Set(); };
        thread = new Thread(Loop) { IsBackground = true, Name = "Haptics", Priority = ThreadPriority.AboveNormal };
        thread.Start();
    }

    public long Writes => Interlocked.Read(ref writes);
    /// <summary>What the motors are playing now.</summary>
    public Rumble Current { get { lock (gate) return written; } }

    /// <summary>Vibration the game sent to the virtual pad.</summary>
    public void SetGame(byte largeMotor, byte smallMotor)
    {
        lock (gate)
        {
            if (large == largeMotor && small == smallMotor) return;
            large = largeMotor; small = smallMotor;
        }
        wake.Set();
    }

    /// <summary>Trigger positions of the real controller (automatic trigger vibration follows them). Cheap when nothing vibrates.</summary>
    public void SetTriggers(byte left, byte right)
    {
        bool wakeUp;
        lock (gate)
        {
            if (lt == left && rt == right) return;
            // only a change the motors could feel (and only while the game vibrates in automatic mode) wakes the thread
            wakeUp = (large | small) != 0 && ((lt ^ left) >> 2 != 0 || (rt ^ right) >> 2 != 0) && settings().TriggerMode == TriggerRumbleMode.Auto;
            lt = left; rt = right;
        }
        if (wakeUp) wake.Set();
    }

    /// <summary>Short feedback buzz over whatever plays (count pulses). <paramref name="always"/>: plays even with vibration
    /// turned off (confirmation of a gesture such as recording from the controller).</summary>
    public void Pulse(int count = 1, int ms = 110, float strength = 0.6f, int gapMs = 100, bool always = false)
    {
        long now = Environment.TickCount64;
        lock (gate)
            for (int i = 0; i < count; i++)
            {
                long start = now + i * (ms + gapMs);
                overlays.Add((start, start + ms, new Rumble(strength, strength, 0, 0), always));
            }
        wake.Set();
    }

    /// <summary>Settings page "Testar": grips or triggers alone for ~0.6 s.</summary>
    public void Test(bool triggers)
    {
        long now = Environment.TickCount64;
        lock (gate) overlays.Add((now, now + 600, HapticMixer.Test(triggers, settings()), true));
        wake.Set();
    }

    /// <summary>Silences the motors now and forgets the game's last value (a new value from the game plays again).</summary>
    public void Stop(string why)
    {
        bool was;
        lock (gate)
        {
            was = !written.IsOff || (large | small) != 0;
            large = small = 0;
            overlays.Clear();
            forceWrite = true;
        }
        if (was) log.LogDebug("Vibração parada ({Why})", why);
        wake.Set();
    }

    /// <summary>A setting changed (intensity, triggers on/off): recompute what plays.</summary>
    public void Refresh() { lock (gate) forceWrite = true; wake.Set(); }

    void Loop()
    {
        while (!disposed)
        {
            int waitMs = Timeout.Infinite;
            try
            {
                long now = Environment.TickCount64;
                Rumble target;
                bool force;
                // Asked outside the gate: TriggerMotors waits on the GameInput device lock, which a rumble or battery call
                // can hold for 100+ ms. Inside the gate, that wait reached SetTriggers on the controller read thread and
                // froze the input for 141 ms (21/12 19:41, during fast vibration changes).
                bool triggerMotors = haptics.TriggerMotors;
                lock (gate)
                {
                    var s = settings();
                    target = HapticMixer.Mix(large, small, lt, rt, s, triggerMotors);
                    overlays.RemoveAll(o => o.End <= now);
                    long nextEdge = long.MaxValue;
                    foreach (var o in overlays)
                    {
                        if (o.Start > now) { nextEdge = Math.Min(nextEdge, o.Start); continue; }
                        target = o.Exclusive ? o.R : Rumble.Max(target, s.Enabled ? o.R : Rumble.Off);
                        nextEdge = Math.Min(nextEdge, o.End);
                    }
                    if (nextEdge != long.MaxValue) waitMs = (int)Math.Clamp(nextEdge - now, 1, 60_000);
                    force = forceWrite;
                }
                if (target != written || force)
                {
                    long since = now - writtenAt;
                    if (!force && since < MinIntervalMs) { waitMs = (int)(MinIntervalMs - since); }
                    else
                    {
                        haptics.Set(target);
                        lock (gate) { written = target; forceWrite = false; }
                        writtenAt = now;
                        Interlocked.Increment(ref writes);
                    }
                }
            }
            catch (Exception ex) { log.LogDebug(ex, "Erro na vibração"); waitMs = 100; }
            wake.WaitOne(waitMs);
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        wake.Set();
        thread.Join(500);
        try { haptics.Set(Rumble.Off); } catch { }
    }
}
