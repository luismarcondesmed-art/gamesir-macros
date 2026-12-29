using GameSirMacros.Agent;
using GameSirMacros.Core.Domain;
using GameSirMacros.Core.Engine;
using GameSirMacros.Infrastructure.Input;
using GameSirMacros.Infrastructure.Platform;
using GameSirMacros.Infrastructure.Timing;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GameSirMacros.Core.Tests;

/// <summary>5.1: the play just made becomes a macro.</summary>
public class PlayHistoryTests
{
    static PadState Pad(PadButtons b, short lx = 0, byte rt = 0) => new(b, 0, rt, lx, 0, 0, 0);
    static string Text(IEnumerable<MacroStep> steps) => string.Join(" ", steps.Select(s => s.Kind switch
    { StepKind.Tap => $"{s.Button}({s.DurationMs})", StepKind.Wait => $"~{s.DurationMs}", StepKind.Axis => $"{s.Axis}={s.Value}", _ => $"{s.Kind}:{s.Button}" }));

    static PlayHistory Of(params (long T, PadState S)[] states)
    {
        var h = new PlayHistory();
        foreach (var (t, s) in states) h.Add(s, t);
        return h;
    }

    [Fact]
    public void TheLastPlayIsCutAtThePause()
    {
        var h = Of((0, Pad(0)), (100, Pad(PadButtons.Y)), (150, Pad(0)),          // an earlier play
            (3000, Pad(PadButtons.X)), (3060, Pad(0)), (3200, Pad(PadButtons.A)), (3250, Pad(0)),
            (4000, Pad(PadButtons.Back)));
        Assert.Equal("X(60) ~140 A(50)", Text(h.LastPlay(4100)));
    }

    [Fact]
    public void ALongHoldIsNotAPause()
    {
        var h = Of((0, Pad(0)), (100, Pad(PadButtons.B)), (2600, Pad(0)), (2700, Pad(PadButtons.A)), (2750, Pad(0)), (3000, Pad(PadButtons.Back)));
        Assert.Equal("B(2500) ~100 A(50)", Text(h.LastPlay(3000)));
    }

    [Fact]
    public void TheDirectionBeforeTheButtonIsKeptAndTheWalkAfterIsNot()
    {
        var h = Of((0, Pad(0)), (100, Pad(0, short.MaxValue)), (300, Pad(PadButtons.X, short.MaxValue)), (350, Pad(0, short.MaxValue)), (900, Pad(0)),
            (1200, Pad(0, short.MinValue)), (1500, Pad(PadButtons.Back, short.MinValue)));
        Assert.Equal("LeftX=32767 ~200 X(50) LeftX=0", Text(h.LastPlay(1500)));
    }

    [Fact]
    public void TriggersCountAsButtons()
    {
        var h = Of((0, Pad(0)), (100, Pad(0, 0, 255)), (200, Pad(0)), (300, Pad(PadButtons.Back)));
        Assert.Equal("RightTrigger=255 ~100 RightTrigger=0", Text(h.LastPlay(300)));
    }

    [Fact]
    public void NothingDoneOrTooLongAgoGivesNothing()
    {
        Assert.Empty(new PlayHistory().LastPlay(0));
        Assert.Empty(Of((0, Pad(PadButtons.Back))).LastPlay(10));
        Assert.Empty(Of((0, Pad(0)), (10, Pad(0, 9000)), (500, Pad(PadButtons.Back))).LastPlay(500)); // only walking
        Assert.Empty(Of((0, Pad(0)), (100, Pad(PadButtons.A)), (150, Pad(0))).LastPlay(100_000));
    }

    [Fact]
    public void AFullRingStillGivesTheLastPlayAndNeverMoreThanTheLimit()
    {
        var h = new PlayHistory(1000);
        for (int i = 0; i < 25_000; i++) h.Add(Pad(i / 50 % 2 == 0 ? PadButtons.A : 0), i); // tapping without a pause
        var full = h.LastPlay(25_000);
        Assert.InRange(full.Sum(s => s.DurationMs), 700, 1000);
        var big = new PlayHistory();
        for (int i = 0; i < 40_000; i += 10) big.Add(Pad(i / 50 % 2 == 0 ? PadButtons.A : 0), i);
        Assert.InRange(big.LastPlay(40_000).Sum(s => s.DurationMs), 14_000, 15_400);
    }
}

