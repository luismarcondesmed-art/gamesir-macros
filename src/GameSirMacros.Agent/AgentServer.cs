using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO.Pipes;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GameSirMacros.Core.Domain;
using GameSirMacros.Core.Engine;
using GameSirMacros.Infrastructure.Ipc;
using GameSirMacros.Infrastructure.Logging;
using GameSirMacros.Infrastructure.Persistence;
using Microsoft.Extensions.Logging;

namespace GameSirMacros.Agent;

/// <summary>
/// Serves the window process over a per-user named pipe: pushes live state and events, and runs
/// the window's requests (settings, recording, key capture, tests…) against the agent's runtime.
/// </summary>
public sealed class AgentServer : IDisposable
{
    readonly AgentRuntime runtime;
    readonly CloakController cloak;
    readonly InMemoryLogSink memory;
    readonly DiagnosticsExporter exporter;
    readonly ILogger<AgentServer> log;
    readonly CancellationTokenSource cts = new();
    readonly Timer snapTimer;
    readonly object clientGate = new();
    PipeChannel? client;
    volatile bool live;
    long memBytes, wsBytes; int threads; long memAt;
    long batteryAt = long.MinValue / 2; int? battery;
    CancellationTokenSource? captureCts;

    public AgentServer(AgentRuntime runtime, CloakController cloak, InMemoryLogSink memory, DiagnosticsExporter exporter, ILogger<AgentServer> log)
    {
        this.runtime = runtime; this.cloak = cloak; this.memory = memory; this.exporter = exporter; this.log = log;
        snapTimer = new Timer(_ => PushSnapshot(), null, Timeout.Infinite, Timeout.Infinite);
        runtime.Engine.TriggerChanged += (_, e) => Send(Op.Trigger, new TriggerDto(e.Button, e.Down));
        runtime.Engine.MacroStateChanged += (_, e) => Send(Op.MacroState, new MacroStateDto(e.Button, e.Macro, e.Running));
        runtime.StateChanged += () => Send(Op.SettingsChanged, new
        {
            runtime.Settings.ActiveProfile, runtime.Settings.MacrosEnabled, runtime.Settings.OverlayEnabled, runtime.Settings.OverlayPosition, runtime.Settings.AutoProfile, runtime.Settings.Notifications,
            runtime.Settings.GameDetection.OnlyInGames, GameAlways = runtime.Settings.GameDetection.Always, GameNever = runtime.Settings.GameDetection.Never,
        });
        memory.Emitted += e => { if (client is not null) Send(Op.Log, ToDto(e)); };
        runtime.RecordingUndone += (p, b) => Send(Op.Recorded, new RecordedDto(p, b.Button, b.Macro.Steps, b));
        runtime.PadRecorded += (p, b, steps) => Send(Op.Recorded, new RecordedDto(p, b, steps));
    }

    public bool HasClient => client is not null;

    /// <summary>Raised on a pool thread when the window asks to quit everything.</summary>
    public event Action? ExitRequested;
    /// <summary>The window closed: the agent goes back to idling in the tray.</summary>
    public event Action? WindowDisconnected;

    public void Start() => new Thread(AcceptLoop) { IsBackground = true, Name = "AgentPipe" }.Start();

    /// <summary>Asks the open window to come forward (optionally on a page). False when no window is connected.</summary>
    public bool Show(string? page) => client is not null && Send(Op.Show, new ShowDto(page));

    public void NotifyExit() => Send(Op.Exit);

    bool Send(string op, object? data = null, int id = 0)
    {
        var c = client;
        return c is not null && c.Send(op, data, id);
    }

    static LogDto ToDto(LogEntry e) => new(e.Time, (int)e.Level, e.Module, e.ThreadId, e.Message, e.Exception);

