using System.Diagnostics;
using System.Text;
using GameSirMacros.Agent;
using GameSirMacros.Core.Abstractions;
using GameSirMacros.Core.Domain;
using GameSirMacros.Core.Engine;
using GameSirMacros.Infrastructure.Input;
using GameSirMacros.Infrastructure.Ipc;
using GameSirMacros.Infrastructure.Persistence;
using GameSirMacros.Infrastructure.Platform;
using Microsoft.Extensions.Logging.Abstractions;

namespace GameSirMacros.Core.Tests;

public class OverlayTests
{
    static readonly OverlayInput Basic = new() { Profile = "Perfil 1", Game = "Hades" };

    [Theory]
    [InlineData(OverlayPosition.TopRight, 3440 - 200 - 14, 14)]
    [InlineData(OverlayPosition.TopLeft, 14, 14)]
    [InlineData(OverlayPosition.BottomRight, 3440 - 200 - 14, 1440 - 30 - 14)]
    [InlineData(OverlayPosition.BottomLeft, 14, 1440 - 30 - 14)]
    [InlineData(OverlayPosition.TopCenter, 1620, 14)]
    public void EachPositionIsInItsCorner(OverlayPosition where, int x, int y) =>
        Assert.Equal((x, y), OverlayModel.Place(where, 0, 0, 3440, 1440, 200, 30, 14));

    [Fact]
    public void SecondMonitorToTheLeftAndHugePanelStayInside()
    {
        Assert.Equal((-1920 + 14, 200 + 14), OverlayModel.Place(OverlayPosition.TopLeft, -1920, 200, 1920, 1080, 200, 30, 14));
        Assert.Equal((0, 0), OverlayModel.Place(OverlayPosition.BottomRight, 0, 0, 100, 20, 300, 60, 14));
    }

    [Fact]
    public void CompactShowsOneLineWithTheMostImportantThing()
    {
        Assert.Equal("Perfil 1", OverlayModel.Compact(Basic).Title);
        Assert.Empty(OverlayModel.Compact(Basic).Lines);
        Assert.Equal(OverlayTone.Ok, OverlayModel.Compact(Basic).Tone);
        var paused = Basic with { MacrosEnabled = false };
        Assert.Equal(("Macros pausadas", OverlayTone.Waiting), (OverlayModel.Compact(paused).Title, OverlayModel.Compact(paused).Tone));
        var alert = paused with { Alert = "Controle no modo Xbox" };
        Assert.Equal(("Controle no modo Xbox", OverlayTone.Alert), (OverlayModel.Compact(alert).Title, OverlayModel.Compact(alert).Tone));
        Assert.Equal("Gravando", OverlayModel.Compact(alert with { Recording = true }).Title);
        Assert.True(OverlayModel.Compact(Basic with { Profile = new string('x', 200) }).Title.Length <= 44);
    }

    [Fact]
    public void DetailedListsGameShiftAndMacros()
    {
        var v = OverlayModel.Detailed(Basic with { Shift = BackButton.L4, ShiftHeld = true, Running = new[] { "R4: Turbo" } });
        Assert.Equal(new[] { "Jogo: Hades", "Camada Shift ativa (L4)", "▶ R4: Turbo" }, v.Lines);
        Assert.True(v.SameAs(OverlayModel.Detailed(Basic with { Shift = BackButton.L4, ShiftHeld = true, Running = new[] { "R4: Turbo" } })));
        Assert.False(v.SameAs(OverlayModel.Detailed(Basic)));
    }

    [Fact]
    public void OldSettingsGetTheNewDefaultsAndBadValuesAreRepaired()
    {
        var s = JsonSettingsStore.Deserialize("{\"SchemaVersion\":4,\"OverlayEnabled\":true}");
        Assert.Equal((OverlayPosition.BottomLeft, 70, false), (s.OverlayPosition, s.OverlayOpacity, s.OverlayDetailed));
        s.OverlayOpacity = 3; s.OverlayPosition = (OverlayPosition)99;
        s.Normalize();
        Assert.Equal((OverlayPosition.BottomLeft, 40), (s.OverlayPosition, s.OverlayOpacity));
    }
}

