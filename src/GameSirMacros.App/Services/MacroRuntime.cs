using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using GameSirMacros.Core.Abstractions;
using GameSirMacros.Core.Domain;
using GameSirMacros.Core.Engine;
using GameSirMacros.Infrastructure.Ipc;
using GameSirMacros.Infrastructure.Logging;
using GameSirMacros.Infrastructure.Persistence;
using Microsoft.Extensions.Logging;

namespace GameSirMacros.App.Services;

/// <summary>
/// The window's view of the background agent (GameSirMacros.Agent.exe), which owns the controller,
/// the macro engine and the virtual pad. Same shape the view models always used; state arrives over
/// the agent pipe, edits go back to it (the agent is the only writer of settings.json).
/// Settings are read from disk at start so the first frame never waits for the agent.
/// </summary>
public sealed class MacroRuntime : IDisposable
{
    static readonly JsonSerializerOptions MacroJson = new() { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    readonly ISettingsStore store;
    readonly InMemoryLogSink memory;
    readonly ILogger<MacroRuntime> log;
    readonly CancellationTokenSource cts = new();
    readonly ConcurrentDictionary<int, TaskCompletionSource<Envelope>> pending = new();
    readonly Timer applyTimer;
    PipeChannel? channel;
    int nextId;
    bool dirty, liveWanted, started;
    AgentSnapshot snap = new();

    public MacroRuntime(ISettingsStore store, InMemoryLogSink memory, ILogger<MacroRuntime> log)
    {
        this.store = store; this.memory = memory; this.log = log;
        Settings = store.Load();
        applyTimer = new Timer(_ => SaveNow(), null, Timeout.Infinite, Timeout.Infinite);
        Physical = new RemotePad(this);
        Virtual = new RemoteVirtual(this);
        Engine = new RemoteEngine(this);
        Mixer = new RemoteMixer(this);
        Keys = new RemoteKeys(this);
        Cloak = new RemoteCloak(this);
    }

    public AppSettings Settings { get; }
    public RemotePad Physical { get; }
    public RemoteVirtual Virtual { get; }
    public RemoteEngine Engine { get; }
    public RemoteMixer Mixer { get; }
    public RemoteKeys Keys { get; }
    public string ControllerMode => Snap.ControllerMode;
    public string ShareStatus => Snap.ShareStatus;
    public string? AutoProfileGame => Snap.AutoProfileGame;
    public IReadOnlyList<string> RecentApps => Snap.RecentApps;
    public IReadOnlyList<GameSirMacros.Core.Engine.LatencySession> LatencySessions => Snap.LatencySessions;
    public RemoteCloak Cloak { get; }
    internal AgentSnapshot Snap => snap;
    public string? LastBackSignal => snap.LastBackSignal;
    public int? VirtualSlot => snap.VirtualSlot;
    public DateTime StartedAt => snap.StartedAt == default ? DateTime.Now : snap.StartedAt;
    public bool IsRecording => snap.IsRecording;
    public long AgentPrivateBytes => snap.PrivateBytes;
    public string? AgentVersion { get; private set; }
    /// <summary>Screenshot/QA mode: never starts or changes the agent.</summary>
    public bool ReadOnly { get; set; }
    public bool AgentConnected => channel is not null;

    public event Action<bool>? MacrosEnabledChanged;
    /// <summary>Profile or macros on/off changed outside the window (tray).</summary>
    public event Action? ExternalStateChanged;
    /// <summary>The agent saved a macro recorded from the controller (profile, button, false) or undid it (true); Settings already updated.</summary>
    public event Action<int, BackButton, bool>? RecordedFromController;
    /// <summary>Agent link up/down (raised on a pool thread).</summary>
    public event Action<bool>? LinkChanged;
    /// <summary>The agent asks the window to come forward ("status", "logs", "update" or null).</summary>
    public event Action<string?>? ShowRequested;
    /// <summary>The agent is quitting (tray → Sair): the window closes too.</summary>
    public event Action? ExitRequested;

    // ======================= link =======================

    public void Start()
    {
        if (started) return;
        started = true;
        if (ReadOnly) { log.LogInformation("Modo somente leitura: sem conexão com o agente"); return; }
        new Thread(LinkLoop) { IsBackground = true, Name = "AgentLink" }.Start();
    }

    void LinkLoop()
    {
        bool launched = false;
        var sw = Stopwatch.StartNew();
        while (!cts.IsCancellationRequested)
        {
            var pipe = new NamedPipeClientStream(".", AgentPipe.Name, PipeDirection.InOut, PipeOptions.Asynchronous);
            try { pipe.Connect(launched ? 1000 : 150); }
            catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
            {
                pipe.Dispose();
                if (!launched || sw.Elapsed > TimeSpan.FromSeconds(20)) { launched = LaunchAgent(); sw.Restart(); }
                continue;
            }
            launched = false;
            var ch = new PipeChannel(pipe);
            channel = ch;
            var reader = new Thread(() => ReadLoop(ch)) { IsBackground = true, Name = "AgentReader" };
            reader.Start();
            bool ok;
            try { ok = Hello(); }
            catch (Exception ex) { log.LogError(ex, "Resposta do agente não entendida"); ok = false; } // e.g. an agent of another version
            if (!ok) { ch.Dispose(); channel = null; reader.Join(2000); Thread.Sleep(500); continue; }
            LinkChanged?.Invoke(true);
            reader.Join();
            channel = null;
            foreach (var p in pending) p.Value.TrySetCanceled();
            pending.Clear();
            if (cts.IsCancellationRequested) break;
            log.LogWarning("Conexão com o agente perdida; reconectando");
            LinkChanged?.Invoke(false);
            Thread.Sleep(300);
        }
    }

    bool LaunchAgent()
    {
        var exe = Path.Combine(AppContext.BaseDirectory, AgentPipe.AgentExe);
        if (!File.Exists(exe)) { log.LogError("Agente não encontrado: {Exe}", exe); return true; }
        try
        {
            Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory });
            log.LogInformation("Agente em segundo plano iniciado");
        }
        catch (Exception ex) { log.LogError(ex, "Falha ao iniciar o agente"); }
        return true;
    }

    bool Hello()
    {
        var r = Request(Op.Hello, null, 5000);
        if (r is null) return false;
        var h = r.As<HelloReply>()!;
        AgentVersion = h.Version;
        foreach (var l in h.Logs) memory.Add(ToEntry(l));
        var before = (Settings.ActiveProfile, Settings.MacrosEnabled);
        Apply(h.Snapshot);
        log.LogInformation("Conectado ao agente v{Version} ({Path})", h.Version, h.AgentPath);
        if (dirty) SaveNow();
        else if (before != (h.Snapshot.ActiveProfile, h.Snapshot.MacrosEnabled))
        {
            Settings.ActiveProfile = h.Snapshot.ActiveProfile;
            Settings.MacrosEnabled = h.Snapshot.MacrosEnabled;
            ExternalStateChanged?.Invoke();
        }
        Settings.StartWithWindows = h.Snapshot.StartWithWindows;
        if (liveWanted) Send(Op.Live, true);
        return true;
    }

    static LogEntry ToEntry(LogDto l) => new(l.Time, (LogLevelKind)l.Level, "agente·" + l.Module, l.ThreadId, l.Message, l.Exception);

    void ReadLoop(PipeChannel ch)
    {
        while (ch.Read() is { } m)
        {
            try
            {
                if (m.Id > 0 && pending.TryRemove(m.Id, out var tcs)) { tcs.TrySetResult(m); continue; }
                switch (m.Op)
                {
                    case Op.Snapshot: Apply(m.As<AgentSnapshot>()!); break;
                    case Op.Trigger:
                        var t = m.As<TriggerDto>()!;
                        Engine.RaiseTrigger(t.Button, t.Down);
                        break;
                    case Op.MacroState:
                        var ms = m.As<MacroStateDto>()!;
                        Engine.RaiseMacroState(new MacroStateEventArgs(ms.Button, ms.Macro, ms.Running));
                        break;
                    case Op.SettingsChanged:
                        var ap = m.Data.GetProperty("ActiveProfile").GetInt32();
                        var en = m.Data.GetProperty("MacrosEnabled").GetBoolean();
                        bool Opt(string name, bool current) => m.Data.TryGetProperty(name, out var v) ? v.GetBoolean() : current;
                        if (m.Data.TryGetProperty("OverlayPosition", out var op) && Enum.TryParse<OverlayPosition>(op.GetString(), out var place) && place != Settings.OverlayPosition)
                        { Settings.OverlayPosition = place; ExternalStateChanged?.Invoke(); }
                        bool ov = Opt("OverlayEnabled", Settings.OverlayEnabled), au = Opt("AutoProfile", Settings.AutoProfile), no = Opt("Notifications", Settings.Notifications);
                        if (ov != Settings.OverlayEnabled || au != Settings.AutoProfile || no != Settings.Notifications)
                        {
                            Settings.OverlayEnabled = ov; Settings.AutoProfile = au; Settings.Notifications = no; // changed in the tray
                            if (ap == Settings.ActiveProfile && en == Settings.MacrosEnabled) ExternalStateChanged?.Invoke();
                        }
                        if (GameSettingsFrom(m.Data)) ExternalStateChanged?.Invoke();
                        if (ap != Settings.ActiveProfile || en != Settings.MacrosEnabled)
                        {
                            bool enChanged = en != Settings.MacrosEnabled;
                            Settings.ActiveProfile = ap; Settings.MacrosEnabled = en;
                            ExternalStateChanged?.Invoke();
                            if (enChanged) MacrosEnabledChanged?.Invoke(en);
                        }
                        break;
                    case Op.Recorded:
                        var rec = m.As<RecordedDto>()!;
                        if (rec.Profile >= 0 && rec.Profile < Settings.Profiles.Count)
                        {
                            var bind = Settings.Profiles[rec.Profile].Layer(rec.Button, false);
                            if (rec.Restored is { } old) { bind.Macro = old.Macro; bind.Enabled = old.Enabled; }
                            else
                            {
                                bind.Macro.Steps = rec.Steps;
                                if (bind.Macro.Mode == MacroMode.Remap) bind.Macro.Mode = MacroMode.Once;
                                bind.Enabled = true;
                            }
                            RecordedFromController?.Invoke(rec.Profile, rec.Button, rec.Restored is not null);
                        }
                        break;
                    case Op.Log: memory.Add(ToEntry(m.As<LogDto>()!)); break;
                    case Op.Show: ShowRequested?.Invoke(m.As<ShowDto>()?.Page); break;
                    case Op.Exit: ExitRequested?.Invoke(); break;
                }
            }
            catch (Exception ex) { log.LogDebug(ex, "Mensagem do agente ignorada ({Op})", m.Op); }
        }
        ch.Dispose();
    }

    void Apply(AgentSnapshot s)
    {
        var old = snap;
        snap = s;
        if (old.PhysConnected != s.PhysConnected || old.PhysSlot != s.PhysSlot) Physical.RaiseConnection(s.PhysConnected, s.PhysSlot);
        if (old.VirtualStatus != s.VirtualStatus) Virtual.RaiseStatus(s.VirtualStatus);
    }

    /// <summary>Game-detection options changed in the tray (or by a one-click rule); true when anything differs.</summary>
    bool GameSettingsFrom(JsonElement d)
    {
        var g = Settings.GameDetection;
        bool changed = false;
        if (d.TryGetProperty("OnlyInGames", out var o) && o.ValueKind is JsonValueKind.True or JsonValueKind.False && o.GetBoolean() != g.OnlyInGames)
        { g.OnlyInGames = o.GetBoolean(); changed = true; }
        static List<string>? List(JsonElement d, string name) =>
            d.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToList() : null;
        lock (Settings)
        {
            if (List(d, "GameAlways") is { } al && !al.SequenceEqual(g.Always, StringComparer.OrdinalIgnoreCase)) { g.Always = al; changed = true; }
            if (List(d, "GameNever") is { } nv && !nv.SequenceEqual(g.Never, StringComparer.OrdinalIgnoreCase)) { g.Never = nv; changed = true; }
        }
        return changed;
    }

    internal bool Send(string op, object? data = null) => channel?.Send(op, data) == true;

    /// <summary>Request/response; null when the agent is unreachable or too slow.</summary>
    internal Envelope? Request(string op, object? data, int timeoutMs) => RequestAsync(op, data, timeoutMs, CancellationToken.None).GetAwaiter().GetResult();

    internal async Task<Envelope?> RequestAsync(string op, object? data, int timeoutMs, CancellationToken ct)
    {
        var ch = channel;
        if (ch is null) return null;
        int id = Interlocked.Increment(ref nextId);
        var tcs = new TaskCompletionSource<Envelope>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending[id] = tcs;
        if (!ch.Send(op, data, id)) { pending.TryRemove(id, out _); return null; }
        try { return await tcs.Task.WaitAsync(TimeSpan.FromMilliseconds(timeoutMs), ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is TimeoutException or TaskCanceledException or OperationCanceledException)
        {
            pending.TryRemove(id, out _);
            if (ex is not TimeoutException) throw;
            log.LogWarning("Agente não respondeu a {Op} em {Ms} ms", op, timeoutMs);
            return null;
        }
    }

    /// <summary>Live views (monitor) want ~60 updates/s; otherwise 2/s.</summary>
    public void SetLive(bool on) { liveWanted = on; Send(Op.Live, on); }

    // ======================= commands =======================

    public bool ConnectVirtual() => Request(Op.ConnectVirtual, null, 8000) is { } r && r.Data.ValueKind == JsonValueKind.True;

    public void ApplyTriggers() => SaveSoon();

    public void SetActiveProfile(int index)
    {
        index = Math.Clamp(index, 0, AppSettings.ProfileCount - 1);
        if (index == Settings.ActiveProfile) return;
        Settings.ActiveProfile = index;
        log.LogInformation("Perfil ativo: {Profile}", Settings.Active.Name);
        Send(Op.Profile, index);
    }

    public void SetMacrosEnabled(bool on)
    {
        if (Settings.MacrosEnabled == on) return;
        Settings.MacrosEnabled = on;
        Send(Op.Enabled, on);
        MacrosEnabledChanged?.Invoke(on);
    }

    /// <summary>Called after any edit of the active profile.</summary>
    public void ProfileEdited() => SaveSoon();

    public void SetAutostart(bool on)
    {
        Settings.StartWithWindows = on;
        if (ReadOnly) return;
        Send(Op.Autostart, on);
    }

    public void SaveSoon() { dirty = true; applyTimer.Change(300, Timeout.Infinite); }

    /// <summary>Sends the edited settings to the agent, which applies and saves them.</summary>
    public void SaveNow()
    {
        if (ReadOnly) { log.LogDebug("Modo somente leitura: configuração não enviada"); return; }
        dirty = true;
        string json;
        lock (Settings) json = JsonSettingsStore.Serialize(Settings);
        if (Send(Op.Apply, json)) dirty = false;
        else log.LogWarning("Agente indisponível: alterações serão enviadas quando ele voltar");
    }

    public void StartRecording() => Request(Op.RecordStart, null, 3000);

    public List<MacroStep> StopRecording()
    {
        var r = Request(Op.RecordStop, null, 3000);
        if (r?.Data.ValueKind != JsonValueKind.String) return new();
        return JsonSerializer.Deserialize<List<MacroStep>>(r.Data.GetString()!, MacroJson) ?? new();
    }

    /// <summary>Diagnostics zip made by the agent (it has the live devices); path or error text.</summary>
    public async Task<(string? Path, string? Error)> ExportDiagnosticsAsync()
    {
        var r = await RequestAsync(Op.Export, null, 60_000, CancellationToken.None).ConfigureAwait(false);
        if (r is null) return (null, "O agente em segundo plano não respondeu.");
        return (r.Data.TryGetProperty("Path", out var p) ? p.GetString() : null, r.Data.TryGetProperty("Error", out var e) ? e.GetString() : null);
    }

    /// <summary>Tray "Sair" from the window: stops the agent too.</summary>
    public void ExitAgent() => Request(Op.ExitAll, null, 3000);

    /// <summary>Silent update through the Helper service (no installer window, no permission prompt; the app reopens
    /// by itself). "OK x.y.z" when it was accepted, "ERR …" when it was refused, null when the service cannot do it.</summary>
    public async Task<string?> InstallUpdateViaServiceAsync(string path, bool restorePoint)
    {
        var r = await RequestAsync(Op.InstallUpdate, new InstallUpdateRequest(path, restorePoint), 90_000, CancellationToken.None).ConfigureAwait(false);
        return r is not null && r.Data.ValueKind == System.Text.Json.JsonValueKind.Object && r.Data.TryGetProperty("Reply", out var p) ? p.GetString() : null;
    }

    /// <summary>Vibration test run by the agent (it owns the controller); null when it is unreachable.</summary>
    public async Task<HapticTestReply?> TestHapticsAsync(bool triggers)
    {
        var r = await RequestAsync(Op.HapticTest, triggers, 4000, CancellationToken.None).ConfigureAwait(false);
        return r?.As<HapticTestReply>();
    }

    /// <summary>"Sempre tratar como jogo" (true), "Nunca" (false) or automatic (null) for one executable.</summary>
    public void SetGameRule(string exe, bool? rule)
    {
        if (string.IsNullOrWhiteSpace(exe)) return;
        lock (Settings) Settings.GameDetection.SetRule(exe, rule);
        if (!Send(Op.GameRule, new GameRuleDto(exe, rule))) SaveSoon();
        ExternalStateChanged?.Invoke();
    }

    internal void Test(Macro macro) => Send(Op.Test, JsonSerializer.Serialize(macro, MacroJson));

    public void Dispose()
    {
        cts.Cancel();
        if (dirty) SaveNow();
        applyTimer.Dispose();
        var ch = channel;
        channel = null;
        Thread.Sleep(50); // let the writer flush the last apply
        ch?.Dispose();
    }
}