/// <summary>5.1: back buttons in Windows, and a keyboard whose numeric keypad sends the same keys.</summary>
public class WindowsPaddleTests
{
    const int Plus = 0x6B, One = 0x61;

    [Fact]
    public void WhileTypingTheKeypadStaysAKeypad()
    {
        using var k = new LowLevelKeyboardSource(NullLogger<LowLevelKeyboardSource>.Instance);
        Assert.False(k.TakeIdle(Plus, true, false, 100_000)); // not asked for
        k.SetIdleKeys(new[] { Plus });
        long t = 200_000;
        Assert.True(k.TakeIdle(Plus, true, false, t));                                         // alone: the back button
        Assert.False(k.TakeIdle(One, true, false, t + 1000));                                  // 1 …
        Assert.False(k.TakeIdle(Plus, true, false, t + 1500));                                 // … + …
        Assert.False(k.TakeIdle(Plus, false, false, t + 1550));
        Assert.False(k.TakeIdle(Plus, true, false, t + 5000));                                 // still within 4 s of the last +
        Assert.True(k.TakeIdle(Plus, true, false, t + 5000 + LowLevelKeyboardSource.TypingMs + 1));
    }

    [Fact]
    public void KeysSentByProgramsAreNotTyping()
    {
        using var k = new LowLevelKeyboardSource(NullLogger<LowLevelKeyboardSource>.Instance);
        k.SetIdleKeys(new[] { Plus });
        k.TakeIdle(0xAF, true, true, 100_000); // the volume key this app sends
        Assert.True(k.TakeIdle(Plus, true, false, 100_010));
    }

    [Fact]
    public void EveryActionButNoneHasKeys()
    {
        foreach (var a in Enum.GetValues<PaddleAction>()) Assert.Equal(a == PaddleAction.None, WindowsActions.KeysFor(a).Length == 0);
    }

    [Fact]
    public void UnknownActionsFromAFileBecomeNone()
    {
        var w = new WindowsPaddleSettings { L4 = (PaddleAction)99 };
        w.Normalize();
        Assert.Equal(PaddleAction.None, w.L4);
        Assert.Equal(PaddleAction.VolumeUp, w.For(BackButton.R4));
        w.Enabled = false;
        Assert.Equal(PaddleAction.None, w.For(BackButton.R4));
    }
}

/// <summary>5.1: waiting for a report or the clock.</summary>
public class ReportWaitTests
{
    [Fact]
    public void TheWaitEndsByReportTimeOrCancel()
    {
        var d = new HighResolutionDelay();
        using var report = new ManualResetEvent(true);
        using var cts = new CancellationTokenSource();
        Assert.Equal(1, d.WaitTicksOr(report, 10_000_000, cts.Token));
        report.Reset();
        Assert.Equal(0, d.WaitTicksOr(report, 10_000, cts.Token));
        cts.Cancel();
        Assert.Equal(-1, d.WaitTicksOr(report, 10_000, cts.Token));
    }

    [Theory]
    [InlineData(@"\\?\HID#VID_3537&PID_6701&MI_00&IG_00#a&1&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}", true)]
    [InlineData(@"\\?\hid#vid_3537&pid_100a&ig_00#a#{4d1e55b2}", true)]
    [InlineData(@"\\?\HID#VID_3537&PID_6701&MI_01&COL03#a#{4d1e55b2}", false)] // the vendor and keyboard collections are never opened
    [InlineData(@"\\?\HID#VID_045E&PID_028E&IG_00#a#{4d1e55b2}", false)]       // the virtual pad
    public void OnlyTheGamepadCollectionIsListenedTo(string path, bool listen) => Assert.Equal(listen, HidReportSignal.IsController(path));

