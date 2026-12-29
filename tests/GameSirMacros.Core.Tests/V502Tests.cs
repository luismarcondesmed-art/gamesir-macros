using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text;
using GameSirMacros.Agent;
using GameSirMacros.Core.Abstractions;
using GameSirMacros.Core.Domain;
using GameSirMacros.Core.Engine;
using GameSirMacros.Infrastructure.Helper;
using GameSirMacros.Infrastructure.Input;
using GameSirMacros.Infrastructure.Persistence;
using GameSirMacros.Infrastructure.Platform;
using GameSirMacros.Infrastructure.Timing;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GameSirMacros.Core.Tests;

/// <summary>5.0.2: the physical controller stays hidden from Xbox mode back to PC mode, so an open game cannot grab it.</summary>
public sealed class HiddenThroughXboxModeTests : IDisposable
{
    const string Pc = @"USB\VID_3537&PID_6701\8&1&0&1", Xbox = @"USB\VID_3537&PID_109B\0001", Off = @"USB\VID_3537&PID_109C\0001";
    readonly string dir = Path.Combine(Path.GetTempPath(), "gsm-" + Guid.NewGuid().ToString("N"));
    readonly string pipe = "gsm-test-" + Guid.NewGuid().ToString("N");
    readonly ConcurrentQueue<string> commands = new();
    readonly CancellationTokenSource stop = new();
    volatile string usb = Pc;

