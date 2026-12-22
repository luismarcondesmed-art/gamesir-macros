using GameSirMacros.Core.Domain;
using GameSirMacros.Core.Engine;
using GameSirMacros.Infrastructure.Helper;
using GameSirMacros.Infrastructure.Input;
using GameSirMacros.Infrastructure.Persistence;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GameSirMacros.Core.Tests;

/// <summary>4.2: input path (lost key releases, output thread, polling floor) and reliability (settings, watchdog).</summary>
public class V42Tests
{
    // ---------- keyboard: a lost key-up must not leave a back button dead ----------

    [Fact]
    public void KeyTrackerReportsPressAndReleaseAndIgnoresAutoRepeat()
    {
        var t = new KeyEdgeTracker();
        Assert.Equal(KeyEdge.Down, t.OnEvent(0x6F, true, 0));
        Assert.Equal(KeyEdge.None, t.OnEvent(0x6F, true, 500));   // auto-repeat (first repeat after the delay)
        Assert.Equal(KeyEdge.None, t.OnEvent(0x6F, true, 533));
        Assert.Equal(KeyEdge.Up, t.OnEvent(0x6F, false, 600));
        Assert.Equal(KeyEdge.None, t.OnEvent(0x6F, false, 700));  // release of a key not held
        Assert.Equal(0, t.LostReleases);
    }

    [Fact]
    public void KeyTrackerTurnsAPressAfterALostReleaseIntoReleaseThenPress()
    {
        var t = new KeyEdgeTracker();
        t.OnEvent(0x6F, true, 0);                                 // release never arrives (hook dropped, sleep…)
        Assert.Equal(KeyEdge.UpThenDown, t.OnEvent(0x6F, true, 5000));
        Assert.Equal(1, t.LostReleases);
        Assert.Equal(KeyEdge.Up, t.OnEvent(0x6F, false, 5100));
    }

    [Fact]
    public void KeyTrackerReleasesOnlyTheChosenKeys()
    {
        var t = new KeyEdgeTracker();
        t.OnEvent(1, true, 0); t.OnEvent(2, true, 0);
        Assert.Equal(new[] { 1 }, t.Release(vk => vk == 1));
        Assert.False(t.IsDown(1));
        Assert.True(t.IsDown(2));
        Assert.Equal(KeyEdge.Down, t.OnEvent(1, true, 10));       // next press is a real press, not a repeat
    }

    [Fact]
    public void ReleasingAllHeldKeysStopsAWhileHeldMacro()
    {
        // what sleep / leaving a game does: the release edge reaches the engine, which stops the macro
        var mixer = new PadMixer();
        var engine = new MacroEngine(mixer, new FastDelay(1));
        var p = Profile.CreateDefault("P");
        var b = p[BackButton.L4];
        b.Enabled = true;
        b.Macro.Mode = MacroMode.Turbo;
        b.Macro.Steps = new() { MacroStep.Tap(PadButtons.A, 5), MacroStep.Wait(5) };
        engine.Load(p);
        engine.OnTrigger(BackButton.L4, true);
        Assert.True(SpinUntil(() => engine.IsRunning(BackButton.L4)));
        engine.OnTrigger(BackButton.L4, false);
        Assert.True(SpinUntil(() => !engine.IsRunning(BackButton.L4)));
        Assert.True(SpinUntil(() => mixer.OverlayButtons == PadButtons.None));
    }

    static bool SpinUntil(Func<bool> ok, int ms = 2000) => SpinWait.SpinUntil(ok, ms);

    // ---------- output thread ----------

    [Fact]
    public void OutputPumpSubmitsEveryStateInOrder()
    {
        var seen = new List<PadButtons>();
        using var pump = new OutputPump(s => { lock (seen) seen.Add(s.Buttons); });
        var expected = new List<PadButtons>();
        for (int i = 0; i < 200; i++)
        {
            var b = (i % 2 == 0) ? PadButtons.A : PadButtons.None; // a 1-sample tap must not be merged away
            expected.Add(b);
            pump.Post(PadState.Neutral with { Buttons = b });
        }
        Assert.True(pump.Drain());
        lock (seen) Assert.Equal(expected, seen);
        Assert.Equal(0, pump.Collapsed);
    }