    [Fact]
    public void WithoutTheDeviceThereIsAReasonAndNoCrash()
    {
        Assert.Null(HidReportSignal.TryOpen(_ => false, out var why));
        Assert.NotEmpty(why);
    }
}

public sealed partial class AgentLifecycleTests
{
    [Fact]
    public void ViewAndTheSamePaddleTwiceKeepsThePlayAndItCanBeUndone()
    {
        var (rt, keys, pad, _) = Make();
        using (rt)
        {
            int result = 99;
            rt.PadRecording += (_, n) => result = n;
            pad.Connect(true);
            pad.Send(PadState.Neutral with { LeftX = 100 });
            pad.Send(new PadState(PadButtons.X, 0, 0, 0, 0, 0, 0)); Thread.Sleep(40);
            pad.Send(PadState.Neutral); Thread.Sleep(40);
            pad.Send(new PadState(PadButtons.B, 0, 0, 0, 0, 0, 0)); Thread.Sleep(40);
            pad.Send(PadState.Neutral);
            pad.Send(new PadState(PadButtons.Back, 0, 0, 0, 0, 0, 0));
            int l4 = rt.Settings.Triggers.L4;
            keys.Key(l4, true); keys.Key(l4, false); keys.Key(l4, true); keys.Key(l4, false);
            pad.Send(PadState.Neutral);
            Assert.False(rt.IsPadRecording);
            Assert.False(rt.IsRecording);
            var steps = rt.Settings.Active[BackButton.L4].Macro.Steps;
            Assert.Equal(new[] { PadButtons.X, PadButtons.B }, steps.Where(s => s.Kind == StepKind.Tap).Select(s => s.Button));
            Assert.Equal(steps.Count, result);
            Assert.Equal(BackButton.L4, rt.CanUndoRecording);
            rt.UndoRecording();
            Assert.Null(rt.CanUndoRecording);
            Assert.Equal(PadButtons.A, Assert.Single(rt.Settings.Active[BackButton.L4].Macro.Steps).Button);
        }
    }

    [Fact]
    public void WithNoPlayTheMacroIsKept()
    {
        var (rt, keys, pad, _) = Make();
        using (rt)
        {
            pad.Connect(true);
            pad.Send(new PadState(PadButtons.Back, 0, 0, 0, 0, 0, 0));
            int l4 = rt.Settings.Triggers.L4;
            keys.Key(l4, true); keys.Key(l4, false); keys.Key(l4, true); keys.Key(l4, false);
            pad.Send(PadState.Neutral);
            Assert.False(rt.IsPadRecording);
            Assert.Single(rt.Settings.Active[BackButton.L4].Macro.Steps);
            Assert.Null(rt.CanUndoRecording);
        }
    }

    [Fact]
    public void OutsideGamesPaddlesActInWindowsOnlyWithTheControllerOn()
    {
        var sent = new List<PaddleAction>();
        var (rt, keys, pad, _) = Make(onlyInGames: true, windows: sent);
        using (rt)
        {
            Assert.Empty(keys.Idle);
            pad.Connect(true);
            Assert.Equal(4, keys.Idle.Count);
            keys.Key(rt.Settings.Triggers.L4, true); keys.Key(rt.Settings.Triggers.L4, false);
            Assert.Equal(new[] { PaddleAction.PlayPause }, sent);
            Assert.Empty(rt.Engine.ActiveRuns());
            keys.Key(rt.Settings.Triggers.R4, true); // held: the volume keeps rising until it is let go
            Wait.Until(() => { lock (dir) return sent.Count >= 4; });
            keys.Key(rt.Settings.Triggers.R4, false);
            Thread.Sleep(150);
            int n; lock (dir) n = sent.Count;
            Thread.Sleep(300);
            lock (dir) Assert.Equal(n, sent.Count);
            pad.Connect(false);
            Assert.Empty(keys.Idle);
        }
    }
}