    void AcceptLoop()
    {
        while (!cts.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = AgentPipe.CreateServer();
                pipe.WaitForConnectionAsync(cts.Token).GetAwaiter().GetResult();
                var channel = new PipeChannel(pipe);
                pipe = null;
                new Thread(() => Serve(channel)) { IsBackground = true, Name = "AgentClient" }.Start();
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex) { log.LogWarning(ex, "Erro no pipe do agente"); pipe?.Dispose(); Thread.Sleep(500); }
        }
    }

    void Serve(PipeChannel ch)
    {
        PipeChannel? previous;
        lock (clientGate) { previous = client; client = ch; }
        previous?.Dispose(); // only one window at a time
        log.LogInformation("Janela conectada");
        snapTimer.Change(0, 500);
        try
        {
            while (ch.Read() is { } m)
            {
                try { Handle(ch, m); }
                catch (Exception ex)
                {
                    log.LogError(ex, "Falha ao atender {Op}", m.Op);
                    if (m.Id > 0) ch.Send(Op.Ok, new { Error = ex.Message }, m.Id);
                }
            }
        }
        finally
        {
            bool wasCurrent;
            lock (clientGate) { wasCurrent = client == ch; if (wasCurrent) client = null; }
            ch.Dispose();
            if (wasCurrent)
            {
                live = false;
                snapTimer.Change(Timeout.Infinite, Timeout.Infinite);
                if (runtime.IsRecording && !runtime.IsPadRecording) runtime.StopRecording(); // one made from the controller goes on
                captureCts?.Cancel();
                log.LogInformation("Janela desconectada");
                WindowDisconnected?.Invoke();
            }
        }
    }

    void Handle(PipeChannel ch, Envelope m)
    {
        switch (m.Op)
        {
            case Op.Hello:
                var logs = memory.Snapshot().TakeLast(1500).Select(ToDto).ToList();
                ch.Send(Op.Ok, new HelloReply(JsonSettingsStore.Serialize(runtime.Settings), BuildSnapshot(), logs,
                    typeof(AgentServer).Assembly.GetName().Version?.ToString(3) ?? "?", Environment.ProcessPath ?? ""), m.Id);
                break;
            case Op.Live:
                live = m.Data.GetBoolean();
                snapTimer.Change(0, live ? 16 : 500);
                Reply(ch, m);
                break;
            case Op.Apply:
                runtime.Apply(JsonSettingsStore.Deserialize(m.Data.GetString()!));
                Reply(ch, m);
                break;
            case Op.Profile:
                runtime.SetActiveProfile(m.Data.GetInt32());
                Reply(ch, m);
                break;
            case Op.Enabled:
                runtime.SetMacrosEnabled(m.Data.GetBoolean());
                Reply(ch, m);
                break;
            case Op.Autostart:
                runtime.SetAutostart(m.Data.GetBoolean());
                Reply(ch, m);
                break;
            case Op.Test:
                var macro = System.Text.Json.JsonSerializer.Deserialize<Macro>(m.Data.GetString()!, JsonSettingsStoreOptions.Value)!;
                log.LogInformation("Teste de \"{Name}\" pela janela", macro.Name);
                runtime.Engine.Test(macro);
                Reply(ch, m);
                break;
            case Op.RecordStart:
                runtime.StartRecording();
                Reply(ch, m);
                break;
            case Op.RecordStop:
                var steps = runtime.StopRecording();
                ch.Send(Op.Ok, System.Text.Json.JsonSerializer.Serialize(steps, JsonSettingsStoreOptions.Value), m.Id);
                break;
            case Op.ConnectVirtual:
                Task.Run(() => ch.Send(Op.Ok, runtime.ConnectVirtual(), m.Id));
                break;
            case Op.CaptureKey:
                int timeout = m.Data.GetInt32();
                captureCts?.Cancel();
                var c = captureCts = new CancellationTokenSource();
                Task.Run(async () =>
                {
                    int? vk = null;
                    try { vk = await runtime.Keys.CaptureNextKeyAsync(TimeSpan.FromMilliseconds(timeout), c.Token); }
                    catch (OperationCanceledException) { }
                    ch.Send(Op.Ok, vk, m.Id);
                });
                break;
            case Op.GameRule:
                var rule = m.As<GameRuleDto>()!;
                runtime.SetGameRule(rule.Exe, rule.Rule);
                Reply(ch, m);
                break;
            case Op.HapticTest:
                var (api, trig) = runtime.TestHaptics(m.Data.ValueKind == System.Text.Json.JsonValueKind.True);
                ch.Send(Op.Ok, new HapticTestReply(api, trig, runtime.Haptics.Describe()), m.Id);
                break;
            case "cancelCapture":
                captureCts?.Cancel();
                Reply(ch, m);
                break;
            case Op.Export:
                Task.Run(() =>
                {
                    try { ch.Send(Op.Ok, new { Path = exporter.Export() }, m.Id); }
                    catch (Exception ex) { ch.Send(Op.Ok, new { Error = ex.Message }, m.Id); }
                });
                break;
            case Op.InstallUpdate:
                var upd = m.As<InstallUpdateRequest>()!;
                Task.Run(() =>
                {
                    string? reply;
                    try { reply = cloak.RequestUpdate(upd.Path, upd.RestorePoint, reopen: true); }
                    catch (Exception ex) { reply = "ERR " + ex.Message; }
                    ch.Send(Op.Ok, new { Reply = reply }, m.Id);
                });
                break;
            case Op.ExitAll:
                Reply(ch, m);
                ThreadPool.QueueUserWorkItem(_ => ExitRequested?.Invoke());
                break;
            default:
                if (m.Id > 0) ch.Send(Op.Ok, new { Error = "operação desconhecida: " + m.Op }, m.Id);
                break;
        }
    }

    static void Reply(PipeChannel ch, Envelope m) { if (m.Id > 0) ch.Send(Op.Ok, null, m.Id); }

    // Snapshots go out up to 60 times a second; the sessions change every 10 s, so the list is rebuilt every 5 s only.
    List<LatencySession> latencySessions = new();
    long latencySessionsAt = -10_000;
    List<LatencySession> LatencySessions()
    {
        long now = Environment.TickCount64;
        if (now - latencySessionsAt >= 5000) { latencySessionsAt = now; latencySessions = runtime.LatencyHistory.Recent(DateTime.Now).Take(8).ToList(); }
        return latencySessions;
    }

    void PushSnapshot()
    {
        if (client is null) return;
        try { Send(Op.Snapshot, BuildSnapshot()); }
        catch (Exception ex) { log.LogDebug(ex, "Falha ao montar o estado"); }
    }

    AgentSnapshot BuildSnapshot()
    {
        var p = runtime.Physical;
        var v = runtime.Virtual;
        var e = runtime.Engine;
        var k = runtime.Keys;
        var mixer = runtime.Mixer;
        var s = runtime.Settings;
        int overridden = 0;
        for (int i = 0; i < 6; i++) if (mixer.IsAxisOverridden((PadAxis)i)) overridden |= 1 << i;
        var seen = new Dictionary<int, DateTime>();
        foreach (var b in BackButtons.Paddles)
            if (s.Triggers[b] is int vk && vk != 0 && k.LastSeen(vk) is DateTime t) seen[vk] = t;
        var now = Environment.TickCount64;
        if (now - memAt > 1000)
        {
            memAt = now;
            using var proc = Process.GetCurrentProcess();
            memBytes = proc.PrivateMemorySize64; wsBytes = proc.WorkingSet64; threads = proc.Threads.Count;
        }
        var st = p.Stats;
        var game = runtime.Games.Status;
        var g = runtime.GhostRb;
        if (now - batteryAt > 10_000) { batteryAt = now; battery = runtime.Haptics.BatteryPercent; } // COM call: not 60×/s
        return new AgentSnapshot
        {
            PhysConnected = p.IsConnected, PhysSlot = p.Slot, Phys = PadDto.From(p.IsConnected ? runtime.PadState : default),
            PollHz = st.PollHz, ChangesPerSecond = st.ChangesPerSecond, PeakChangesPerSecond = st.PeakChangesPerSecond, TotalChanges = st.TotalChanges, ReportsPerSecond = st.ReportsPerSecond, OnArrivalPercent = st.OnArrivalPercent, Battery = p.Battery,
            Output = PadDto.From(mixer.Output), OverlayButtons = (ushort)mixer.OverlayButtons, OverriddenAxes = overridden,
            VirtualStatus = v.Status, VirtualError = v.LastError, VirtualUserIndex = v.UserIndex, ReportsSent = v.ReportsSent,
            AvgSubmitMicros = v.AvgSubmitMicros, MaxSubmitMicros = v.MaxSubmitMicros, VirtualSlot = runtime.VirtualSlot,
            EngineEnabled = e.Enabled, TriggerCount = e.TriggerCount, RunsStarted = e.RunsStarted, LastRun = e.LastRun,
            Runs = e.ActiveRuns().ToList(), IsRecording = runtime.IsRecording,
            KeysRunning = k.IsRunning, KeysSeen = k.EventsSeen, LastKey = k.LastKey, KeyLastSeen = seen,
            ControllerMode = runtime.Modes.Mode.ToString(), ShareStatus = runtime.ShareStatus, AutoProfileGame = runtime.AutoProfileGame, RecentApps = runtime.Foreground.Recent.ToList(),
            LatencySessions = LatencySessions(),
            LastBackSignal = runtime.LastBackSignal, StartedAt = runtime.StartedAt,
            GameActive = game.Active, GameTesting = game.Testing, GameExe = game.Exe, GameName = game.Name, GameReason = game.Reason,
            OpenGame = runtime.OpenGames.Current(now),
            CandidateExe = runtime.Games.CandidateExe, CandidateVerdict = runtime.Games.CandidateVerdict,
            HapticsApi = runtime.Haptics.Backend, HapticsText = runtime.Haptics.Describe(), HapticsTriggers = runtime.Haptics.TriggerMotors,
            BatteryPercent = battery,
            MacrosEnabled = s.MacrosEnabled, ActiveProfile = s.ActiveProfile, StartWithWindows = s.StartWithWindows,
            CloakText = cloak.Describe(), CloakServiceAvailable = cloak.ServiceAvailable, CloakReply = cloak.LastReply,
            PrivateBytes = memBytes, WorkingSet = wsBytes, Threads = threads,
            GhostSuppressed = g.Suppressed, GhostRecovered = g.Recovered, GhostDelayed = g.Delayed, GhostWindowMs = g.PreWindowMs,
            GhostLeadMaxMs = g.MaxLeadMs, GhostLagMaxMs = g.MaxLagMs, GhostStickyMaxMs = g.MaxStickyMs,
            PollPeriodMs = p.PollPeriodMs, WatchdogRecoveries = runtime.WatchdogRecoveries,
            LostKeyReleases = (k as GameSirMacros.Infrastructure.Input.LowLevelKeyboardSource)?.LostReleases ?? 0,
            ControllerKeys = (k as GameSirMacros.Infrastructure.Input.LowLevelKeyboardSource)?.ControllerKeys ?? -1,
            HookMisses = (k as GameSirMacros.Infrastructure.Input.LowLevelKeyboardSource)?.HookMisses ?? 0,
            PassedOutsideGame = runtime.PassedOutsideGame, LastPassedOutside = runtime.LastPassedOutside, UnknownControllerKeys = runtime.UnknownControllerKeys.ToList(),
        };
    }

    public void Dispose()
    {
        cts.Cancel();
        snapTimer.Dispose();
        lock (clientGate) { client?.Dispose(); client = null; }
    }
}

/// <summary>Same JSON shape as settings.json (string enums), for macros and steps.</summary>
static class JsonSettingsStoreOptions
{
    public static readonly System.Text.Json.JsonSerializerOptions Value = new()
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };
}
