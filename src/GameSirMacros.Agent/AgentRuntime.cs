using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Text.Json;
using System.Threading.Tasks;
using GameSirMacros.Core.Abstractions;
using GameSirMacros.Core.Domain;
using GameSirMacros.Core.Engine;
using GameSirMacros.Infrastructure.Input;
using GameSirMacros.Infrastructure.Platform;
using Microsoft.Extensions.Logging;

namespace GameSirMacros.Agent;

/// <summary>
/// Composition root of the background agent: wires the keyboard trigger source, the physical
/// controller, the macro engine, the mixer and the virtual pad, and owns the settings.
/// The window process edits settings through the pipe; this class is the only writer of settings.json.
/// </summary>
public sealed class AgentRuntime : IDisposable
{
    readonly ISettingsStore store;
    readonly IKeyTriggerSource keys;
    readonly IPhysicalPad physical;
    readonly IVirtualPad virtualPad;
    readonly PadMixer mixer;
    readonly MacroEngine engine;
    readonly AutostartService autostart;
    readonly ControllerModeWatcher modes;
    readonly ILogger<AgentRuntime> log;
    readonly Timer saveTimer;
    readonly Timer reconnectTimer;
    readonly Stopwatch clock = Stopwatch.StartNew();
    readonly object recordGate = new();
    readonly object settingsGate = new();
    MacroRecorder? recorder;
    readonly GhostFilter ghostRb = new(PadButtons.DPadDown, PadButtons.RightShoulder);
    /// <summary>Physical pad after the defect correction (what games, recording and the window see).</summary>
    public PadState PadState { get; private set; }
    bool started;
    AppSettings settings;