    /// <summary>Stands in for the Helper service and writes down what it is asked.</summary>
    void Serve()
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var p = new NamedPipeServerStream(pipe, PipeDirection.InOut, 4, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                p.WaitForConnectionAsync(stop.Token).GetAwaiter().GetResult();
                using var r = new StreamReader(p, Encoding.UTF8, false, 256, true);
                using var w = new StreamWriter(p, new UTF8Encoding(false), 256, true) { AutoFlush = true, NewLine = "\n" };
                while (r.ReadLine() is string line) { commands.Enqueue(line); w.WriteLine(line == "ENABLE" ? "OK on hidhide" : "OK off hidhide"); }
            }
            catch (Exception) { }
        }
    }

    (AgentRuntime Rt, ControllerModeWatcher Modes, CloakController Cloak, V50Virtual Virt) Make(int rejoinMs)
    {
        new Thread(Serve) { IsBackground = true }.Start();
        var store = new JsonSettingsStore(NullLogger<JsonSettingsStore>.Instance, dir);
        var s = AppSettings.CreateDefault();
        s.Haptics.Enabled = false; s.GameDetection.OnlyInGames = false;
        store.Save(s);
        var mixer = new PadMixer(); var virt = new V50Virtual();
        var modes = new ControllerModeWatcher(NullLogger<ControllerModeWatcher>.Instance, () => new List<string> { usb }) { ConfirmMs = 0 };
        var rt = new AgentRuntime(store, new V50Keys(), new V50Pad(), virt, mixer, new MacroEngine(mixer, new HighResolutionDelay()),
            new AutostartService(NullLogger<AutostartService>.Instance), modes, NullLogger<AgentRuntime>.Instance)
        { LatencyHistory = new LatencyHistory(Path.Combine(dir, "latencia.json")), RejoinMs = rejoinMs };
        var cloak = new CloakController(new HelperClient(NullLogger<HelperClient>.Instance, pipe), rt, NullLogger<CloakController>.Instance);
        rt.Start();
        rt.ConnectVirtual();
        cloak.OnStartup();
        Wait(() => cloak.LastReply == "OK on hidhide");
        Wait(() => modes.Mode == ControllerMode.Pc);
        return (rt, modes, cloak, virt);
    }

    static void Wait(Func<bool> until) => Assert.True(SpinWait.SpinUntil(until, 5000));

    [Fact]
    public void TheControllerIsNeverUnhiddenWhileItGoesToXboxModeAndBack()
    {
        var (rt, modes, cloak, virt) = Make(10_000);
        using (rt) using (cloak)
        {
            commands.Clear();
            usb = Xbox; modes.Check();
            Assert.True(rt.SteppedAside);
            Assert.Equal(VirtualPadStatus.Disconnected, virt.Status);
            Thread.Sleep(200);
            usb = Pc; modes.Check();
            Wait(() => virt.Status == VirtualPadStatus.Connected);
            Wait(() => !commands.IsEmpty); // sent from the thread pool, which other tests keep busy
            Thread.Sleep(300);
            Assert.DoesNotContain("DISABLE", commands);
        }
    }

    /// <summary>5.1: off is not Xbox mode. The game sees the controller leave, nobody is told about Nexus, and it comes back at once.</summary>
    [Fact]
    public void ControllerOffStepsAsideWithoutTheXboxAlert()
    {
        var (rt, modes, cloak, virt) = Make(10_000);
        using (rt) using (cloak)
        {
            var seen = new List<ControllerMode>();
            rt.ModeChanged += seen.Add;
            commands.Clear();
            usb = Off; modes.Check();
            Assert.True(rt.SteppedAside);
            Assert.False(rt.XboxMode);
            Assert.Equal(VirtualPadStatus.Disconnected, virt.Status);
            usb = Pc; modes.PokeNow();
            Wait(() => virt.Status == VirtualPadStatus.Connected);
            Assert.Equal(new[] { ControllerMode.Off, ControllerMode.Pc }, seen);
            Wait(() => !commands.IsEmpty);
            Thread.Sleep(300);
            Assert.DoesNotContain("DISABLE", commands);
        }
    }

    [Fact]
    public void IfTheVirtualPadDoesNotComeBackTheControllerIsShownAgain()
    {
        var (rt, modes, cloak, virt) = Make(300);
        using (rt) using (cloak)
        {
            usb = Xbox; modes.Check();
            virt.Broken = true;
            commands.Clear();
            usb = Pc; modes.Check();
            Wait(() => commands.Contains("DISABLE"));
        }
    }

    [Theory]
    [InlineData(false, true, true, false, true)]
    [InlineData(false, true, false, true, true)]   // Xbox mode or just back from it
    [InlineData(false, true, false, false, false)] // no virtual pad: the game needs the physical one
    [InlineData(false, false, true, true, false)]  // macros paused
    [InlineData(true, true, true, true, false)]    // closing
    public void WhenToHide(bool closing, bool macros, bool virtualOn, bool keep, bool hide) =>
        Assert.Equal(hide, CloakController.ShouldHide(closing, macros, virtualOn, keep));

    [Fact]
    public void OnlyThePcModeGamepadIsHidden()
    {
        const string pad = @"HID\VID_3537&PID_6701&MI_00&IG_00\A&8559604&0&0000";
        Assert.Equal(new[] { pad }, HelperService.PadsToHide(new[]
        {
            pad, @"HID\VID_3537&PID_109C&IG_00\A&1&0&0000", @"HID\VID_3537&PID_6701&MI_01&COL01\A&30C043CD&0&0000", @"HID\VID_045E&PID_028E&IG_00\3&1&0&0000",
        }));
        Assert.Equal(ControllerMode.Pc, ControllerModeWatcher.ModeFrom(new[] { @"USB\VID_3537&PID_100A\00875D9041" }));
    }

    public void Dispose() { stop.Cancel(); try { Directory.Delete(dir, true); } catch (IOException) { } }

    sealed class V50Keys : IKeyTriggerSource
    {
        public bool IsRunning { get; private set; }
        public void Start() => IsRunning = true;
        public void SetWatchedKeys(IReadOnlyCollection<int> keys) { }
        public void ReleaseAll() { }
        public event EventHandler<KeyEventArgs>? KeyChanged { add { } remove { } }
        public Task<int?> CaptureNextKeyAsync(TimeSpan timeout, CancellationToken token) => Task.FromResult<int?>(null);
        public long EventsSeen => 0;
        public DateTime? LastSeen(int virtualKey) => null;
        public KeySignal? LastKey => null;
        public void Dispose() => IsRunning = false;
    }
    sealed class V50Pad : IPhysicalPad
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
    sealed class V50Virtual : IVirtualPad
    {
        public VirtualPadStatus Status { get; private set; } = VirtualPadStatus.Disconnected;
        public string? LastError => null;
        public int? UserIndex => 1;
        public volatile bool Broken;
        public bool Connect() { if (Broken) return false; Status = VirtualPadStatus.Connected; StatusChanged?.Invoke(this, Status); return true; }
        public void Disconnect() { Status = VirtualPadStatus.Disconnected; StatusChanged?.Invoke(this, Status); }
        public void Submit(in PadState state) { }
        public long ReportsSent => 0;
        public double AvgSubmitMicros => 0;
        public double MaxSubmitMicros => 0;
        public event EventHandler<VirtualPadStatus>? StatusChanged;
        public event EventHandler<RumbleEventArgs>? Rumble { add { } remove { } }
        public void Dispose() => Disconnect();
    }
}
