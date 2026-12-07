using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using GameSirMacros.Core.Abstractions;
using GameSirMacros.Core.Domain;
using GameSirMacros.Core.Engine;
using GameSirMacros.Infrastructure.Platform;
using Microsoft.Extensions.Logging;

namespace GameSirMacros.App.Services;

/// <summary>
/// Composition root at runtime: wires the keyboard trigger source, the physical controller,
/// the macro engine, the mixer and the virtual pad, and owns the settings.
/// </summary>
public sealed class MacroRuntime : IDisposable
{
    readonly ISettingsStore store;
    readonly IKeyTriggerSource keys;
    readonly IPhysicalPad physical;
    readonly IVirtualPad virtualPad;
    readonly PadMixer mixer;
    readonly MacroEngine engine;
    readonly AutostartService autostart;
    readonly GameSirMacros.Infrastructure.Input.PaddleSource paddles;
    readonly ILogger<MacroRuntime> log;
    readonly Timer saveTimer;
    readonly Timer reconnectTimer;
    readonly Stopwatch clock = Stopwatch.StartNew();
    readonly object recordGate = new();
    MacroRecorder? recorder;
    bool started;
    readonly System.Windows.Threading.Dispatcher? ui = System.Windows.Threading.Dispatcher.FromThread(Thread.CurrentThread);