// ======================= remote views =======================

public sealed class RemotePad(MacroRuntime rt)
{
    public bool IsConnected => rt.Snap.PhysConnected;
    public int? Slot => rt.Snap.PhysSlot;
    public PadState State => rt.Snap.Phys.ToState();
    public PadStats Stats => new(rt.Snap.PollHz, rt.Snap.ChangesPerSecond, rt.Snap.TotalChanges, rt.Snap.PeakChangesPerSecond, rt.Snap.ReportsPerSecond, rt.Snap.OnArrivalPercent);
    public string? Battery => rt.Snap.Battery;
    public event EventHandler<PadConnectionInfo>? ConnectionChanged;
    internal void RaiseConnection(bool connected, int? slot) => ConnectionChanged?.Invoke(this, new PadConnectionInfo { Connected = connected, Slot = slot });
}

public sealed class RemoteVirtual(MacroRuntime rt)
{
    public VirtualPadStatus Status => rt.AgentConnected ? rt.Snap.VirtualStatus : VirtualPadStatus.Disconnected;
    public string? LastError => rt.Snap.VirtualError;
    public int? UserIndex => rt.Snap.VirtualUserIndex;
    public long ReportsSent => rt.Snap.ReportsSent;
    public double AvgSubmitMicros => rt.Snap.AvgSubmitMicros;
    public double MaxSubmitMicros => rt.Snap.MaxSubmitMicros;
    public event EventHandler<VirtualPadStatus>? StatusChanged;
    internal void RaiseStatus(VirtualPadStatus s) => StatusChanged?.Invoke(this, s);
}

