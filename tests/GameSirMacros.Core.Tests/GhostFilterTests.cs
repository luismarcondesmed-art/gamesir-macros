using GameSirMacros.Core.Domain;
using GameSirMacros.Core.Engine;
using Xunit;

namespace GameSirMacros.Core.Tests;

public class GhostFilterTests
{
    static PadState P(PadButtons b) => PadState.Neutral with { Buttons = b };
    const PadButtons Down = PadButtons.DPadDown, Rb = PadButtons.RightShoulder, None = PadButtons.None;

    static (GhostFilter F, List<GhostEvent> Events) New(Action<GhostFilter>? setup = null)
    {
        var f = new GhostFilter(Down, Rb);
        setup?.Invoke(f);
        var ev = new List<GhostEvent>();
        f.Classified += ev.Add;
        return (f, ev);
    }

    // ---------- ghosts (must be hidden) ----------

    [Fact]
    public void GhostInTheSameReportAsDownIsHidden()
    {
        var (f, ev) = New();
        Assert.Equal(Down, f.Apply(P(Down | Rb), 0).Buttons);
        Assert.Equal(None, f.Apply(P(None), 80).Buttons);
        Assert.Equal(1, f.Suppressed);
        Assert.Equal(0, f.LastDeltaMs);
        Assert.Equal(GhostVerdict.Ghost, ev[0].Verdict);
    }

    [Fact]
    public void GhostAfterDownWithinPostWindowIsHidden()
    {
        var (f, _) = New();
        Assert.Equal(Down, f.Apply(P(Down), 0).Buttons);
        Assert.Equal(Down, f.Apply(P(Down | Rb), 60).Buttons); // the latest ghost seen in the logs: +60 ms
        Assert.Equal(None, f.Apply(P(Rb), 300).Buttons);
        Assert.Equal(None, f.Apply(P(None), 320).Buttons);
        Assert.Equal(1, f.Suppressed);
        Assert.Equal(60, f.MaxLagMs);
    }

    [Fact]
    public void GhostAFewMsBeforeDownIsHeldBackThenHidden()
    {
        var (f, _) = New();
        Assert.Equal(None, f.Apply(P(Rb), 0).Buttons);
        Assert.Equal(12, f.PendingUntil);
        Assert.Equal(Down, f.Apply(P(Down | Rb), 3).Buttons);  // the earliest seen in the logs: RB 3 ms first
        Assert.Equal(-3, f.LastDeltaMs);
        Assert.Equal(3, f.MaxLeadMs);
        Assert.Null(f.PendingUntil);
        Assert.Equal(None, f.Apply(P(Rb), 200).Buttons);
        Assert.Equal(None, f.Apply(P(None), 205).Buttons);
        Assert.Equal(0, f.Recovered);
    }

    [Fact]
    public void GhostAtTheEndOfTheWindowIsStillHidden()
    {
        var (f, _) = New();
        f.Apply(P(Rb), 0);
        Assert.Equal(Down, f.Apply(P(Down | Rb), 12).Buttons);
        Assert.Equal(1, f.Suppressed);
    }

    [Fact]
    public void GhostBlipThatEndsBeforeDownIsNotSentAsATap()
    {
        var (f, ev) = New();
        Assert.Equal(None, f.Apply(P(Rb), 0).Buttons);
        Assert.Equal(None, f.Apply(P(None), 2).Buttons);      // contact opens again before ↓ registers
        Assert.Equal(Down, f.Apply(P(Down), 5).Buttons);
        Assert.Null(f.PendingUntil);
        Assert.Equal(Down, f.Apply(P(Down), 50).Buttons);     // nothing comes out later
        Assert.Equal(1, f.Suppressed);
        Assert.Equal(0, f.Recovered);
        Assert.Contains(ev, e => e.Verdict == GhostVerdict.GhostEnded);
        // and the filter is free again for a real press
        f.Apply(P(None), 100);
        f.Apply(P(Rb), 200);
        Assert.Equal(Rb, f.Apply(P(Rb), 212).Buttons);
    }

