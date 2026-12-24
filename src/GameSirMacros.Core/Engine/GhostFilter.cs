using GameSirMacros.Core.Domain;

namespace GameSirMacros.Core.Engine;

/// <summary>What the filter decided about one press of the ghost button (for logs and statistics).</summary>
public enum GhostVerdict
{
    /// <summary>Hidden: it came with a ↓ press (DeltaMs = RB press − ↓ press; negative = RB first).</summary>
    Ghost,
    /// <summary>Passed after waiting to see whether ↓ followed (DeltaMs = time held back).</summary>
    RealAfterWait,
    /// <summary>Passed at once: ↓ was already held for longer than the window (DeltaMs = RB press − ↓ press).</summary>
    RealWithDownHeld,
    /// <summary>A tap released before the wait ended, sent afterwards with its real length (DeltaMs = length sent).</summary>
    TapRecovered,
    /// <summary>A ghost press ended (DeltaMs = how long the RB contact stayed closed after ↓ was released; -1 = ↓ still held).</summary>
    GhostEnded,
    /// <summary>↓ was released and RB stayed closed: it was a real RB press all along (DeltaMs = ms after ↓ was released).</summary>
    GhostPromoted,
    /// <summary>A real press ended (DeltaMs = how long the RB contact was closed).</summary>
    RealEnded,
    /// <summary>↓ was released after the RB contact had opened and closed again while it was held (DeltaMs = how many times).</summary>
    GhostBounced,
}

public readonly record struct GhostEvent(GhostVerdict Verdict, long DeltaMs, long AtMs);