    public AgentRuntime(ISettingsStore store, IKeyTriggerSource keys, IPhysicalPad physical, IVirtualPad virtualPad,
        PadMixer mixer, MacroEngine engine, AutostartService autostart, ControllerModeWatcher modes, ILogger<AgentRuntime> log)
    {
        this.store = store; this.keys = keys; this.physical = physical; this.virtualPad = virtualPad;
        this.mixer = mixer; this.engine = engine; this.autostart = autostart; this.log = log;
        this.modes = modes;
        foreground = new ForegroundWatcher(log);
        foreground.Changed += OnForeground;
        settings = store.Load();
        saveTimer = new Timer(_ => SaveNow(), null, Timeout.Infinite, Timeout.Infinite);
        reconnectTimer = new Timer(_ => TryReconnect(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public AppSettings Settings => settings;
    public IPhysicalPad Physical => physical;
    public IVirtualPad Virtual => virtualPad;
    public IKeyTriggerSource Keys => keys;
    public MacroEngine Engine => engine;
    public PadMixer Mixer => mixer;
    public ControllerModeWatcher Modes => modes;
    public AutostartService Autostart => autostart;
    /// <summary>Last back-button signal and where it came from (status panel).</summary>
    public string? LastBackSignal { get; private set; }
    /// <summary>XInput slot our virtual pad really occupies (probed), or null.</summary>
    public int? VirtualSlot { get; private set; }
    public DateTime StartedAt { get; } = DateTime.Now;
    /// <summary>Test runs: never write settings, autostart or HidHide.</summary>
    public bool ReadOnly { get; set; }
    /// <summary>Raw HID reports of the controller, for the Share button (XInput does not report it). Optional.</summary>

    /// <summary>Active profile or macros on/off changed (tray or window).</summary>
    public event Action? StateChanged;
    /// <summary>Raised when macros are switched on/off by the user (not by recording).</summary>
    public event Action<bool>? MacrosEnabledChanged;

    public void Start()
    {
        if (started) return;
        started = true;
        log.LogInformation("Iniciando serviços");
        if (!settings.MacrosEnabled)
        {
            // Pausing is meant to be temporary: a pause left on by mistake made the back buttons look broken.
            settings.MacrosEnabled = true;
            log.LogInformation("Macros estavam pausadas na última sessão: religadas ao iniciar");
            SaveSoon();
        }

        keys.KeyChanged += (_, e) =>
        {
            var b = settings.Triggers.Resolve(e.VirtualKey);
            if (b is BackButton bb)
            {
                if (e.IsDown) LastBackSignal = $"{bb} · tecla {Names.Key(e.VirtualKey)}{(e.Injected ? " (enviada pelo Nexus)" : " (teclado/HID)")} · {DateTime.Now:HH:mm:ss}";
                if (e.IsDown) log.LogInformation("{B} recebido pela tecla {Key}{Mods}{Src}", bb, Names.Key(e.VirtualKey), e.Modifiers is null ? "" : " com " + e.Modifiers, e.Injected ? " (injetada)" : "");
                if (e.IsDown && HandleRecordGesture(bb)) return;
                if (!e.IsDown && (padRecording is not null || padRecordArmed is not null)) return;
                engine.OnTrigger(bb, e.IsDown);
            }
        };
        keys.Start();
        ApplyTriggers();

        modes.Start();
        foreground.Start();

        physical.StateChanged += (_, raw) => ProcessPad(raw);
        physical.ConnectionChanged += (_, c) =>
        {
            if (!c.Connected) mixer.UpdatePhysical(PadState.Neutral);
            modes.Poke();
        };
        physical.FastPolling = settings.FastPolling;
        physical.Start();

        virtualPad.Rumble += (_, r) => { if (settings.RumblePassthrough) physical.SetRumble(r.Large, r.Small); };
        virtualPad.StatusChanged += (_, s) =>
        {
            if (s is VirtualPadStatus.Error) reconnectTimer.Change(3000, Timeout.Infinite);
        };
        ConnectVirtual();

        engine.Enabled = settings.MacrosEnabled;
        engine.Load(settings.Active);
        settings.StartWithWindows = autostart.IsEnabled;
    }

    public bool ConnectVirtual()
    {
        if (!virtualPad.Connect()) { mixer.SetSink(null); physical.ExcludeSlot(null); return false; }
        var slot = ProbeVirtualSlot();
        if (slot is null)
            log.LogInformation("Usando o slot informado pelo ViGEm: {Reported}", virtualPad.UserIndex?.ToString() ?? "—");
        else if (slot != virtualPad.UserIndex)
            log.LogInformation("Slot informado pelo ViGEm ({Reported}) difere do detectado ({Probed}); usando o detectado", virtualPad.UserIndex?.ToString() ?? "—", slot);
        VirtualSlot = slot ?? virtualPad.UserIndex;
        physical.ExcludeSlot(VirtualSlot);
        mixer.SetSink(s => virtualPad.Submit(s));
        return true;
    }

    /// <summary>
    /// Finds our virtual pad's XInput slot empirically: submits a marker state (unlikely triggers
    /// values) and looks for the slot that echoes it. Prevents reading our own output back as input.
    /// </summary>
    int? ProbeVirtualSlot()
    {
        var marker = new PadState(PadButtons.None, 37, 91, 0, 0, 0, 0);
        try
        {
            for (int attempt = 0; attempt < 20; attempt++)
            {
                virtualPad.Submit(marker);
                Thread.Sleep(25);
                var slots = physical.ReadAllSlots();
                for (int i = 0; i < slots.Count; i++)
                    if (slots[i] is PadState s && s.LeftTrigger == 37 && s.RightTrigger == 91)
                    {
                        log.LogInformation("Slot do controle virtual detectado: {Slot} (tentativa {N})", i, attempt + 1);
                        return i;
                    }
            }
            log.LogInformation("O slot do controle virtual não respondeu ao teste (normal com o controle sendo ocultado ou o jogo abrindo)");
            return null;
        }
        finally
        {
            virtualPad.Submit(PadState.Neutral);
        }
    }

    void TryReconnect()
    {
        if (virtualPad.Status is VirtualPadStatus.Connected) return;
        log.LogInformation("Tentando reconectar o controle virtual");
        if (!ConnectVirtual() && virtualPad.Status is VirtualPadStatus.Error) reconnectTimer.Change(10_000, Timeout.Infinite);
    }

    /// <summary>Keys the hook takes from Windows: the paddle keys always; the Share key (its screenshot shortcut)
    /// only while the active profile gives Share a macro, so an unbound Share keeps taking screenshots.</summary>
    public void ApplyTriggers()
    {
        // Share sends PrintScreen through the controller's keyboard (seen in the field log: no modifier). It is taken,
        // with any modifiers, only while Share has a macro; a keyboard PrintScreen then runs the macro too.
        var keyList = BackButtons.Paddles.Select(b => settings.Triggers[b]).ToList();
        if (ShareBound) keyList.Add(settings.Triggers.Share);
        keys.SetWatchedKeys(keyList.Where(k => k != 0).Distinct().ToList());
    }

    /// <summary>Share must be taken from Windows when it runs a macro or is the profile's Shift button.</summary>
    bool ShareBound => settings.Active.Uses(BackButton.Share) || settings.Active.ShiftButton == BackButton.Share;


    readonly ForegroundWatcher foreground;
    /// <summary>Profile the user had before a game switched it automatically (restored when another app comes to the front).</summary>
    int? profileBeforeGame;
    public ForegroundWatcher Foreground => foreground;
    /// <summary>Game whose profile is active automatically, or null.</summary>
    public string? AutoProfileGame { get; private set; }

    void OnForeground(string? exe)
    {
        if (!settings.AutoProfile || IsRecording) return;
        var target = settings.ProfileForGame(exe);
        if (target is int p)
        {
            if (AutoProfileGame is null) profileBeforeGame = settings.ActiveProfile;
            AutoProfileGame = exe;
            bool changed = p != settings.ActiveProfile;
            if (changed) log.LogInformation("Jogo {Exe} em primeiro plano: perfil {Profile}", exe, settings.Profiles[p].Name);
            SwitchProfile(p);
            if (changed) AutoProfileSwitched?.Invoke(exe!, settings.Profiles[p].Name);
        }
        else if (AutoProfileGame is not null && !ForegroundWatcher.IsIgnored(exe))
        {
            log.LogInformation("{Exe} em primeiro plano: volta ao perfil anterior", exe);
            AutoProfileGame = null;
            if (profileBeforeGame is int back) SwitchProfile(back);
            profileBeforeGame = null;
        }
    }
    /// <summary>A game in front switched the profile (for a notification).</summary>
    public event Action<string, string>? AutoProfileSwitched;

    /// <summary>Options toggled from the tray (the open window is told through StateChanged).</summary>
    public void SetOptions(bool? overlay = null, bool? autoProfile = null, bool? notifications = null)
    {
        lock (settingsGate)
        {
            if (overlay is bool o) settings.OverlayEnabled = o;
            if (autoProfile is bool a) settings.AutoProfile = a;
            if (notifications is bool n) settings.Notifications = n;
        }
        log.LogInformation("Opções pela bandeja: painel {O}, perfil por jogo {A}, notificações {N}", settings.OverlayEnabled, settings.AutoProfile, settings.Notifications);
        SaveSoon();
        StateChanged?.Invoke();
    }

    /// <summary>Chosen by the user (tray or window): ends any automatic per-game switch.</summary>
    public void SetActiveProfile(int index)
    {
        if (index == settings.ActiveProfile) return; // the window echoing an automatic switch back
        AutoProfileGame = null; profileBeforeGame = null;
        SwitchProfile(index);
    }

    void SwitchProfile(int index)
    {
        lock (settingsGate)
        {
            index = Math.Clamp(index, 0, AppSettings.ProfileCount - 1);
            if (index == settings.ActiveProfile) return;
            settings.ActiveProfile = index;
            log.LogInformation("Perfil ativo: {Profile}", settings.Active.Name);
            engine.Load(settings.Active);
            ApplyTriggers();
        }
        SaveSoon();
        StateChanged?.Invoke();
    }

    public void SetMacrosEnabled(bool on)
    {
        lock (settingsGate)
        {
            if (settings.MacrosEnabled == on) return;
            settings.MacrosEnabled = on;
            if (!IsRecording) engine.Enabled = on;
        }
        log.LogInformation("Macros {State}", on ? "ligadas" : "desligadas");
        SaveSoon();
        MacrosEnabledChanged?.Invoke(on);
        StateChanged?.Invoke();
    }

    /// <summary>The window edited settings (macros, keys, options): adopt them and save.</summary>
    public void Apply(AppSettings incoming)
    {
        bool profileEdited, keysChanged;
        lock (settingsGate)
        {
            // The window's copy can lag behind an automatic per-game switch or a tray pause; those have their own
            // messages (Op.Profile / Op.Enabled), so the agent keeps its own values instead of reverting them.
            incoming.ActiveProfile = settings.ActiveProfile;
            incoming.MacrosEnabled = settings.MacrosEnabled;
            incoming.StartWithWindows = settings.StartWithWindows; // owned by the Run key
            incoming.LastRunVersion = settings.LastRunVersion;
            // Reloading the engine stops running macros: only do it when the active profile really changed
            // (changing the theme or an option in the window must not cut a turbo held in the game).
            profileEdited = JsonSerializer.Serialize(incoming.Active) != JsonSerializer.Serialize(settings.Active);
            keysChanged = Enum.GetValues<BackButton>().Any(b => incoming.Triggers[b] != settings.Triggers[b]);
            if (incoming.FastPolling != settings.FastPolling) physical.FastPolling = incoming.FastPolling;
            settings = incoming;
            if (profileEdited) engine.Load(settings.Active);
            if (keysChanged && !profileEdited) engine.Load(settings.Active); // drops buttons held under the old keys
            if (keysChanged || profileEdited) ApplyTriggers(); // the Share key is only taken while it has a macro
        }
        log.LogDebug("Configuração recebida da janela (perfil {P}, teclas {K})", profileEdited ? "recarregado" : "igual", keysChanged ? "alteradas" : "iguais");
        SaveSoon();
    }

    public void SetAutostart(bool on)
    {
        if (ReadOnly) return;
        autostart.Set(on);
        settings.StartWithWindows = on;
        SaveSoon();
    }

    public void SaveSoon() => saveTimer.Change(400, Timeout.Infinite);

    public void SaveNow()
    {
        if (ReadOnly) { log.LogDebug("Modo somente leitura: configuração não salva"); return; }
        try { lock (settingsGate) store.Save(settings); }
        catch (Exception ex) { log.LogError(ex, "Falha ao salvar a configuração"); }
    }



    readonly object padGate = new();
    PadState lastRaw;
    Timer? ghostTimer;

    /// <summary>Physical pad → defect correction → games (mixer), recording and the window.</summary>
    void ProcessPad(PadState raw)
    {
        List<(BackButton, bool)>? faceEdges = null;
        lock (padGate)
        {
            lastRaw = raw;
            var s = raw;
            if (settings.FixGhostRbOnDpadDown)
            {
                long now = clock.ElapsedMilliseconds, before = ghostRb.Suppressed;
                ghostRb.Strict = settings.GhostRbStrict;
                s = ghostRb.Apply(raw, now);
                if (ghostRb.Suppressed != before)
                    log.LogDebug("RB fantasma do direcional ↓ ignorado ({N}x, RB {Delta:+0;-0;0} ms em relação ao ↓)", ghostRb.Suppressed, ghostRb.LastDeltaMs);
                // An RB held back to see whether ↓ follows: look again when the window ends, even if the pad is still.
                if (ghostRb.PendingUntil is long due)
                {
                    ghostTimer ??= new Timer(_ => { PadState r; lock (padGate) r = lastRaw; ProcessPad(r); });
                    ghostTimer.Change(Math.Max(1, due - now + 1), Timeout.Infinite);
                }
            }
            s = CaptureShiftFace(s, ref faceEdges);
            if (s != PadState)
            {
                PadState = s;
                mixer.UpdatePhysical(s);
                lock (recordGate) recorder?.Feed(s, clock.ElapsedMilliseconds);
                OnPadStateForRecording(s);
            }
        }
        // outside the pad lock: the engine raises events and may start macro threads
        if (faceEdges is not null) foreach (var (b, down) in faceEdges) engine.OnTrigger(b, down);
    }
    /// <summary>For the status panel.</summary>
    public string ShareStatus => settings.Triggers.Share == 0 ? "sem tecla definida"
        : settings.Active.ShiftButton == BackButton.Share ? $"botão Shift do perfil · a tecla {Names.Key(settings.Triggers.Share)} é segurada pelo app (sem captura de tela)"
        : ShareBound ? $"com macro · a tecla {Names.Key(settings.Triggers.Share)} vira o Share (sem captura de tela)"
        : "sem macro · a captura de tela funciona normal";

    // ---- Shift + face buttons: a face button pressed while Shift is held runs its Shift macro instead of reaching the game ----

    readonly ShiftFaceGate faceGate = new();
    PadState CaptureShiftFace(PadState s, ref List<(BackButton, bool)>? edges)
    {
        int before = edges?.Count ?? 0;
        s = faceGate.Apply(s, engine.ShiftBound, ref edges);
        if (edges is not null) for (int i = before; i < edges.Count; i++) if (edges[i].Item2) log.LogDebug("Shift + {Button}: macro da camada Shift", edges[i].Item1);
        return s;
    }

    // ---- recording from the controller (no window): hold View + press a back button, play, press it again ----
    BackButton? padRecordArmed;   // gesture seen, waiting for View to be released
    BackButton? padRecording;     // recording into this button
    /// <summary>Recording from the controller started (steps = -1) or finished (steps = count).</summary>
    public event Action<BackButton, int>? PadRecording;
    /// <summary>A macro recorded from the controller was saved: profile index, button, steps (for the window's copy).</summary>
    public event Action<int, BackButton, List<MacroStep>>? PadRecorded;

    /// <summary>Back button pressed: true when it was used by the record gesture (then it must not run its macro).</summary>
    bool HandleRecordGesture(BackButton bb)
    {
        if (padRecording is BackButton target)
        {
            if (bb != target) return true; // other back buttons stay quiet while recording
            var steps = StopRecording();
            padRecording = null;
            int profile;
            lock (settingsGate)
            {
                profile = settings.ActiveProfile;
                var binding = settings.Active.Layer(bb, false);
                if (steps.Count > 0)
                {
                    binding.Macro.Steps = steps;
                    if (binding.Macro.Mode == MacroMode.Remap) binding.Macro.Mode = MacroMode.Once;
                    binding.Enabled = true;
                    engine.Load(settings.Active);
                }
            }
            log.LogInformation("Gravação pelo controle em {B} terminada: {N} passos{Saved}", bb, steps.Count, steps.Count > 0 ? " (salva)" : " (nada gravado, macro mantida)");
            Pulse(2);
            if (steps.Count > 0) { SaveSoon(); PadRecorded?.Invoke(profile, bb, steps); }
            PadRecording?.Invoke(bb, steps.Count);
            return true;
        }
        if (padRecordArmed is not null) return true;
        if (!IsRecording && (PadState.Buttons & PadButtons.Back) != 0)
        {
            padRecordArmed = bb;
            log.LogInformation("Gravação pelo controle em {B}: solte o View para começar", bb);
            return true;
        }
        return false;
    }

    /// <summary>Starts the armed recording once View is released (so the View press is not in the macro).</summary>
    void OnPadStateForRecording(PadState s)
    {
        if (padRecordArmed is not BackButton bb || (s.Buttons & PadButtons.Back) != 0) return;
        padRecordArmed = null;
        padRecording = bb;
        StartRecording();
        Pulse(1);
        PadRecording?.Invoke(bb, -1);
    }

    /// <summary>Short vibration as feedback (count pulses), off the input thread.</summary>
    void Pulse(int count) => Task.Run(async () =>
    {
        for (int i = 0; i < count; i++)
        {
            physical.SetRumble(160, 160); await Task.Delay(120);
            physical.SetRumble(0, 0); await Task.Delay(100);
        }
    });
    // ---- recording ----
    public bool IsRecording { get { lock (recordGate) return recorder is not null; } }

    public void StartRecording()
    {
        lock (recordGate)
        {
            recorder = new MacroRecorder();
            recorder.Begin(PadState, clock.ElapsedMilliseconds);
        }
        engine.Enabled = false; // the physical pad drives the recording; macros would pollute it
        log.LogInformation("Gravação iniciada (controle {State})", physical.IsConnected ? $"slot {physical.Slot}" : "não conectado");
    }

    public List<MacroStep> StopRecording()
    {
        List<MacroStep> steps;
        lock (recordGate)
        {
            if (recorder is null) return new();
            steps = recorder.Finish(clock.ElapsedMilliseconds);
            MacroRecorder.ApplyTriggerMode(steps, settings.RecordTriggersFull, settings.FullTriggerThreshold);
            recorder = null;
        }
        engine.Enabled = settings.MacrosEnabled;
        log.LogInformation("Gravação terminada: {N} passos", steps.Count);
        return steps;
    }

    bool disposed;

    public void Dispose()
    {
        if (disposed) return;
        log.LogInformation("Encerrando serviços");
        saveTimer.Dispose();
        reconnectTimer.Dispose();
        SaveNow();
        disposed = true;
        engine.Dispose();
        mixer.SetSink(null);
        modes.Dispose();
        foreground.Dispose();
        keys.Dispose();
        physical.Dispose();
        virtualPad.Dispose();
    }
}