    /// <summary>RB stays closed after ↓ is released and a quick second ↓ press follows: still one ghost.</summary>
    [Fact]
    public void GhostStaysHiddenAcrossQuickSecondPressAndStickyTimeIsMeasured()
    {
        var (f, ev) = New(x => x.StickyPromoteMs = null);
        f.Apply(P(Down), 0);
        Assert.Equal(Down, f.Apply(P(Down | Rb), 8).Buttons);
        Assert.Equal(None, f.Apply(P(Rb), 120).Buttons);        // ↓ up, RB contact still closed
        Assert.Equal(None, f.Apply(P(Rb), 260).Buttons);        // long after: still the same ghost press
        Assert.Equal(Down, f.Apply(P(Down | Rb), 300).Buttons); // second ↓
        Assert.Equal(None, f.Apply(P(Rb), 340).Buttons);        // ↓ up again
        Assert.Equal(None, f.Apply(P(None), 400).Buttons);      // contact opens 60 ms after the last ↓ release
        Assert.Equal(1, f.Suppressed);
        var end = Assert.Single(ev, e => e.Verdict == GhostVerdict.GhostEnded);
        Assert.Equal(60, end.DeltaMs);
        Assert.Equal(60, f.MaxStickyMs);
    }

    [Fact]
    public void GhostWithAPollGapAfterAnIdlePauseIsStillHidden()
    {
        // after a pause the first RB report switches the read loop back to 4 ms: ↓ shows up at the next read
        var (f, _) = New();
        Assert.Equal(None, f.Apply(P(Rb), 1000).Buttons);
        Assert.Equal(Down, f.Apply(P(Down | Rb), 1004).Buttons);
        Assert.Equal(1, f.Suppressed);
    }

    // ---------- real presses (must never be lost) ----------

    /// <summary>The reported bug: a quick RB tap with ↓ untouched was swallowed by the 60 ms wait.</summary>
    [Fact]
    public void FastTapWithoutDownIsRecoveredNotSwallowed()
    {
        var (f, ev) = New();
        Assert.Equal(None, f.Apply(P(Rb), 0).Buttons);
        Assert.Equal(None, f.Apply(P(None), 8).Buttons);      // released while waiting
        Assert.Equal(12, f.PendingUntil);                     // still decided at the end of the window
        Assert.Equal(Rb, f.Apply(P(None), 12).Buttons);       // timer recheck with the last raw state: tap goes out
        Assert.Equal(12 + GhostFilter.MinTapMs, f.PendingUntil);
        Assert.Equal(Rb, f.Apply(P(None), 30).Buttons);
        Assert.Equal(None, f.Apply(P(None), 42).Buttons);     // released after the minimum length
        Assert.Null(f.PendingUntil);
        Assert.Equal(1, f.Recovered);
        Assert.Equal(0, f.Suppressed);
        Assert.Equal(GhostVerdict.TapRecovered, Assert.Single(ev).Verdict);
    }

    [Fact]
    public void RecoveredTapKeepsItsRealLengthWhenLongerThanTheMinimum()
    {
        var f = new GhostFilter(Down, Rb, preWindowMs: 50);
        f.Apply(P(Rb), 0);
        f.Apply(P(None), 40);
        Assert.Equal(Rb, f.Apply(P(None), 50).Buttons);
        Assert.Equal(90, f.PendingUntil);                     // 40 ms, as pressed
        Assert.Equal(None, f.Apply(P(None), 90).Buttons);
    }

    [Fact]
    public void SlowPressPassesAfterTheShortWaitOnly()
    {
        var (f, ev) = New();
        Assert.Equal(None, f.Apply(P(Rb), 0).Buttons);
        Assert.Equal(None, f.Apply(P(Rb), 4).Buttons);
        Assert.Equal(Rb, f.Apply(P(Rb), 12).Buttons);         // 12 ms late (4.1: 60 ms)
        Assert.Equal(Rb, f.Apply(P(Rb), 90).Buttons);
        Assert.Equal(None, f.Apply(P(None), 100).Buttons);    // released on time
        Assert.Equal(1, f.Delayed);
        Assert.Equal(GhostVerdict.RealAfterWait, Assert.Single(ev, x => x.Verdict != GhostVerdict.RealEnded).Verdict);
    }

    [Fact]
    public void RealRbHeldThenDownIsACombo()
    {
        var (f, _) = New();
        f.Apply(P(Rb), 0);
        Assert.Equal(Rb, f.Apply(P(Rb), 12).Buttons);
        Assert.Equal(Rb | Down, f.Apply(P(Rb | Down), 300).Buttons);
        Assert.Equal(Rb, f.Apply(P(Rb), 400).Buttons);
        Assert.Equal(0, f.Suppressed);
    }

    [Fact]
    public void DownHeldThenRbAfterThePostWindowIsRealAtOnce()
    {
        var (f, ev) = New();
        f.Apply(P(Down), 0);
        Assert.Equal(Down | Rb, f.Apply(P(Down | Rb), 61).Buttons);
        var e = Assert.Single(ev);
        Assert.Equal(GhostVerdict.RealWithDownHeld, e.Verdict);
        Assert.Equal(61, e.DeltaMs);
        Assert.Equal(Down, f.Apply(P(Down), 200).Buttons);
    }