    [Fact]
    public void OutputPumpNeverBlocksTheCallerAndCollapsesOnlyAHugeBacklog()
    {
        using var gate = new ManualResetEventSlim(false);
        var seen = new List<PadButtons>();
        using var pump = new OutputPump(s => { gate.Wait(5000); lock (seen) seen.Add(s.Buttons); });
        var sw = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < OutputPump.MaxBacklog + 50; i++) pump.Post(PadState.Neutral with { Buttons = i == OutputPump.MaxBacklog + 49 ? PadButtons.B : PadButtons.A });
        Assert.True(sw.ElapsedMilliseconds < 500, "Post must not wait for the driver");
        Assert.True(SpinUntil(() => pump.BusyMs > 0 || pump.Backlog > 0));
        gate.Set();
        Assert.True(pump.Drain(3000));
        Assert.True(pump.Collapsed > 0);
        lock (seen) Assert.Equal(PadButtons.B, seen[^1]);        // the newest state always gets through
    }

    [Fact]
    public void OutputPumpSurvivesADriverError()
    {
        int calls = 0, errors = 0;
        using var pump = new OutputPump(_ => { if (Interlocked.Increment(ref calls) == 1) throw new InvalidOperationException("driver"); }, _ => Interlocked.Increment(ref errors));
        pump.Post(PadState.Neutral);
        pump.Post(PadState.Neutral);
        Assert.True(pump.Drain());
        Assert.Equal(2, calls);
        Assert.Equal(1, errors);
    }

    // ---------- polling: never slow in a game ----------

    [Theory]
    [InlineData(false, false, 0, 4)]
    [InlineData(true, false, 100, 1)]          // fast mode, in use: 1000 Hz
    [InlineData(true, false, 1000, 4)]
    [InlineData(false, false, 11_000, 8)]      // outside games, untouched: slows down…
    [InlineData(false, false, 61_000, 16)]
    [InlineData(false, false, 301_000, 33)]
    [InlineData(false, true, 11_000, 4)]       // …but never in a game
    [InlineData(false, true, 301_000, 4)]
    [InlineData(true, true, 301_000, 1)]       // fast mode in a game: 1000 Hz even at rest (5.0-b)
    [InlineData(true, true, 1000, 1)]
    public void PollPeriodNeverExceeds4MsInAGame(bool fast, bool inGame, long stillMs, int expected)
        => Assert.Equal(expected, XInputPhysicalPad.PeriodFor(connected: true, fast, inGame, stillMs));

    [Fact]
    public void NoControllerIsScannedTwiceASecond() => Assert.Equal(500, XInputPhysicalPad.PeriodFor(false, true, true, 0));

    // ---------- settings: atomic save, backups, automatic restore ----------

    static string TempDir()
    {
        var d = Path.Combine(Path.GetTempPath(), "gsm-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }

    static JsonSettingsStore Store(string dir) => new(NullLogger<JsonSettingsStore>.Instance, dir);

    [Fact]
    public void SaveIsAtomicAndKeepsThePreviousVersionAsBackup()
    {
        var dir = TempDir();
        try
        {
            var store = Store(dir);
            var s = AppSettings.CreateDefault();
            s.Profiles[0].Name = "um";
            store.Save(s);
            s.Profiles[0].Name = "dois";
            store.Save(s);
            Assert.False(File.Exists(store.Location + ".tmp"));
            Assert.Equal("dois", Store(dir).Load().Profiles[0].Name);
            Assert.Contains("\"um\"", File.ReadAllText(store.Location + ".bak"));
            store.Save(s);                                        // third save: .bak existed, so it is copied to .bak2
            Assert.True(File.Exists(store.Location + ".bak2"));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void CorruptSettingsAreRestoredFromTheNewestGoodBackupAndTheBackupSurvivesTheNextSave()
    {
        var dir = TempDir();
        try
        {
            var store = Store(dir);
            var s = AppSettings.CreateDefault();
            s.Profiles[0].Name = "bom";
            store.Save(s);
            store.Save(s);                                         // .bak = "bom"
            File.WriteAllText(store.Location, "{ \"Profiles\": [ { \"Name\": ");  // power loss mid-write (pre-4.2) / disk error
            var loaded = Store(dir).Load();
            Assert.Equal("bom", loaded.Profiles[0].Name);
            Assert.Single(Directory.GetFiles(dir, "settings.json.corrompido-*"));
            // the main file is good again, so saving now cannot push the corrupt copy over the good backup
            Store(dir).Save(loaded);
            Assert.Equal("bom", Store(dir).Load().Profiles[0].Name);
            Assert.Contains("\"bom\"", File.ReadAllText(store.Location + ".bak"));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void OlderBackupIsUsedWhenTheNewerOnesAreBroken()
    {
        var dir = TempDir();
        try
        {
            var store = Store(dir);
            var s = AppSettings.CreateDefault();
            s.Profiles[0].Name = "antigo";
            File.WriteAllText(store.Location + ".bak3", JsonSettingsStore.Serialize(s));
            File.WriteAllText(store.Location, "lixo");
            File.WriteAllText(store.Location + ".bak", "");
            var loaded = Store(dir);
            Assert.Equal("antigo", loaded.Load().Profiles[0].Name);
            Assert.Equal("settings.json.bak3", loaded.LoadedFrom);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void NoFilesGiveDefaults()
    {
        var dir = TempDir();
        try
        {
            var store = Store(dir);
            Assert.NotNull(store.Load());
            Assert.Equal("padrão", store.LoadedFrom);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void SettingsFrom41MigrateWithoutLosingAnything()
    {
        // a 4.1 file: every option set away from its default must survive load → save → load
        var s = AppSettings.CreateDefault();
        s.LastRunVersion = "4.1.0";
        s.FixGhostRbOnDpadDown = false;
        s.GhostRbStrict = true;
        s.FastPolling = true;
        s.GameDetection.OnlyInGames = false;
        s.GameDetection.SetRule("jogo.exe", true);
        s.Haptics.Intensity = 120;
        s.Profiles[2].Name = "Meu perfil";
        s.Profiles[2][BackButton.R5].Enabled = true;
        s.Profiles[2][BackButton.R5].Macro.Steps = new() { MacroStep.Tap(PadButtons.Y, 40) };
        var json = JsonSettingsStore.Serialize(s);
        var back = JsonSettingsStore.Deserialize(JsonSettingsStore.Serialize(JsonSettingsStore.Deserialize(json)));
        Assert.Equal(JsonSettingsStore.Serialize(JsonSettingsStore.Deserialize(json)), JsonSettingsStore.Serialize(back));
        Assert.False(back.FixGhostRbOnDpadDown);
        Assert.True(back.GhostRbStrict);
        Assert.True(back.FastPolling);
        Assert.False(back.GameDetection.OnlyInGames);
        Assert.Equal(120, back.Haptics.Intensity);
        Assert.Equal("Meu perfil", back.Profiles[2].Name);
        Assert.Equal(PadButtons.Y, back.Profiles[2][BackButton.R5].Macro.Steps[0].Button);
    }

    // ---------- helper service watchdog ----------

    [Fact]
    public void AgentIsReopenedAtMost3TimesIn5Minutes()
    {
        var r = new AgentRelauncher(@"C:\nao\existe\GameSirMacros.Agent.exe", _ => { });
        var t0 = new DateTime(2026, 12, 15, 10, 0, 0, DateTimeKind.Utc);
        Assert.True(r.TryReserve(t0));
        Assert.True(r.TryReserve(t0.AddSeconds(30)));
        Assert.True(r.TryReserve(t0.AddMinutes(1)));
        Assert.False(r.TryReserve(t0.AddMinutes(2)));              // 4th in 5 minutes: give up
        Assert.False(r.TryReserve(t0.AddMinutes(4)));
        Assert.True(r.TryReserve(t0.AddMinutes(5).AddSeconds(31))); // the first two fell out of the window
    }
}