public sealed class RemoteEngine(MacroRuntime rt)
{
    public bool Enabled => rt.Snap.EngineEnabled;
    public long TriggerCount => rt.Snap.TriggerCount;
    public long RunsStarted => rt.Snap.RunsStarted;
    public string? LastRun => rt.Snap.LastRun;
    public IReadOnlyList<MacroRunInfo> ActiveRuns() => rt.Snap.Runs;
    public void Test(Macro macro) => rt.Test(macro);
    public event EventHandler<MacroStateEventArgs>? MacroStateChanged;
    public event EventHandler<(BackButton Button, bool Down)>? TriggerChanged;
    internal void RaiseTrigger(BackButton b, bool down) => TriggerChanged?.Invoke(this, (b, down));
    internal void RaiseMacroState(MacroStateEventArgs e) => MacroStateChanged?.Invoke(this, e);
}

public sealed class RemoteMixer(MacroRuntime rt)
{
    public PadState Output => rt.Snap.Output.ToState();
    public PadButtons OverlayButtons => (PadButtons)rt.Snap.OverlayButtons;
    public bool IsAxisOverridden(PadAxis axis) => (rt.Snap.OverriddenAxes & (1 << (int)axis)) != 0;
}

public sealed class RemoteKeys(MacroRuntime rt)
{
    public bool IsRunning => rt.Snap.KeysRunning;
    public long EventsSeen => rt.Snap.KeysSeen;
    public KeySignal? LastKey => rt.Snap.LastKey;
    public DateTime? LastSeen(int vk) => rt.Snap.KeyLastSeen.TryGetValue(vk, out var t) ? t : null;

    /// <summary>Waits (in the agent's keyboard hook) for the next key press and swallows it.</summary>
    public async Task<int?> CaptureNextKeyAsync(TimeSpan timeout, CancellationToken token)
    {
        using var reg = token.Register(() => rt.Send("cancelCapture"));
        var r = await rt.RequestAsync(Op.CaptureKey, (int)timeout.TotalMilliseconds, (int)timeout.TotalMilliseconds + 5000, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return r is { Data.ValueKind: JsonValueKind.Number } ? r.Data.GetInt32() : null;
    }
}


public sealed class RemoteCloak(MacroRuntime rt)
{
    public string? LastReply => rt.Snap.CloakReply;
    public bool ServiceAvailable => rt.Snap.CloakServiceAvailable;
    public string Describe() => rt.AgentConnected ? rt.Snap.CloakText : "agente em segundo plano não conectado";
}