    [Fact]
    public void ANewPressDuringARecoveredTapGivesTheGameARelease()
    {
        var (f, _) = New();
        f.Apply(P(Rb), 0); f.Apply(P(None), 5);
        Assert.Equal(Rb, f.Apply(P(None), 12).Buttons);      // tap out until 42
        Assert.Equal(None, f.Apply(P(Rb), 20).Buttons);      // second press: tap ends, new wait
        Assert.Equal(Rb, f.Apply(P(Rb), 32).Buttons);
        Assert.Equal(None, f.Apply(P(None), 80).Buttons);
    }

    [Fact]
    public void ResetForgetsAPressInProgress()
    {
        var (f, _) = New();
        f.Apply(P(Rb), 0);
        f.Reset();
        Assert.Null(f.PendingUntil);
        Assert.Equal(None, f.Apply(P(None), 5).Buttons);
        Assert.Null(f.PendingUntil);
    }

    /// <summary>Whatever the timing, with ↓ untouched every RB press reaches the game exactly once.</summary>
    [Theory]
    [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)] [InlineData(5)]
    public void EveryRbPressWithoutDownComesOutExactlyOnce(int seed)
    {
        var rnd = new Random(seed);
        var f = new GhostFilter(Down, Rb);
        long t = 0;
        int presses = 0, rises = 0;
        bool outHeld = false;
        var raw = P(None);
        long? due = null;
        void Step(PadState s)
        {
            // what the poll loop + recheck timer do: apply every ms (state may be unchanged)
            var o = f.Apply(s, t);
            bool on = (o.Buttons & Rb) != 0;
            if (on && !outHeld) rises++;
            outHeld = on;
            due = f.PendingUntil;
        }
        for (int i = 0; i < 300; i++)
        {
            int len = rnd.Next(1, 150), gap = rnd.Next(15, 200);
            raw = P(Rb); presses++;
            for (int k = 0; k < len; k++, t++) Step(raw);
            raw = P(None);
            for (int k = 0; k < gap; k++, t++) Step(raw);
        }
        for (int k = 0; k < 100; k++, t++) Step(raw);
        Assert.Equal(presses, rises);
        Assert.False(outHeld);
        Assert.Null(due);
        Assert.Equal(0, f.Suppressed);
    }

    // ---------- strict mode ----------

    [Fact]
    public void StrictHidesRbWhileDownHeldAndShortlyAfter()
    {
        var (f, _) = New(x => x.Strict = true);
        f.Apply(P(Down), 0);
        Assert.Equal(Down, f.Apply(P(Down | Rb), 500).Buttons);  // smart would pass this one
        Assert.Equal(None, f.Apply(P(Rb), 600).Buttons);
        Assert.Equal(None, f.Apply(P(None), 610).Buttons);
        Assert.Equal(None, f.Apply(P(Rb), 700).Buttons);         // within cooldown: held back
        Assert.Equal(None, f.Apply(P(Rb), 712).Buttons);
        Assert.Equal(Rb, f.Apply(P(Rb), 900).Buttons);           // later: real
    }

    [Fact]
    public void StrictCooldownAsksForARecheck()
    {
        var (f, _) = New(x => x.Strict = true);
        f.Apply(P(Down), 0);
        f.Apply(P(None), 100);                                   // ↓ up at 100
        Assert.Equal(None, f.Apply(P(Rb), 120).Buttons);         // pending window
        Assert.Equal(132, f.PendingUntil);
        Assert.Equal(None, f.Apply(P(Rb), 132).Buttons);         // real now, but still in the cooldown
        Assert.Equal(251, f.PendingUntil);
        Assert.Equal(Rb, f.Apply(P(Rb), 251).Buttons);
        Assert.Null(f.PendingUntil);
    }

    [Fact]
    public void StrictAlsoHoldsBackARecoveredTapInTheCooldown()
    {
        var (f, _) = New(x => x.Strict = true);
        f.Apply(P(Down), 0);
        f.Apply(P(None), 100);
        f.Apply(P(Rb), 200); f.Apply(P(None), 205);
        Assert.Equal(None, f.Apply(P(None), 212).Buttons);       // tap decided but ↓ released 112 ms ago
        Assert.Equal(242, f.PendingUntil);                       // tap ends before the cooldown: recheck at its end
        Assert.Equal(None, f.Apply(P(None), 242).Buttons);
    }

    // ---------- optional sticky promotion ----------

    [Fact]
    public void WithoutStickyPromotionTheGhostStaysHidden()
    {
        var (f, _) = New(x => x.StickyPromoteMs = null);
        f.Apply(P(Down | Rb), 0);
        f.Apply(P(Rb), 50);
        Assert.Null(f.PendingUntil);
        Assert.Equal(None, f.Apply(P(Rb), 5000).Buttons);
    }

    [Fact]
    public void StickyPromotionTurnsAStuckGhostRealWhenEnabled()
    {
        var (f, ev) = New(x => x.StickyPromoteMs = 200);
        f.Apply(P(Down | Rb), 0);
        Assert.Equal(None, f.Apply(P(Rb), 50).Buttons);          // ↓ up, contact stays closed
        Assert.Equal(250, f.PendingUntil);
        Assert.Equal(None, f.Apply(P(Rb), 249).Buttons);
        Assert.Equal(Rb, f.Apply(P(Rb), 250).Buttons);           // promoted: the user is really holding RB
        Assert.Contains(ev, e => e.Verdict == GhostVerdict.GhostPromoted);
        Assert.Equal(None, f.Apply(P(None), 400).Buttons);
    }

    // ---------- 5.0.3: cases measured in the user's logs ----------

    /// <summary>The user presses RB and the controller adds a ↓ blip (0–4 ms): the RB press must reach the game.</summary>
    [Theory]
    [InlineData(0, 41)]
    [InlineData(1, 172)]
    [InlineData(4, 154)]
    [InlineData(1, 7551)]
    public void RbPressedWithADownBlipReachesTheGame(int blip, int after)
    {
        var (f, ev) = New();
        f.Apply(P(Down | Rb), 1000);
        long up = 1000 + Math.Max(1, blip);
        f.Apply(P(Rb), up);
        Assert.Equal(up + GhostFilter.DefaultPromoteMs, f.PendingUntil);
        Assert.Equal(Rb, f.Apply(P(Rb), f.PendingUntil!.Value).Buttons);  // at most 12 ms after the press
        Assert.Equal(Rb, f.Apply(P(Rb), up + after - 1).Buttons);
        Assert.Equal(None, f.Apply(P(None), up + after).Buttons);
        Assert.Equal(1, f.Promoted);
        Assert.Equal(up + after - 1000, Assert.Single(ev, e => e.Verdict == GhostVerdict.RealEnded).DeltaMs);
    }

    /// <summary>A real ↓ press: RB opens in the same report as ↓ and never shows, at any length.</summary>
    [Theory]
    [InlineData(52)]
    [InlineData(120)]
    [InlineData(7548)]
    public void ARealDownPressNeverShowsRb(int held)
    {
        var (f, _) = New();
        for (int t = 0; t < held; t++) Assert.Equal(Down, f.Apply(P(Down | Rb), t).Buttons);
        for (int t = held; t < held + 50; t++) Assert.Equal(None, f.Apply(P(None), t).Buttons);
        Assert.Equal(0, f.Promoted);
    }

    /// <summary>22/12 19:53: the contact opened and closed all through a ↓ hold and each close passed as a real press.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void ABouncingContactStaysHiddenWhileDownIsHeld(int seed)
    {
        var rnd = new Random(seed);
        var (f, ev) = New();
        bool rb = true; int closes = 0;
        for (int t = 0; t < 2866; t++)
        {
            if (t > 60 && rnd.Next(8) == 0) { rb = !rb; if (rb) closes++; }
            Assert.Equal(Down, f.Apply(P(rb ? Down | Rb : Down), t).Buttons);
        }
        Assert.Equal(None, f.Apply(P(None), 2866).Buttons);
        Assert.Equal(closes, f.Bounces);
        Assert.Equal(1, f.Suppressed);
        Assert.Equal(closes, Assert.Single(ev, e => e.Verdict == GhostVerdict.GhostBounced).DeltaMs);
        // the next presses are judged afresh
        f.Apply(P(Rb), 3000);
        Assert.Equal(Rb, f.Apply(P(Rb), 3012).Buttons);
    }

    [Fact]
    public void RbPressedDuringAGhostHoldWorksOnceDownIsReleased()
    {
        var (f, _) = New();
        f.Apply(P(Down | Rb), 0);
        f.Apply(P(Down), 100);
        Assert.Equal(Down, f.Apply(P(Down | Rb), 300).Buttons);
        f.Apply(P(Rb), 400);
        Assert.Equal(Rb, f.Apply(P(Rb), 408).Buttons);
    }

    [Fact]
    public void ResetForgetsThatThisHoldHadAGhost()
    {
        var (f, _) = New();
        f.Apply(P(Down | Rb), 0);
        f.Reset();
        f.Apply(P(Down), 10);
        Assert.Equal(Down | Rb, f.Apply(P(Down | Rb), 100).Buttons);
    }
}
