using System.Collections.Concurrent;
using GameSirMacros.Core.Abstractions;
using GameSirMacros.Core.Engine;
using GameSirMacros.Infrastructure.Input;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GameSirMacros.Core.Tests;

/// <summary>4.2.1: back-button keys (L4/L5/R4/R5) — lost releases, keys the hook misses, quick return to a game.</summary>
public class V421Tests
{
    const int NumPlus = 0x6B, NumSlash = 0x6F;

    // ---------- a held key whose release was lost is let go without waiting for the next press ----------

    [Fact]
    public void ARepeatingKeyThatFallsSilentIsReleased()
    {
        var t = new KeyEdgeTracker();
        Assert.Equal(KeyEdge.Down, t.OnEvent(NumPlus, true, 0));
        Assert.Empty(t.StaleHeld(900));                      // first repeat not due yet: still held
        Assert.Equal(KeyEdge.None, t.OnEvent(NumPlus, true, 500));
        Assert.Equal(KeyEdge.None, t.OnEvent(NumPlus, true, 533));
        Assert.Empty(t.StaleHeld(1400));                     // 867 ms of silence: could still be held
        Assert.Equal(new[] { NumPlus }, t.StaleHeld(1600));  // repeats stopped > 1 s ago: released
        Assert.False(t.IsDown(NumPlus));
        Assert.Equal(1, t.LostReleases);
        Assert.Equal(KeyEdge.Down, t.OnEvent(NumPlus, true, 2000)); // the next press is a clean press
    }

    [Fact]
    public void AKeyThatNeverRepeatedIsNeverGuessedReleased()
    {
        // Keys sent by software (Nexus SendInput) have no auto-repeat: a long hold must stay held.
        var t = new KeyEdgeTracker();
        t.OnEvent(NumPlus, true, 0);
        Assert.Empty(t.StaleHeld(60_000));
        Assert.True(t.IsDown(NumPlus));
        Assert.Equal(KeyEdge.Up, t.OnEvent(NumPlus, false, 61_000));
    }

    [Fact]
    public void AReleasedKeyIsNotReportedStale()
    {
        var t = new KeyEdgeTracker();
        t.OnEvent(NumPlus, true, 0); t.OnEvent(NumPlus, true, 500); t.OnEvent(NumPlus, false, 520);
        Assert.Empty(t.StaleHeld(5000));
        Assert.Equal(0, t.LostReleases);
    }

    // ---------- Raw Input: a watched controller key the hook missed is delivered once ----------

    static (LowLevelKeyboardSource Src, BlockingCollection<KeyEventArgs> Edges, BlockingCollection<(int, bool, bool)> Passed) Source(params int[] watched)
    {
        var src = new LowLevelKeyboardSource(NullLogger<LowLevelKeyboardSource>.Instance);
        var edges = new BlockingCollection<KeyEventArgs>();
        var passed = new BlockingCollection<(int, bool, bool)>();
        src.KeyChanged += (_, e) => edges.Add(e);
        src.ControllerKeyPassed += (vk, down, missed) => passed.Add((vk, down, missed));
        src.SetWatchedKeys(watched);
        src.StartDispatcher();
        return (src, edges, passed);
    }

    static KeyEventArgs Next(BlockingCollection<KeyEventArgs> q) { Assert.True(q.TryTake(out var e, 2000), "no edge"); return e!; }

    [Fact]
    public void KeysStillArriveAfterTheDispatcherIsReplaced()
    {
        var (src, edges, _) = Source(NumPlus);
        using var owner = src;
        for (int i = 0; i < 20; i++)
        {
            Thread.Sleep(5);         // the current dispatcher is asleep, waiting
            src.StartDispatcher();   // what Recover does
            src.OnControllerKey(NumPlus, true);
            Assert.True(Next(edges).IsDown);
            src.OnControllerKey(NumPlus, false);
            Assert.False(Next(edges).IsDown);
        }
    }

    [Fact]
    public void AWatchedKeyTheHookMissedIsDeliveredFromRawInput()
    {
        var (src, edges, passed) = Source(NumPlus);
        using var owner = src;
        src.OnControllerKey(NumPlus, true);
        src.OnControllerKey(NumPlus, true);   // auto-repeat: nothing new
        src.OnControllerKey(NumPlus, false);
        var down = Next(edges); var up = Next(edges);
        Assert.True(down.IsDown); Assert.Equal("Raw Input", down.Via);
        Assert.False(up.IsDown);
        Assert.False(edges.TryTake(out _, 200));
        Assert.Equal(2, src.HookMisses);
        Assert.True(passed.TryTake(out var p, 2000)); Assert.Equal((NumPlus, true, true), p);
    }