public class PipeRobustnessTests
{
    [Theory]
    [InlineData("{\"op\":\"apply\",\"id\":7,\"data\":\"meio de uma confi")] // the window died while sending
    [InlineData("isto não é JSON\n")]
    [InlineData("{\"id\":1}\n")]
    [InlineData("[]\n")]
    public void BrokenMessageEndsTheConnectionInsteadOfTheProcess(string wire)
    {
        using var ch = new PipeChannel(new MemoryStream(Encoding.UTF8.GetBytes(wire)));
        Assert.Null(ch.Read());
    }

    [Fact]
    public void GoodMessageIsStillRead()
    {
        using var ch = new PipeChannel(new MemoryStream(Encoding.UTF8.GetBytes("{\"op\":\"profile\",\"id\":3,\"data\":2}\n")));
        var m = ch.Read()!;
        Assert.Equal(("profile", 3, 2), (m.Op, m.Id, m.Data.GetInt32()));
    }
}

public sealed class SettingsFileInUseTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "gsm-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(dir, true); } catch { } }

    JsonSettingsStore StoreWith(string name)
    {
        var store = new JsonSettingsStore(NullLogger<JsonSettingsStore>.Instance, dir);
        var s = AppSettings.CreateDefault();
        s.Profiles[0].Name = "antigo"; store.Save(s);
        s.Profiles[0].Name = name; store.Save(s);
        return store;
    }

    [Fact]
    public void FileHeldForAMomentIsReadWhenItIsFree()
    {
        var store = StoreWith("novo");
        var held = new FileStream(store.Location, FileMode.Open, FileAccess.Read, FileShare.None);
        var free = new Thread(() => { Thread.Sleep(300); held.Dispose(); }); // its own thread: the pool is busy with other tests
        free.Start();
        Assert.Equal("novo", store.Load().Profiles[0].Name);
        free.Join();
    }

    [Fact]
    public void FileHeldForLongIsNotReplacedNorCalledCorrupt()
    {
        var store = StoreWith("novo");
        using (new FileStream(store.Location, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Equal("antigo", store.Load().Profiles[0].Name); // the backup, for now
        Assert.Empty(Directory.GetFiles(dir, "*.corrompido-*"));
        Assert.Equal("novo", store.Load().Profiles[0].Name);
    }
}

/// <summary>The whole agent without a real controller, driver or keyboard hook.</summary>
[CollectionDefinition("agente", DisableParallelization = true)] public class AgentCollection { }

[Collection("agente")]
public sealed partial class AgentLifecycleTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "gsm-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(dir, true); } catch { } }

    sealed class FakeKeys : IKeyTriggerSource
    {
        readonly HashSet<int> held = new();
        public bool IsRunning { get; private set; }
        public void Start() => IsRunning = true;
        public void SetWatchedKeys(IReadOnlyCollection<int> keys) { }
        public IReadOnlyCollection<int> Idle { get; private set; } = Array.Empty<int>();
        public void SetIdleKeys(IReadOnlyCollection<int> keys) => Idle = keys;
        public void Key(int vk, bool down) { if (down) held.Add(vk); else held.Remove(vk); KeyChanged?.Invoke(this, new KeyEventArgs(vk, down)); }
        public void ReleaseAll() { foreach (var vk in held.ToArray()) Key(vk, false); }
        public event EventHandler<KeyEventArgs>? KeyChanged;
        public Task<int?> CaptureNextKeyAsync(TimeSpan timeout, CancellationToken token) => Task.FromResult<int?>(null);
        public long EventsSeen => 0;
        public DateTime? LastSeen(int virtualKey) => null;
        public KeySignal? LastKey => null;
        public void Dispose() => IsRunning = false;
    }

    sealed class FakePad : IPhysicalPad
    {
        public bool IsConnected { get; private set; }
        public int? Slot => IsConnected ? 0 : null;
        public PadState State { get; private set; }
        public void Start() { }
        public void ExcludeSlot(int? slot) { }
        public void SetRumble(byte large, byte small) { }
        public IReadOnlyList<PadState?> ReadAllSlots() => new PadState?[] { null, new PadState(PadButtons.None, 37, 91, 0, 0, 0, 0), null, null };
        public PadStats Stats => default;
        public bool FastPolling { get; set; }
        public string? Battery => null;
        public event EventHandler<PadState>? StateChanged;
        public event EventHandler<PadConnectionInfo>? ConnectionChanged;
        public void Connect(bool on) { IsConnected = on; ConnectionChanged?.Invoke(this, new PadConnectionInfo { Connected = on, Slot = Slot }); }
        public void Send(PadState s) { State = s; StateChanged?.Invoke(this, s); }
        public void Dispose() { }
    }

    sealed class FakeVirtual : IVirtualPad
    {
        public VirtualPadStatus Status { get; private set; } = VirtualPadStatus.Disconnected;
        public string? LastError => null;
        public int? UserIndex => 1;
        public bool Connect() { Status = VirtualPadStatus.Connected; StatusChanged?.Invoke(this, Status); return true; }
        public void Disconnect() { Status = VirtualPadStatus.Disconnected; StatusChanged?.Invoke(this, Status); }
        public void Submit(in PadState state) { }
        public long ReportsSent => 0;
        public double AvgSubmitMicros => 0;
        public double MaxSubmitMicros => 0;
        public event EventHandler<VirtualPadStatus>? StatusChanged;
        public event EventHandler<RumbleEventArgs>? Rumble { add { } remove { } }
        public void Dispose() => Disconnect();
    }

    (AgentRuntime, FakeKeys, FakePad, FakeVirtual) Make(bool onlyInGames = false, List<PaddleAction>? windows = null)
    {
        var store = new JsonSettingsStore(NullLogger<JsonSettingsStore>.Instance, dir);
        var s = AppSettings.CreateDefault();
        s.GameDetection.OnlyInGames = onlyInGames;
        s.Haptics.Enabled = false;
        var l4 = s.Profiles[0][BackButton.L4];
        l4.Enabled = true;
        l4.Macro = new Macro { Name = "segurar", Mode = MacroMode.WhileHeld, Steps = { MacroStep.Tap(PadButtons.A, 20) } };
        store.Save(s);
        var keys = new FakeKeys(); var pad = new FakePad(); var virt = new FakeVirtual(); var mixer = new PadMixer();
        var rt = new AgentRuntime(store, keys, pad, virt, mixer, new MacroEngine(mixer, new FastDelay(1)),
            new AutostartService(NullLogger<AutostartService>.Instance), new ControllerModeWatcher(NullLogger<ControllerModeWatcher>.Instance, () => new List<string>()),
            NullLogger<AgentRuntime>.Instance) { LatencyHistory = new LatencyHistory(Path.Combine(dir, "latencia.json")), SendToWindows = a => { lock (dir) windows?.Add(a); return true; } };
        rt.Start();
        return (rt, keys, pad, virt);
    }

    [Fact]
    public void MacroOfAHeldPaddleStopsWhenTheControllerDrops()
    {
        var (rt, keys, pad, _) = Make();
        using (rt)
        {
            pad.Connect(true);
            keys.Key(rt.Settings.Triggers.L4, true);
            Wait.Until(() => rt.Engine.ActiveRuns().Count == 1);
            pad.Connect(false);
            Wait.Until(() => rt.Engine.ActiveRuns().Count == 0);
        }
    }

    /// <summary>5.0.4 crashed at exit (24/12): Windows Forms had disposed the panel before the agent did.</summary>
    [Fact]
    public void ThePanelCanBeDisposedAgainAfterWindowsFormsAlreadyDid()
    {
        var (rt, _, _, _) = Make();
        using (rt)
        {
            Exception? error = null;
            bool released = false;
            var t = new Thread(() =>
            {
                try
                {
                    var panel = new GameOverlay(rt);
                    // the installed agent may own the shortcut on this PC: the crash needs it registered here
                    typeof(GameOverlay).GetProperty(nameof(GameOverlay.HotkeyRegistered))!.SetValue(panel, true);
                    panel.Dispose();
                    released = !panel.HotkeyRegistered;
                    panel.Dispose();
                }
                catch (Exception ex) { error = ex; }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            Assert.True(t.Join(10_000));
            Assert.Null(error);
            Assert.True(released);
        }
    }

    [Fact]
    public void RecordingFromTheControllerIsCancelledWhenItDropsAndMacrosComeBack()
    {
        var (rt, keys, pad, _) = Make();
        using (rt)
        {
            int result = 99;
            rt.PadRecording += (_, n) => result = n;
            pad.Connect(true);
            pad.Send(new PadState(PadButtons.Back, 0, 0, 0, 0, 0, 0));
            keys.Key(rt.Settings.Triggers.L4, true);
            pad.Send(PadState.Neutral);
            Assert.True(rt.IsPadRecording);
            Assert.False(rt.Engine.Enabled);
            pad.Connect(false);
            Assert.False(rt.IsPadRecording);
            Assert.False(rt.IsRecording);
            Assert.True(rt.Engine.Enabled);
            Assert.Equal(0, result);
            Assert.Equal("segurar", rt.Settings.Active[BackButton.L4].Macro.Name);
            Assert.Single(rt.Settings.Active[BackButton.L4].Macro.Steps);
        }
    }

    static (int Handles, int Threads) Count()
    {
        for (int i = 0; i < 3; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); Thread.Sleep(100); }
        using var p = Process.GetCurrentProcess();
        return (p.HandleCount, p.Threads.Count);
    }

    /// <summary>What repeats for hours in a session: macros and reconnections. This is where a leak would hurt.</summary>
    [Fact]
    public void HundredsOfMacrosAndReconnectionsDoNotGrow()
    {
        var (rt, keys, pad, _) = Make();
        using (rt)
        {
            int l4 = rt.Settings.Triggers.L4;
            void Round()
            {
                pad.Connect(true);
                for (int k = 0; k < 10; k++)
                {
                    keys.Key(l4, true);
                    Wait.Until(() => rt.Engine.ActiveRuns().Count == 1);
                    keys.Key(l4, false);
                    Wait.Until(() => rt.Engine.ActiveRuns().Count == 0);
                }
                pad.Connect(false);
            }
            for (int i = 0; i < 5; i++) Round();
            var before = Count();
            for (int i = 0; i < 30; i++) Round(); // 300 macros, 30 reconnections
            var after = Count();
            Assert.Equal(350, rt.Engine.RunsStarted);
            Assert.True(after.Threads - before.Threads < 8, $"threads {before.Threads} → {after.Threads}");
            Assert.True(after.Handles - before.Handles < 25, $"identificadores {before.Handles} → {after.Handles}");
        }
    }

    [Fact]
    public void TenStartsAndStopsLeaveNothingBehind()
    {
        void Cycle()
        {
            var (rt, keys, pad, virt) = Make();
            pad.Connect(true);
            keys.Key(rt.Settings.Triggers.L4, true);
            Wait.Until(() => rt.Engine.ActiveRuns().Count == 1);
            rt.Dispose();
            Assert.Equal(VirtualPadStatus.Disconnected, virt.Status);
            Assert.False(keys.IsRunning);
            Assert.Empty(rt.Engine.ActiveRuns());
        }
        for (int i = 0; i < 3; i++) Cycle(); // libraries loaded, thread pool warm
        var before = Count();
        for (int i = 0; i < 10; i++) Cycle();
        var after = Count();
        // Threads must all end. Windows device APIs (GameInput, Raw Input) keep a few handles per start, more on some PCs:
        // the agent starts them once per process, so only a large growth matters here.
        Assert.True(after.Threads - before.Threads < 8, $"threads {before.Threads} → {after.Threads}");
        Assert.True(after.Handles - before.Handles < 100, $"identificadores {before.Handles} → {after.Handles}");
    }
}