    public MacroRuntime(ISettingsStore store, IKeyTriggerSource keys, IPhysicalPad physical, IVirtualPad virtualPad,
        PadMixer mixer, MacroEngine engine, AutostartService autostart, GameSirMacros.Infrastructure.Input.PaddleSource paddles, ILogger<MacroRuntime> log)
    {
        this.store = store; this.keys = keys; this.physical = physical; this.virtualPad = virtualPad;
        this.mixer = mixer; this.engine = engine; this.autostart = autostart; this.log = log;
        this.paddles = paddles;
        Settings = store.Load();
        saveTimer = new Timer(_ => SaveNow(), null, Timeout.Infinite, Timeout.Infinite);
        reconnectTimer = new Timer(_ => TryReconnect(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public AppSettings Settings { get; }
    public IPhysicalPad Physical => physical;
    public IVirtualPad Virtual => virtualPad;
    public IKeyTriggerSource Keys => keys;
    public MacroEngine Engine => engine;
    public PadMixer Mixer => mixer;
    public GameSirMacros.Infrastructure.Input.PaddleSource Paddles => paddles;
    /// <summary>Last back-button signal and where it came from (status panel).</summary>
    public string? LastBackSignal { get; private set; }
    /// <summary>XInput slot our virtual pad really occupies (probed), or null.</summary>
    public int? VirtualSlot { get; private set; }
    public DateTime StartedAt { get; } = DateTime.Now;

    public event EventHandler<PadState>? PhysicalStateChanged;

    public void Start()
    {
        if (started) return;
        started = true;
        log.LogInformation("Iniciando serviços");

        keys.KeyChanged += (_, e) =>
        {
            var b = Settings.Triggers.Resolve(e.VirtualKey);
            if (b is BackButton bb)
            {
                if (e.IsDown) LastBackSignal = $"{bb} · tecla {Names.Key(e.VirtualKey)}{(e.Injected ? " (enviada pelo Nexus)" : " (teclado/HID)")} · {DateTime.Now:HH:mm:ss}";
                if (e.IsDown) log.LogInformation("{B} recebido pela tecla {Key}{Src}", bb, Names.Key(e.VirtualKey), e.Injected ? " (injetada)" : "");
                engine.OnTrigger(bb, e.IsDown);
            }
        };
        keys.Start();
        ApplyTriggers();

        paddles.PaddleChanged += (bb, down) =>
        {
            if (down) LastBackSignal = $"{bb} · pá nativa do controle · {DateTime.Now:HH:mm:ss}";
            engine.OnTrigger(bb, down);
        };
        paddles.Start();

        physical.StateChanged += (_, s) =>
        {
            mixer.UpdatePhysical(s);
            lock (recordGate) recorder?.Feed(s, clock.ElapsedMilliseconds);
            PhysicalStateChanged?.Invoke(this, s);
        };
        physical.ConnectionChanged += (_, c) => { if (!c.Connected) mixer.UpdatePhysical(PadState.Neutral); };
        physical.Start();

        virtualPad.Rumble += (_, r) => { if (Settings.RumblePassthrough) physical.SetRumble(r.Large, r.Small); };
        virtualPad.StatusChanged += (_, s) =>
        {
            if (s is VirtualPadStatus.Error) reconnectTimer.Change(3000, Timeout.Infinite);
        };
        ConnectVirtual();

        engine.Enabled = Settings.MacrosEnabled;
        engine.Load(Settings.Active);

        // The Run key is the source of truth (the installer may set it): keep it pointing at this exe.
        try
        {
            if (ReadOnly) { }
            else if (autostart.HasEntry) { Settings.StartWithWindows = true; if (!autostart.IsEnabled) autostart.Set(true); }
            else if (Settings.StartWithWindows) autostart.Set(true);
        }
        catch (Exception ex) { log.LogWarning(ex, "Não foi possível ajustar o início automático"); }
    }

    public bool ConnectVirtual()
    {
        if (!virtualPad.Connect()) { mixer.SetSink(null); physical.ExcludeSlot(null); return false; }
        var slot = ProbeVirtualSlot();
        if (slot != virtualPad.UserIndex)
            log.LogInformation("Slot informado pelo ViGEm ({Reported}) difere do detectado ({Probed}); usando o detectado", virtualPad.UserIndex?.ToString() ?? "—", slot?.ToString() ?? "—");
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
            log.LogWarning("Não foi possível detectar o slot do controle virtual");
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

    public void ApplyTriggers() => keys.SetWatchedKeys(Enum.GetValues<BackButton>().Select(b => Settings.Triggers[b]).Where(k => k != 0).Distinct().ToList());

    public void SetActiveProfile(int index)
    {
        if (index == Settings.ActiveProfile) return;
        Settings.ActiveProfile = Math.Clamp(index, 0, AppSettings.ProfileCount - 1);
        log.LogInformation("Perfil ativo: {Profile}", Settings.Active.Name);
        engine.Load(Settings.Active);
        SaveSoon();
    }

    /// <summary>Raised when macros are switched on/off by the user (not by recording).</summary>
    public event Action<bool>? MacrosEnabledChanged;

    public void SetMacrosEnabled(bool on)
    {
        if (Settings.MacrosEnabled == on) return;
        Settings.MacrosEnabled = on;
        engine.Enabled = on;
        SaveSoon();
        MacrosEnabledChanged?.Invoke(on);
    }

    /// <summary>Called after any edit of the active profile.</summary>
    public void ProfileEdited()
    {
        engine.Load(Settings.Active);
        SaveSoon();
    }

    public void SetAutostart(bool on)
    {
        Settings.StartWithWindows = on;
        autostart.Set(on);
        SaveSoon();
    }

    public void SaveSoon() => saveTimer.Change(400, Timeout.Infinite);

    /// <summary>QA/screenshot mode: never write settings (another instance may be in use).</summary>
    public bool ReadOnly { get; set; }

    /// <summary>
    /// Saves on the UI thread (where all edits happen), so serialization never races an edit.
    /// From other threads the save is queued there.
    /// </summary>
    public void SaveNow()
    {
        if (ReadOnly) { log.LogDebug("Modo somente leitura: configuração não salva"); return; }
        if (ui is not null && !ui.CheckAccess() && !disposed && !ui.HasShutdownStarted) { ui.BeginInvoke(SaveNow); return; }
        try { lock (Settings) store.Save(Settings); }
        catch (Exception ex) { log.LogError(ex, "Falha ao salvar a configuração"); }
    }

    // ---- recording ----
    public bool IsRecording { get { lock (recordGate) return recorder is not null; } }

    public void StartRecording()
    {
        lock (recordGate)
        {
            recorder = new MacroRecorder();
            recorder.Begin(physical.State, clock.ElapsedMilliseconds);
        }
        engine.Enabled = false; // the physical pad drives the recording; macros would pollute it
        log.LogInformation("Gravação iniciada (controle {State})", physical.IsConnected ? $"slot {physical.Slot}" : "não conectado");
    }

    public List<MacroStep> StopRecording()
    {
        List<MacroStep> steps;
        lock (recordGate)
        {
            steps = recorder?.Finish(clock.ElapsedMilliseconds) ?? new();
            MacroRecorder.ApplyTriggerMode(steps, Settings.RecordTriggersFull, Settings.FullTriggerThreshold);
            recorder = null;
        }
        engine.Enabled = Settings.MacrosEnabled;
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
        paddles.Dispose();
        keys.Dispose();
        physical.Dispose();
        virtualPad.Dispose();
    }
}