/// <summary>
/// Hides a "ghost" button that a faulty controller reports together with another one (factory defect seen on a
/// G7 Pro: D-pad ↓ also closes the RB contact). State machine, one instance per (source, ghost) pair, not
/// thread-safe (call under the pad lock):
/// <code>
///            RB down, ↓ held ≤ PostWindow ─────────────────────────────► Ghost  (hidden until RB is released)
///  Idle ──── RB down, ↓ held > PostWindow ─────────────────────────────► Real   (passes)
///            RB down, ↓ up ──► Pending (hidden ≤ PreWindow)
///                                 ├─ ↓ pressed within the window ─────► Ghost
///                                 ├─ window over, RB still held ──────► Real   (RB late by ≤ PreWindow)
///                                 └─ window over, RB already let go ──► Tap    (RB sent for its real length,
///                                                                              at least MinTapMs: never swallowed)
///  Ghost ─── ↓ released, RB still held StickyPromoteMs later ──────────► Real   (it was RB, with a ↓ blip)
///  Real/Ghost ── RB up ──► Idle            Tap ── time up ──► Idle (a new RB press ends it early)
/// </code>
/// Measured on the user's controller (909 ghosts in the 4.1 logs): 883 arrive in the same report as ↓, the
/// rest at most 3 ms before ↓, or 4–60 ms after ↓ while ↓ is held. Hence a short PreWindow (12 ms: the read loop
/// switches to ≤ 4 ms reads on the first changed report, so ↓ is seen within one controller report of RB) and
/// PostWindow 60 ms.
/// <para>Measured in 201 ghosts (15–24/12), two groups with nothing in between: with a real ↓ press (52 ms or more) RB always opens in
/// the same report as ↓ (164 of 164); in 36 others ↓ lasted 0–4 ms and RB went on for 41 ms to 7.5 s: there the user pressed
/// RB and the controller added a ↓ blip. So an RB still closed <c>StickyPromoteMs</c> after ↓ is released is real.
/// The contact can also bounce while ↓ is held (155 times in 12 s on 22/12): after a ghost, RB stays hidden until ↓ is released.</para>
/// <para>Strict: additionally RB never passes while ↓ is held or within <c>CooldownMs</c> after ↓ is released
/// (RB + ↓ combos stop working).</para>
/// While something depends only on time, <see cref="PendingUntil"/> says when to call <see cref="Apply"/> again
/// (with the last raw state, even if the pad did not change).
/// </summary>
public sealed class GhostFilter(PadButtons source, PadButtons ghost, int preWindowMs = GhostFilter.DefaultPreWindowMs,
    int postWindowMs = GhostFilter.DefaultPostWindowMs, int cooldownMs = 150)
{
    public const int DefaultPreWindowMs = 12, DefaultPostWindowMs = 60, MinTapMs = 30, DefaultPromoteMs = 8;

    enum Mode { Idle, Pending, Ghost, Real, Tap }
    Mode mode;
    bool srcHeld, ghHeld;
    long srcDownAt = long.MinValue / 2, srcUpAt = long.MinValue / 2, ghDownAt, pendingUntil, tapUntil;
    long? pendingReleasedAt, stickySince;
    long? recheckAt;
    bool ghostInHold;   // this ↓ press already closed the RB contact
    int bounces;

    public int PreWindowMs { get; set; } = preWindowMs;
    public int PostWindowMs { get; set; } = postWindowMs;
    public int CooldownMs { get; set; } = cooldownMs;
    public bool Strict { get; set; }
    /// <summary>A hidden RB turns real once ↓ has been released this long while RB stays closed (null = never).</summary>
    public int? StickyPromoteMs { get; set; } = DefaultPromoteMs;
    /// <summary>Presses first taken for a ghost and given back to the game.</summary>
    public long Promoted { get; private set; }
    /// <summary>Times the RB contact closed again while ↓ was held after a ghost (hidden).</summary>
    public long Bounces { get; private set; }

    // ---- statistics ----
    /// <summary>Ghost presses hidden.</summary>
    public long Suppressed { get; private set; }
    /// <summary>Short taps that the 4.1 filter would have swallowed, sent late with their real length.</summary>
    public long Recovered { get; private set; }
    /// <summary>Real presses held back to wait for ↓ (each late by at most the window).</summary>
    public long Delayed { get; private set; }
    /// <summary>RB press time minus ↓ press time of the last ghost (ms; negative = RB first).</summary>
    public long LastDeltaMs { get; private set; }
    /// <summary>Earliest RB-before-↓ seen in a ghost (ms, ≥ 0) and latest RB-after-↓ (ms).</summary>
    public long MaxLeadMs { get; private set; }
    public long MaxLagMs { get; private set; }
    /// <summary>Longest time a ghost RB stayed closed after ↓ was released (ms).</summary>
    public long MaxStickyMs { get; private set; }

    /// <summary>When something is held back only for a while: call Apply again then.</summary>
    public long? PendingUntil => recheckAt;
    /// <summary>Raised (synchronously, under the caller's lock) for each classification.</summary>
    public event Action<GhostEvent>? Classified;

    public PadState Apply(PadState s, long nowMs)
    {
        bool src = (s.Buttons & source) != 0, gh = (s.Buttons & ghost) != 0;

        // ---- ↓ edges ----
        if (src && !srcHeld) { srcDownAt = nowMs; stickySince = null; ghostInHold = false; bounces = 0; }
        if (!src && srcHeld) { srcUpAt = nowMs; if (mode == Mode.Ghost) stickySince = nowMs; if (bounces > 0) Raise(GhostVerdict.GhostBounced, bounces, nowMs); bounces = 0; }

        // ---- RB edges ----
        if (gh && !ghHeld) OnGhostDown(src, nowMs);
        else if (!gh && ghHeld) OnGhostUp(nowMs);

        // ---- time and ↓ driven transitions ----
        switch (mode)
        {
            case Mode.Pending:
                if (src)
                {
                    MarkGhost(nowMs);
                    // the ghost blip already ended before ↓ showed up: nothing left to hide
                    if (!gh) { Raise(GhostVerdict.GhostEnded, -1, nowMs); mode = Mode.Idle; }
                }
                else if (nowMs >= pendingUntil)
                {
                    if (pendingReleasedAt is long upAt)
                    {
                        long len = Math.Max(MinTapMs, upAt - ghDownAt);
                        tapUntil = nowMs + len;
                        mode = Mode.Tap;
                        Recovered++;
                        Raise(GhostVerdict.TapRecovered, len, nowMs);
                    }
                    else
                    {
                        mode = Mode.Real;
                        Delayed++;
                        Raise(GhostVerdict.RealAfterWait, nowMs - ghDownAt, nowMs);
                    }
                }
                break;
            case Mode.Tap:
                if (nowMs >= tapUntil) mode = Mode.Idle;
                break;
            case Mode.Ghost:
                if (StickyPromoteMs is int promote && !src && stickySince is long since && nowMs - since >= promote)
                {
                    mode = Mode.Real;
                    Promoted++;
                    Raise(GhostVerdict.GhostPromoted, nowMs - since, nowMs);
                    stickySince = null;
                }
                break;
        }

        srcHeld = src; ghHeld = gh;

        bool strictBlock = Strict && (gh || mode == Mode.Tap) && (src || nowMs - srcUpAt <= CooldownMs);
        bool show = (mode is Mode.Real or Mode.Tap) && !strictBlock;
        recheckAt = mode switch
        {
            Mode.Pending => pendingUntil,
            Mode.Tap => strictBlock && !src ? Math.Min(tapUntil, srcUpAt + CooldownMs + 1) : tapUntil,
            Mode.Real when strictBlock && !src => srcUpAt + CooldownMs + 1,
            Mode.Ghost when StickyPromoteMs is int p && stickySince is long since => since + p,
            _ => null,
        };
        var buttons = show ? s.Buttons | ghost : s.Buttons & ~ghost;
        return buttons == s.Buttons ? s : s with { Buttons = buttons };
    }

    void OnGhostDown(bool src, long nowMs)
    {
        // A new press ends a recovered tap still being sent (the game sees a release, then the new press).
        ghDownAt = nowMs;
        pendingReleasedAt = null;
        stickySince = null;
        if (src)
        {
            if (ghostInHold) { mode = Mode.Ghost; bounces++; Bounces++; }
            else if (nowMs - srcDownAt <= PostWindowMs) MarkGhost(nowMs);
            else { mode = Mode.Real; Raise(GhostVerdict.RealWithDownHeld, nowMs - srcDownAt, nowMs); }
        }
        else
        {
            mode = Mode.Pending;
            pendingUntil = nowMs + PreWindowMs;
        }
    }

    void OnGhostUp(long nowMs)
    {
        switch (mode)
        {
            case Mode.Pending: pendingReleasedAt = nowMs; break; // decided when the window ends: never swallowed
            case Mode.Ghost:
                long stuck = stickySince is long since ? nowMs - since : -1;
                if (stuck > MaxStickyMs) MaxStickyMs = stuck;
                Raise(GhostVerdict.GhostEnded, stuck, nowMs);
                stickySince = null;
                mode = Mode.Idle;
                break;
            case Mode.Real: mode = Mode.Idle; Raise(GhostVerdict.RealEnded, nowMs - ghDownAt, nowMs); break;
        }
    }

    void MarkGhost(long nowMs)
    {
        mode = Mode.Ghost;
        ghostInHold = true;
        Suppressed++;
        LastDeltaMs = ghDownAt - srcDownAt;
        if (-LastDeltaMs > MaxLeadMs) MaxLeadMs = -LastDeltaMs;
        if (LastDeltaMs > MaxLagMs) MaxLagMs = LastDeltaMs;
        stickySince = null; // ↓ is held whenever a ghost is classified; the sticky time starts when it is released
        Raise(GhostVerdict.Ghost, LastDeltaMs, nowMs);
    }

    void Raise(GhostVerdict v, long delta, long at) => Classified?.Invoke(new GhostEvent(v, delta, at));

    /// <summary>Controller disconnected or the filter was switched off: forget presses in progress.</summary>
    public void Reset()
    {
        mode = Mode.Idle; srcHeld = ghHeld = false; recheckAt = null; pendingReleasedAt = null; stickySince = null; ghostInHold = false; bounces = 0;
    }
}