    [Fact]
    public void AnEdgeTheHookAlreadyReportedIsNotReportedAgain()
    {
        var (src, edges, _) = Source(NumPlus);
        using var _d = src;
        Assert.Equal(KeyEdge.Down, src.Tracker.OnEvent(NumPlus, true, Environment.TickCount64)); // the hook took the press
        src.OnControllerKey(NumPlus, false); // ...and missed only the release: Raw Input supplies it
        var up = Next(edges);
        Assert.False(up.IsDown); Assert.Equal("Raw Input", up.Via);
        Assert.False(edges.TryTake(out _, 200));
        Assert.Equal(1, src.HookMisses);
    }

    [Fact]
    public void AnUnwatchedControllerKeyIsReportedOnceAndNotDelivered()
    {
        var (src, edges, passed) = Source(); // outside a game nothing is watched
        using var owner = src;
        src.OnControllerKey(NumSlash, true);
        src.OnControllerKey(NumSlash, true);  // auto-repeat
        src.OnControllerKey(NumSlash, false);
        src.OnControllerKey(NumSlash, true);  // a second press
        Assert.True(passed.TryTake(out var a, 2000)); Assert.Equal((NumSlash, true, false), a);
        Assert.True(passed.TryTake(out var b, 2000)); Assert.Equal((NumSlash, true, false), b);
        Assert.False(passed.TryTake(out _, 200));
        Assert.False(edges.TryTake(out _, 100));
        Assert.Equal(0, src.HookMisses);
    }

    [Fact]
    public void ControllerDevicePathsAreRecognised()
    {
        Assert.True(ControllerKeyboardWatcher.IsControllerDevice(@"\\?\HID#VID_3537&PID_6701&MI_01&Col01#a&1cbc93ce&0&0000#{884b96c3-56ef-11d1-bc8c-00a0c91405dd}"));
        Assert.False(ControllerKeyboardWatcher.IsControllerDevice(@"\\?\HID#VID_1532&PID_0214&MI_00#8&168a4c86&0&0000#{884b96c3-56ef-11d1-bc8c-00a0c91405dd}"));
        Assert.False(ControllerKeyboardWatcher.IsControllerDevice(null));
    }

    // ---------- returning to a game opens the back buttons at once ----------

    [Fact]
    public void ReturningToARecentGameIsImmediate()
    {
        var g = new GameGate { EnterDelayMs = 800, LeaveDelayMs = 1500 };
        Assert.False(g.Update(0, true, "larp.exe"));
        Assert.True(g.Update(800, true, "larp.exe"));          // first time: waits the enter delay
        Assert.False(g.Update(10_000, false, "chrome.exe"));
        Assert.True(g.Update(11_500, false, "chrome.exe"));    // left the game
        Assert.True(g.Update(20_000, true, "larp.exe"));       // back: no delay
        Assert.True(g.Active);
        Assert.Equal("larp.exe", g.Game);
    }

    [Fact]
    public void ANewGameStillWaitsAndAnOldOneExpires()
    {
        var g = new GameGate { EnterDelayMs = 800, LeaveDelayMs = 1500, RecentGameMs = 60_000 };
        g.Update(0, true, "a.exe"); g.Update(800, true, "a.exe");
        g.Update(1000, false, "explorer.exe"); g.Update(2500, false, "explorer.exe");
        Assert.False(g.Update(3000, true, "b.exe"));           // another game: the usual delay
        Assert.False(g.Update(3100, false, "explorer.exe"));
        Assert.False(g.Update(100_000, true, "a.exe"));        // a.exe left too long ago
        Assert.True(g.Update(100_800, true, "a.exe"));
    }

    [Fact]
    public void AUserRuleRemovesTheQuickReturn()
    {
        var g = new GameGate { EnterDelayMs = 800, LeaveDelayMs = 1500 };
        g.Force(true, "a.exe", "regra");
        g.Force(false, "a.exe", "nunca é jogo");
        Assert.False(g.Update(5000, true, "a.exe"));
    }
}
