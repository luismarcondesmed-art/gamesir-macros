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
using GameSirMacros.Infrastructure.Output;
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
    readonly Timer healthTimer;
    readonly Timer watchdogTimer;
    readonly OutputPump output;
    readonly ControllerHaptics haptics;
    readonly HapticsPump pump;
    readonly GameDetector detector;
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
        PadMixer mixer, MacroEngine engine, AutostartService autostart, ControllerModeWatcher modes, ILogger<AgentRuntime> log,
        ILoggerFactory? loggers = null)
    {
        this.store = store; this.keys = keys; this.physical = physical; this.virtualPad = virtualPad;
        this.mixer = mixer; this.engine = engine; this.autostart = autostart; this.log = log;
        this.modes = modes;
        foreground = new ForegroundWatcher(log);
        foreground.Changed += OnForeground;
        settings = store.Load();
        saveTimer = new Timer(_ => SaveNow(), null, Timeout.Infinite, Timeout.Infinite);
        healthTimer = new Timer(_ => CheckHealth(), null, Timeout.Infinite, Timeout.Infinite);
        watchdogTimer = new Timer(_ => Watchdog(), null, Timeout.Infinite, Timeout.Infinite);
        output = new OutputPump(s => virtualPad.Submit(s), ex => log.LogError(ex, "Falha ao enviar ao controle virtual"),
            threadInit: () => log.LogInformation("Thread de envio ao controle virtual: {Boost}", GameSirMacros.Infrastructure.Platform.ThreadBoost.ForInput()));
        ILogger Log(string name) => loggers?.CreateLogger(name) ?? log;
        haptics = new ControllerHaptics(physical, () => settings.Haptics.Api, Log("Vibracao"));
        pump = new HapticsPump(haptics, () => settings.Haptics, Log("Vibracao"));
        detector = new GameDetector(foreground, () => settings, Log("Jogos"));
        detector.StatusChanged += OnGameStatus;
    }

    public ControllerHaptics Haptics => haptics;
    public HapticsPump HapticsPump => pump;
    public GameDetector Games => detector;
    /// <summary>Macros may run and the Nexus keys are taken: a game (or this app's window) is in front, or detection is off.</summary>
    public bool GateOpen => !settings.GameDetection.OnlyInGames || detector.Status.Active;
    /// <summary>The game in front changed (status, previous status), for the overlay and notifications.</summary>
    public event Action<GameStatus, GameStatus>? GameChanged;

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
    /// <summary>The panel over the game was switched on or off, moved, or drawn another way: show how it looks now.</summary>
    public event Action? OverlayLookChanged;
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
                if (e.IsDown) log.LogInformation("{B} recebido pela tecla {Key}{Mods}{Src}", bb, Names.Key(e.VirtualKey), e.Modifiers is null ? "" : " com " + e.Modifiers, e.Via is string via ? " (" + via + ")" : e.Injected ? " (injetada)" : "");
                if (!e.IsDown) StopWindowsRepeat(bb);
                else if (!keysForGame) { RunInWindows(bb); return; }
                if (e.IsDown && HandleRecordGesture(bb)) return;
                if (!e.IsDown && (padRecording is not null || padRecordArmed is not null)) return;
                engine.OnTrigger(bb, e.IsDown);
            }
        };
        if (keys is LowLevelKeyboardSource ll) ll.ControllerKeyPassed += OnControllerKeyPassed;
        keys.Start();
        ApplyTriggers();

        modes.Changed += OnModeChanged;
        modes.Start();
        foreground.Start();
        detector.Start();

        ghostRb.Classified += OnGhostEvent;
        physical.StateChanged += (_, raw) => ProcessPad(raw);
        physical.Polled += OnPolled;
        physical.ConnectionChanged += (_, c) =>
        {
            if (!c.Connected)
            {
                lock (padGate) { ghostRb.Reset(); Volatile.Write(ref ghostDueAt, long.MaxValue); }
                mixer.UpdatePhysical(PadState.Neutral);
                pump.Stop("controle desconectado");
                // The release of a paddle held at this moment never comes (Nexus sends the keys and stops when the pad drops):
                // without this its macro would keep running until the next press.
                keys.ReleaseAll();
                CancelPadRecording("controle desconectado");
            }
            // back on: the virtual pad returns in a fraction of a second instead of waiting for the USB to settle
            if (c.Connected) modes.PokeNow(); else modes.Poke();
            lock (settingsGate) ApplyTriggers(); // the back buttons act in Windows only while the controller is on
        };
        physical.FastPolling = settings.FastPolling;
        physical.Responsive = detector.Status.Active;
        LatencyHistory.Load();
        physical.Start();
        haptics.Start();

        virtualPad.Rumble += (_, r) => pump.SetGame(r.Large, r.Small);
        virtualPad.StatusChanged += (_, s) =>
        {
            if (s is not VirtualPadStatus.Connected) pump.Stop("controle virtual " + s);
            if (s is VirtualPadStatus.Error or VirtualPadStatus.NotInstalled) ScheduleHealth(3000);
        };
        engine.MacroStateChanged += (_, e) => { if (e.Running && e.Button is not null && settings.Haptics.PulseOnMacro) pump.Pulse(1, 60, 0.35f); };
        engine.ShiftChanged += (_, down) => { if (down && settings.Haptics.PulseOnMacro) pump.Pulse(1, 45, 0.3f); };
        ConnectVirtual();

        UpdateEngineEnabled();
        engine.Load(settings.Active);
        settings.StartWithWindows = autostart.IsEnabled;
        ScheduleHealth(HealthEveryMs);
        watchdogTimer.Change(WatchdogEveryMs, WatchdogEveryMs);
    }

    // ---- keys from the controller's own keyboard that reached Windows (seen by Raw Input) ----
    /// <summary>Back-button presses that went to Windows because no game was in front (status page).</summary>
    public long PassedOutsideGame { get; private set; }
    /// <summary>"R5 · chrome.exe · 14:02:11": the last of those.</summary>
    public string? LastPassedOutside { get; private set; }
    /// <summary>Keys the controller sent that no back button uses (the Nexus profile has other keys).</summary>
    public IReadOnlyCollection<string> UnknownControllerKeys { get { lock (unknownKeys) return unknownKeys.Select(Names.Key).ToList(); } }
    readonly HashSet<int> unknownKeys = new();
    long passedLoggedAt, missLoggedAt;

    void OnControllerKeyPassed(int vk, bool down, bool deliveredByRawInput)
    {
        var b = settings.Triggers.Resolve(vk);
        long now = Environment.TickCount64;
        if (deliveredByRawInput)
        {
            if (down && now - missLoggedAt > 2000)
            {
                missLoggedAt = now;
                log.LogWarning("{B} (tecla {Key}): o gancho do teclado não pegou a tecla; macro acionada pelo Raw Input (o jogo também recebeu a tecla)",
                    b?.ToString() ?? "?", Names.Key(vk));
            }
            return;
        }
        if (!down) return;
        if (b is BackButton bb)
        {
            if (bb == BackButton.Share && !ShareBound) return; // an unbound Share takes screenshots: that is its job
            var exe = foreground.Info?.Exe ?? "?";
            if (!GateOpen)
            {
                PassedOutsideGame++;
                LastPassedOutside = $"{bb} · {exe} · {DateTime.Now:HH:mm:ss}";
                if (now - passedLoggedAt > 5000)
                {
                    passedLoggedAt = now;
                    log.LogInformation("{B} apertado sem jogo em primeiro plano ({Exe}): a tecla {Key} foi para o Windows. Se {Exe} é um jogo, marque-o como jogo (\"Sempre é jogo\")",
                        bb, exe, Names.Key(vk), exe);
                }
            }
            else log.LogWarning("{B} (tecla {Key}) chegou ao Windows com o jogo em primeiro plano ({Exe})", bb, Names.Key(vk), exe);
            return;
        }
        if (vk == 0x2C) return; // PrintScreen from Share is logged by the hook
        bool fresh; lock (unknownKeys) fresh = unknownKeys.Add(vk);
        if (fresh) log.LogWarning("O controle enviou a tecla {Key} (0x{Vk:X2}), que não está ligada a nenhum botão traseiro. Se as pás mudaram de tecla no Nexus, refaça a detecção das pás no assistente do app",
            Names.Key(vk), vk);
    }

    // ---- watchdog: the threads that carry input must keep running; a stalled one is replaced, the app stays up ----
    const int WatchdogEveryMs = 1000, PollStallMs = 2000, HookStallMs = 3000, DispatchStallMs = 5000, OutputStallMs = 2000;
    const int MaxRecoveriesPer10Min = 5;
    readonly Queue<long> recoveries = new();
    bool outputStallLogged;
    long lastGhostSummary;
    public long WatchdogRecoveries { get; private set; }

    int watchdogBusy;
    long watchdogQuietUntil;
    long lastWatchdogTick = Environment.TickCount64;

    void Watchdog()
    {
        if (disposed || Interlocked.Exchange(ref watchdogBusy, 1) == 1) return;
        try
        {
            // Measured before the quiet-period return: when the tick time was only refreshed after it, every tick of a
            // grace period looked like another 10 s gap and the watchdog stayed asleep until the app restarted
            // (21/12: 456 "Vigia ficou 10 s sem rodar" lines in a row, 20:36 → 21:58).
            long tick = Environment.TickCount64, gap = tick - Interlocked.Exchange(ref lastWatchdogTick, tick);
            // right after sleep every thread looks "stalled": give them a few seconds to wake up
            if (clock.ElapsedMilliseconds < Volatile.Read(ref watchdogQuietUntil)) { keys.Ping(); return; }
            // The watchdog itself did not run for a while: the PC slept (or froze). Its first tick after waking can come
            // before OnResume, and then every thread looks stalled for hours ("parada há 247313125 ms"). Give them the
            // same grace period as a resume instead of replacing healthy threads.
            if (gap > WatchdogEveryMs * 5)
            {
                Volatile.Write(ref watchdogQuietUntil, clock.ElapsedMilliseconds + 10_000);
                log.LogInformation("Vigia ficou {S:0.0} s sem rodar (PC suspenso ou travado): aguardando 10 s antes de verificar as threads", gap / 1000.0);
                keys.Ping();
                return;
            }
            long poll = physical.LoopSilentMs;
            if (poll > PollStallMs && Allow()) physical.Recover($"{poll} ms sem ler");
            if (keys.HookSilentMs > HookStallMs || keys.DispatchBusyMs > DispatchStallMs)
            {
                if (Allow()) keys.Recover("vigia");
            }
            keys.Ping(); // answered by the hook thread's message loop; read on the next tick
            long busy = output.BusyMs;
            if (busy > OutputStallMs && !outputStallLogged) { outputStallLogged = true; log.LogWarning("Envio ao controle virtual travado há {Ms} ms (driver ViGEm não responde)", busy); }
            else if (busy == 0 && outputStallLogged) { outputStallLogged = false; log.LogInformation("Envio ao controle virtual voltou ({Collapsed} estados antigos descartados)", output.Collapsed); }
            if (padRecording is not null && clock.ElapsedMilliseconds - padRecordingSince > MaxPadRecordingMs) CancelPadRecording("esquecida há 10 minutos");
            long now = clock.ElapsedMilliseconds;
            if (now - lastGhostSummary > 3_600_000) { lastGhostSummary = now; lock (padGate) LogGhostSummary(); }
            if (now - lastLatencyLog >= LatencyLogEveryMs) { lastLatencyLog = now; LogLatency(); }
        }
        catch (Exception ex) { log.LogDebug(ex, "Vigia falhou"); }
        finally { Volatile.Write(ref watchdogBusy, 0); }
    }

    // ---- latency trace: one line every 10 s while a game is in front, a warning when a stage had spikes ----
    const int LatencyLogEveryMs = 10_000;
    long lastLatencyLog;
    /// <summary>Latency per game session, last 7 days (Status → Saúde).</summary>
    public LatencyHistory LatencyHistory { get; init; } = new(System.IO.Path.Combine(GameSirMacros.Infrastructure.Logging.LogSetup.Folder, "latencia-7-dias.json"));

    void LogLatency()
    {
        var all = LatencyTrace.All.Select(m => m.Snapshot()).ToArray(); // always read, so each window covers only its 10 s
        if (!physical.Responsive) { LatencyHistory.Idle(DateTime.Now); return; } // outside games nobody feels it; keep the log quiet
        if (lastGame is { Active: true, Testing: false }) LatencyHistory.Add(lastGame.Name ?? lastGame.Exe ?? "?", all[Array.IndexOf(LatencyTrace.All, LatencyTrace.EndToEnd)], all[Array.IndexOf(LatencyTrace.All, LatencyTrace.PollGap)], DateTime.Now);
        var used = all.Where(s => s.Count > 0).ToArray();
        if (used.Length == 0) return;
        log.LogInformation("Latência (10 s, jogo): {Stages}", string.Join(" | ", used.Select(s => s.ToString())));
        var spiky = used.Where(s => s.Spikes > 0).ToArray();
        if (spiky.Length > 0)
            log.LogWarning("Latência: picos em {Stages}", string.Join(", ", spiky.Select(s => $"{s.Name} ({s.Spikes}x, máx {s.MaxMs:0.0} ms)")));
    }

    /// <summary>At most 5 thread replacements in 10 minutes: past that something is badly wrong and replacing more threads would not help.</summary>
    bool Allow()
    {
        long now = clock.ElapsedMilliseconds;
        while (recoveries.Count > 0 && now - recoveries.Peek() > 600_000) recoveries.Dequeue();
        if (recoveries.Count >= MaxRecoveriesPer10Min)
        {
            if (recoveries.Count == MaxRecoveriesPer10Min) { recoveries.Enqueue(now); log.LogError("Vigia: muitas recuperações em 10 minutos; parando de recuperar até a situação mudar"); }
            return false;
        }
        recoveries.Enqueue(now);
        WatchdogRecoveries++;
        return true;
    }

    // ---- self-repair: the virtual pad comes back by itself after a ViGEmBus restart, a driver update or a late install ----
    const int HealthEveryMs = 5000;
    int healthFailures;

    void ScheduleHealth(int ms) { try { healthTimer.Change(ms, Timeout.Infinite); } catch (ObjectDisposedException) { } }

    void CheckHealth()
    {
        if (disposed) return;
        try
        {
            if (virtualPad.Status is VirtualPadStatus.Connected || steppedAside) healthFailures = 0;
            else if (TryReconnect()) healthFailures = 0;
            else healthFailures++;
        }
        catch (Exception ex) { log.LogDebug(ex, "Verificação periódica falhou"); }
        // after a minute of failures (driver missing), look only every 30 s
        ScheduleHealth(healthFailures > 12 ? 30_000 : HealthEveryMs);
    }

    /// <summary>Back from sleep or hibernation: devices may have been re-enumerated while the PC slept.</summary>
    public void OnResume()
    {
        log.LogInformation("Retorno da suspensão: verificando controle, controle virtual e teclas");
        Volatile.Write(ref watchdogQuietUntil, clock.ElapsedMilliseconds + 10_000);
        pump.Stop("retorno da suspensão");
        keys.ReleaseAll(); // a back button held when the PC slept never sends its release: its macro must not keep running
        keys.Rearm();
        modes.Poke();
        foreground.PollNow();
        haptics.Reselect("retorno da suspensão");
        ScheduleHealth(1000);
    }

    /// <summary>Before sleep: nothing may keep vibrating.</summary>
    public void OnSuspend()
    {
        Volatile.Write(ref watchdogQuietUntil, clock.ElapsedMilliseconds + 60_000); // OnResume sets the real grace period
        pump.Stop("suspensão");
    }

    void UpdateEngineEnabled()
    {
        bool want = settings.MacrosEnabled && GateOpen && !IsRecording;
        if (engine.Enabled != want) engine.Enabled = want;
    }

    public OpenGames OpenGames { get; } = new();

    void OnGameStatus(GameStatus s)
    {
        OpenGames.Saw(s);
        GameStatus before;
        lock (settingsGate)
        {
            before = lastGame;
            lastGame = s;
            physical.Responsive = s.Active; // in a game the controller is read at least every 4 ms, even when still
            UpdateEngineEnabled();
            ApplyTriggers();
        }
        // once per Xbox-mode episode (it used to repeat on every alt-tab: 4 times in 3 minutes on 21/12)
        if (s.Active && !s.Testing && modes.Mode == ControllerMode.Xbox && Interlocked.Exchange(ref xboxGameWarned, 1) == 0)
        {
            log.LogWarning("Jogo aberto com o controle no modo Xbox: L4/L5/R4/R5 não chegam ao app nesse modo (feche o Nexus e reconecte o controle para voltar ao modo PC)");
            XboxModeInGame?.Invoke(s);
        }
        // The vibration of the game we leave must not keep playing (alt-tab, crash, another game).
        if (!s.Active || !string.Equals(s.Exe, before.Exe, StringComparison.OrdinalIgnoreCase)) pump.Stop(s.Active ? "outro jogo" : "saiu do jogo");
        GameChanged?.Invoke(s, before);
    }
    GameStatus lastGame = GameStatus.None;
    /// <summary>The game in front, as last reported by the detector.</summary>
    public GameStatus LastGame => lastGame;

    // ---- 5.0-a: never in the path without saying so ----
    // In Xbox mode the controller talks GIP, which XInput apps and HidHide's PC-mode rules do not cover: the game reads it
    // directly and the app sees nothing. Keeping our virtual pad connected then only adds an idle controller in slot 1
    // (some games take it as player 1). So the app steps aside until the controller is back in PC mode.
    volatile bool steppedAside;
    int xboxGameWarned;
    /// <summary>True while the virtual pad is off on purpose: the controller is in Xbox mode, or switched off (like a real
    /// controller, the game then sees it leave and usually pauses).</summary>
    public bool SteppedAside => steppedAside;
    // The physical controller must be hidden before it comes back in PC mode: HidHide only refuses new opens, so a game that
    // opens it in the seconds before hiding keeps reading it, defects included (22/12: ghost RB in the game although the
    // filter hid it on the virtual pad). Hiding does not affect Xbox mode, which is another device (109B/109C).
    long rejoinUntil;
    internal int RejoinMs { get; init; } = 10_000;
    /// <summary>The virtual pad is off on purpose or about to come back: keep the PC-mode controller hidden.</summary>
    public bool KeepHidden => steppedAside || Environment.TickCount64 < Volatile.Read(ref rejoinUntil);
    /// <summary>Raised when the app steps aside (true) or back into the path (false).</summary>
    public event Action<bool>? SteppedAsideChanged;
    /// <summary>Out of the path because of Xbox mode (not because the controller is off): the one worth an alert.</summary>
    public bool XboxMode => modes.Mode == ControllerMode.Xbox;
    /// <summary>The controller's mode changed; raised after <see cref="SteppedAside"/> is up to date.</summary>
    public event Action<ControllerMode>? ModeChanged;
    /// <summary>A game came to the front while the controller is in Xbox mode (once per episode).</summary>
    public event Action<GameStatus>? XboxModeInGame;

    void OnModeChanged(ControllerMode mode)
    {
        StepAside(mode);
        ModeChanged?.Invoke(mode);
        StateChanged?.Invoke();
    }

    void StepAside(ControllerMode mode)
    {
        if (mode != ControllerMode.Xbox) Volatile.Write(ref xboxGameWarned, 0);
        else if (lastGame.Active && !lastGame.Testing && Interlocked.Exchange(ref xboxGameWarned, 1) == 0)
        {
            log.LogWarning("Controle passou para o modo Xbox com o jogo {Exe} aberto: L4/L5/R4/R5 não chegam ao app nesse modo", lastGame.Exe);
            XboxModeInGame?.Invoke(lastGame);
        }
        // "None" (controller off or reconnecting) changes nothing: it comes back within a minute, usually in PC mode
        if (mode == ControllerMode.None) return;
        bool want = mode is ControllerMode.Xbox or ControllerMode.Off && settings.StepAsideInXboxMode && !ReadOnly;
        if (want == steppedAside) return;
        lock (reconnectGate)
        {
            if (!want) Volatile.Write(ref rejoinUntil, Environment.TickCount64 + RejoinMs); // before the flag drops: no gap
            steppedAside = want;
            if (want)
            {
                if (mode == ControllerMode.Xbox) log.LogWarning("Controle no modo Xbox: o app sai do caminho e desliga o controle virtual até o controle voltar ao modo PC (o jogo lê o controle direto, sem macros)");
                else log.LogInformation("Controle desligado: controle virtual desligado até ele voltar");
                mixer.SetSink(null);
                physical.ExcludeSlot(null);
                virtualPad.Disconnect();
            }
            else log.LogInformation("Controle no modo PC: religando o controle virtual");
        }
        if (!want) ScheduleHealth(0);
        SteppedAsideChanged?.Invoke(want);
    }

    /// <summary>"Sempre é jogo" / "Nunca é jogo" / automatic for an executable (tray or window).</summary>
    public void SetGameRule(string exe, bool? isGame)
    {
        if (string.IsNullOrWhiteSpace(exe)) return;
        lock (settingsGate) settings.GameDetection.SetRule(exe, isGame);
        log.LogInformation("Regra de jogo: {Exe} = {Rule}", exe, isGame switch { true => "sempre é jogo", false => "nunca é jogo", _ => "automático" });
        SaveSoon();
        detector.Reevaluate("regra do usuário");
        StateChanged?.Invoke();
    }

    /// <summary>Settings page "Testar": returns the API used and whether the triggers can vibrate.</summary>
    public (string? Api, bool Triggers) TestHaptics(bool triggers)
    {
        haptics.Reselect("teste");
        pump.Test(triggers);
        log.LogInformation("Teste de vibração ({Kind}) via {Api}", triggers ? "gatilhos" : "grips", haptics.Describe());
        return (haptics.Backend, haptics.TriggerMotors);
    }

    public bool ConnectVirtual()
    {
        // same lock as stepping aside, so a connect in flight (start, window, health check) cannot finish after it
        lock (reconnectGate) return ConnectVirtualLocked();
    }

    bool ConnectVirtualLocked()
    {
        if (steppedAside) { log.LogInformation("Controle virtual fica desligado: {Why}", XboxMode ? "o controle está no modo Xbox" : "o controle está desligado"); return false; }
        if (!virtualPad.Connect()) { mixer.SetSink(null); physical.ExcludeSlot(null); return false; }
        var slot = ProbeVirtualSlot();
        if (slot is null)
            log.LogInformation("Usando o slot informado pelo ViGEm: {Reported}", virtualPad.UserIndex?.ToString() ?? "—");
        else if (slot != virtualPad.UserIndex)
            log.LogInformation("Slot informado pelo ViGEm ({Reported}) difere do detectado ({Probed}); usando o detectado", virtualPad.UserIndex?.ToString() ?? "—", slot);
        VirtualSlot = slot ?? virtualPad.UserIndex;
        physical.ExcludeSlot(VirtualSlot);
        mixer.SetSink(output.Post); // the driver call happens on the output thread, never on the read loop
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

    readonly object reconnectGate = new();

    bool TryReconnect()
    {
        if (!Monitor.TryEnter(reconnectGate)) return false; // the window's "reconnect" is already at it
        try
        {
            if (virtualPad.Status is VirtualPadStatus.Connected) return true;
            if (healthFailures < 3 || healthFailures % 6 == 0) log.LogInformation("Tentando reconectar o controle virtual ({Status})", virtualPad.Status);
            return ConnectVirtual();
        }
        finally { Monitor.Exit(reconnectGate); }
    }

    /// <summary>Keys the hook takes from Windows: the paddle keys always; the Share key (its screenshot shortcut)
    /// only while the active profile gives Share a macro, so an unbound Share keeps taking screenshots.</summary>
    public void ApplyTriggers()
    {
        // Share sends PrintScreen through the controller's keyboard (seen in the field log: no modifier). It is taken,
        // with any modifiers, only while Share has a macro; a keyboard PrintScreen then runs the macro too.
        // Outside games the keys belong to Windows again (typing on the numeric keypad, screenshots…). A recording from
        // the controller keeps them, or the back button that ends it would never arrive.
        bool forGame = GateOpen || IsRecording || padRecording is not null || padRecordArmed is not null;
        keysForGame = forGame;
        keys.SetIdleKeys(forGame || !physical.IsConnected ? Array.Empty<int>()
            : BackButtons.Paddles.Where(b => settings.WindowsPaddles.For(b) != PaddleAction.None).Select(b => settings.Triggers[b]).Where(k => k != 0).Distinct().ToList());
        if (!forGame)
        {
            if (keysTaken != false) keys.SetWatchedKeys(Array.Empty<int>());
            keysTaken = false;
            return;
        }
        var keyList = BackButtons.Paddles.Select(b => settings.Triggers[b]).ToList();
        if (ShareBound) keyList.Add(settings.Triggers.Share);
        keys.SetWatchedKeys(keyList.Where(k => k != 0).Distinct().ToList());
        keysTaken = true;
    }
    bool? keysTaken;
    /// <summary>The back-button keys belong to the macros now; false = to the Windows actions.</summary>
    volatile bool keysForGame = true;

    // ---- back buttons in Windows, outside games (5.1) ----
    readonly object repeatGate = new();
    Timer? repeatTimer;
    BackButton? repeating;
    const int RepeatAfterMs = 400, RepeatEveryMs = 70, MaxRepeats = 100;

    /// <summary>Sends the keys to Windows (tests only write them down).</summary>
    public Func<PaddleAction, bool> SendToWindows { get; init; } = WindowsActions.Send;

    void RunInWindows(BackButton b)
    {
        var action = settings.WindowsPaddles.For(b);
        if (action == PaddleAction.None || ReadOnly) return;
        bool sent = SendToWindows(action);
        log.LogInformation("{B} no Windows: {Action}{Result}", b, action, sent ? "" : " (recusado pelo Windows)");
        if (!sent || !WindowsActions.Repeats(action)) return;
        lock (repeatGate)
        {
            repeatTimer?.Dispose();
            repeating = b;
            int left = MaxRepeats; // a release that never arrives must not run the volume forever
            repeatTimer = new Timer(_ => { if (repeating == b && left-- > 0) SendToWindows(action); }, null, RepeatAfterMs, RepeatEveryMs);
        }
    }

    void StopWindowsRepeat(BackButton b)
    {
        lock (repeatGate) { if (repeating != b) return; repeating = null; repeatTimer?.Dispose(); repeatTimer = null; }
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
    public void SetOptions(bool? overlay = null, bool? autoProfile = null, bool? notifications = null, bool? onlyInGames = null, OverlayPosition? overlayPosition = null)
    {
        lock (settingsGate)
        {
            if (overlay is bool o) settings.OverlayEnabled = o;
            if (overlayPosition is OverlayPosition where) settings.OverlayPosition = where;
            if (autoProfile is bool a) settings.AutoProfile = a;
            if (notifications is bool n) settings.Notifications = n;
            if (onlyInGames is bool g && g != settings.GameDetection.OnlyInGames)
            {
                settings.GameDetection.OnlyInGames = g;
                UpdateEngineEnabled();
                ApplyTriggers();
            }
        }
        log.LogInformation("Opções pela bandeja: painel {O} ({Where}), perfil por jogo {A}, notificações {N}, macros só em jogos {G}", settings.OverlayEnabled, settings.OverlayPosition, settings.AutoProfile, settings.Notifications, settings.GameDetection.OnlyInGames);
        SaveSoon();
        StateChanged?.Invoke();
        if (overlay is not null || overlayPosition is not null) OverlayLookChanged?.Invoke();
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
            UpdateEngineEnabled();
        }
        log.LogInformation("Macros {State}", on ? "ligadas" : "desligadas");
        if (!on) pump.Stop("macros pausadas");
        SaveSoon();
        MacrosEnabledChanged?.Invoke(on);
        StateChanged?.Invoke();
    }

    /// <summary>The window edited settings (macros, keys, options): adopt them and save.</summary>
    public void Apply(AppSettings incoming)
    {
        bool profileEdited, keysChanged, asideChanged, lookChanged, paddlesChanged;
        lock (settingsGate)
        {
            // The window's copy can lag behind an automatic per-game switch or a tray pause; those have their own
            // messages (Op.Profile / Op.Enabled), so the agent keeps its own values instead of reverting them.
            incoming.ActiveProfile = settings.ActiveProfile;
            incoming.MacrosEnabled = settings.MacrosEnabled;
            incoming.StartWithWindows = settings.StartWithWindows; // owned by the Run key
            incoming.LastRunVersion = settings.LastRunVersion;
            // "always / never a game" can be set from the tray too: the lists have their own message (Op.GameRule)
            incoming.GameDetection.Always = settings.GameDetection.Always;
            incoming.GameDetection.Never = settings.GameDetection.Never;
            bool gamesChanged = incoming.GameDetection.OnlyInGames != settings.GameDetection.OnlyInGames
                || !incoming.Profiles.SelectMany(p => p.Games).SequenceEqual(settings.Profiles.SelectMany(p => p.Games));
            bool apiChanged = incoming.Haptics.Api != settings.Haptics.Api;
            asideChanged = incoming.StepAsideInXboxMode != settings.StepAsideInXboxMode;
            lookChanged = (incoming.OverlayEnabled, incoming.OverlayPosition, incoming.OverlayOpacity, incoming.OverlayDetailed)
                != (settings.OverlayEnabled, settings.OverlayPosition, settings.OverlayOpacity, settings.OverlayDetailed);
            // Reloading the engine stops running macros: only do it when the active profile really changed
            // (changing the theme or an option in the window must not cut a turbo held in the game).
            profileEdited = JsonSerializer.Serialize(incoming.Active) != JsonSerializer.Serialize(settings.Active);
            keysChanged = Enum.GetValues<BackButton>().Any(b => incoming.Triggers[b] != settings.Triggers[b]);
            paddlesChanged = JsonSerializer.Serialize(incoming.WindowsPaddles) != JsonSerializer.Serialize(settings.WindowsPaddles);
            if (undo is { } u && JsonSerializer.Serialize(incoming.Profiles[u.Profile][u.Button]) != JsonSerializer.Serialize(settings.Profiles[u.Profile][u.Button])) undo = null; // edited since
            if (incoming.FastPolling != settings.FastPolling) physical.FastPolling = incoming.FastPolling;
            settings = incoming;
            if (profileEdited) engine.Load(settings.Active);
            if (keysChanged && !profileEdited) engine.Load(settings.Active); // drops buttons held under the old keys
            if (keysChanged || profileEdited || gamesChanged || paddlesChanged) ApplyTriggers(); // the Share key is only taken while it has a macro
            if (gamesChanged) UpdateEngineEnabled();
            if (apiChanged) haptics.Reselect("método escolhido nas configurações");
            if (gamesChanged) detector.Reevaluate("configuração de jogos");
        }
        pump.Refresh(); // intensity or trigger mode may have changed
        if (lookChanged) OverlayLookChanged?.Invoke();
        if (asideChanged) Task.Run(() => OnModeChanged(modes.Mode)); // acts at once if the controller is in Xbox mode now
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

    public void SaveSoon() { try { saveTimer.Change(400, Timeout.Infinite); } catch (ObjectDisposedException) { } }

    int saveFailures;
    public void SaveNow()
    {
        if (ReadOnly) { log.LogDebug("Modo somente leitura: configuração não salva"); return; }
        try { lock (settingsGate) store.Save(settings); saveFailures = 0; }
        catch (Exception ex)
        {
            log.LogError(ex, "Falha ao salvar a configuração");
            // an antivirus or a backup can hold the file for a moment: try again instead of losing the change
            if (!disposed && ++saveFailures <= 10) try { saveTimer.Change(5000, Timeout.Infinite); } catch (ObjectDisposedException) { }
        }
    }



    readonly object padGate = new();
    PadState lastRaw;
    /// <summary>When the ghost filter wants another look with the same raw state (ms on <see cref="clock"/>), or MaxValue.
    /// Checked by the read loop after every read (≤ 4 ms in games), not by a thread-pool timer (15.6 ms granularity).</summary>
    long ghostDueAt = long.MaxValue;
    bool ghostActive;

    /// <summary>Read loop tick: re-run the filter when a time-based decision is due (pending window, recovered tap).</summary>
    void OnPolled()
    {
        if (Volatile.Read(ref ghostDueAt) > clock.ElapsedMilliseconds) return;
        PadState r;
        lock (padGate) r = lastRaw;
        ProcessPad(r);
    }

    // ---- ghost RB: statistics and rate-limited diagnostics ----
    int ghostLogBudget = 20;
    long ghostLogWindow, ghostSummaryCount;

    void OnGhostEvent(GhostEvent e)
    {
        // runs under the pad lock on the read thread: only cheap, buffered log calls, at most 20 a second
        long sec = e.AtMs / 1000;
        if (sec != ghostLogWindow) { ghostLogWindow = sec; ghostLogBudget = 20; }
        if (ghostLogBudget <= 0) return;
        ghostLogBudget--;
        switch (e.Verdict)
        {
            case GhostVerdict.Ghost:
                log.LogDebug("RB fantasma do direcional ↓ ignorado ({N}x, RB {Delta:+0;-0;0} ms em relação ao ↓)", ghostRb.Suppressed, e.DeltaMs);
                break;
            case GhostVerdict.TapRecovered:
                log.LogDebug("Toque rápido no RB enviado depois da espera ({Ms} ms, {N}x)", e.DeltaMs, ghostRb.Recovered);
                break;
            case GhostVerdict.RealWithDownHeld:
                log.LogDebug("RB real com ↓ já segurado há {Ms} ms", e.DeltaMs);
                break;
            case GhostVerdict.GhostEnded when e.DeltaMs >= 0:
                log.LogDebug("RB fantasma ficou fechado {Ms} ms depois de soltar ↓", e.DeltaMs);
                break;
            case GhostVerdict.GhostPromoted:
                log.LogDebug("RB era real: continuou {Ms} ms depois de um ↓ de instante; liberado para o jogo ({N}x)", e.DeltaMs, ghostRb.Promoted);
                break;
            case GhostVerdict.RealEnded:
                log.LogDebug("RB real: apertado por {Ms} ms", e.DeltaMs);
                break;
            case GhostVerdict.GhostBounced:
                log.LogDebug("RB oscilou {N}x com o ↓ segurado: escondido do jogo", e.DeltaMs);
                break;
        }
    }

    /// <summary>One line with the filter's numbers (hourly and at exit), for tuning the windows from real use.</summary>
    void LogGhostSummary(bool force = false)
    {
        var g = ghostRb;
        long total = g.Suppressed + g.Recovered + g.Delayed;
        if (total == ghostSummaryCount && !force) return;
        ghostSummaryCount = total;
        log.LogInformation("RB fantasma: {S} filtrados (RB até {Lead} ms antes / {Lag} ms depois do ↓), {R} toques recuperados, {D} RB reais esperaram {W} ms, contato preso após ↓ até {Sticky} ms, {P} RB reais recuperados de um ↓ falso, {B} oscilações escondidas",
            g.Suppressed, g.MaxLeadMs, g.MaxLagMs, g.Recovered, g.Delayed, g.PreWindowMs, g.MaxStickyMs, g.Promoted, g.Bounces);
    }

    public GhostFilter GhostRb => ghostRb;

    /// <summary>Physical pad → defect correction → games (mixer), recording and the window.</summary>
    void ProcessPad(PadState raw)
    {
        List<(BackButton, bool)>? faceEdges = null;
        lock (padGate)
        {
            lastRaw = raw;
            pump.SetTriggers(raw.LeftTrigger, raw.RightTrigger);
            var s = raw;
            if (settings.FixGhostRbOnDpadDown)
            {
                ghostActive = true;
                ghostRb.Strict = settings.GhostRbStrict;
                s = ghostRb.Apply(raw, clock.ElapsedMilliseconds);
                Volatile.Write(ref ghostDueAt, ghostRb.PendingUntil ?? long.MaxValue);
            }
            else if (ghostActive)
            {
                ghostActive = false;
                ghostRb.Reset();
                Volatile.Write(ref ghostDueAt, long.MaxValue);
            }
            s = CaptureShiftFace(s, ref faceEdges);
            if (s != PadState)
            {
                PadState = s;
                mixer.UpdatePhysical(s);
                if (settings.CaptureLastPlay && GateOpen) history.Add(s, clock.ElapsedMilliseconds);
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
    long padRecordingSince;
    const int MaxPadRecordingMs = 10 * 60_000;
    /// <summary>A recording started from the controller is running (the window must not end it).</summary>
    public bool IsPadRecording => padRecording is not null;

    /// <summary>Ends a recording made from the controller that can no longer be finished, so the macros come back.</summary>
    void CancelPadRecording(string why)
    {
        if ((padRecording ?? padRecordArmed) is not BackButton bb) return;
        padRecordArmed = null; padRecording = null;
        StopRecording();
        lock (settingsGate) ApplyTriggers();
        log.LogInformation("Gravação pelo controle em {B} cancelada: {Why} (macro mantida)", bb, why);
        PadRecording?.Invoke(bb, 0);
    }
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
            lock (settingsGate) ApplyTriggers(); // a recording that ended outside a game gives the keys back
            int profile = StoreRecorded(bb, steps);
            log.LogInformation("Gravação pelo controle em {B} terminada: {N} passos{Saved}", bb, steps.Count, steps.Count > 0 ? " (salva)" : " (nada gravado, macro mantida)");
            Announce(profile, bb, steps);
            return true;
        }
        if (padRecordArmed is BackButton armed)
        {
            if (bb == armed && settings.CaptureLastPlay) SaveLastPlay(bb);
            return true;
        }
        if (!IsRecording && (PadState.Buttons & PadButtons.Back) != 0)
        {
            padRecordArmed = bb;
            log.LogInformation("Gravação pelo controle em {B}: solte o View para começar", bb);
            return true;
        }
        return false;
    }

    // ---- the play just made becomes a macro (5.1): hold View, press the back button twice ----
    readonly PlayHistory history = new(); // under padGate

    void SaveLastPlay(BackButton bb)
    {
        List<MacroStep> steps;
        lock (padGate)
        {
            padRecordArmed = null; // letting View go must not start a recording
            steps = history.LastPlay(clock.ElapsedMilliseconds);
            history.Clear();
        }
        MacroRecorder.ApplyTriggerMode(steps, settings.RecordTriggersFull, settings.FullTriggerThreshold);
        int profile = StoreRecorded(bb, steps);
        log.LogInformation("Última jogada em {B}: {N} passos, {Ms} ms{Saved}", bb, steps.Count, steps.Sum(s => s.DurationMs), steps.Count > 0 ? " (salva)" : " (nada para guardar, macro mantida)");
        lock (settingsGate) ApplyTriggers();
        Announce(profile, bb, steps);
    }

    int StoreRecorded(BackButton bb, List<MacroStep> steps)
    {
        lock (settingsGate)
        {
            int profile = settings.ActiveProfile;
            if (steps.Count == 0) return profile;
            var binding = settings.Active.Layer(bb, false);
            undo = (profile, bb, JsonSerializer.Serialize(binding));
            binding.Macro.Steps = steps;
            if (binding.Macro.Mode == MacroMode.Remap) binding.Macro.Mode = MacroMode.Once;
            binding.Enabled = true;
            engine.Load(settings.Active);
            return profile;
        }
    }

    void Announce(int profile, BackButton bb, List<MacroStep> steps)
    {
        Pulse(steps.Count > 0 ? 2 : 3);
        if (steps.Count > 0) { SaveSoon(); PadRecorded?.Invoke(profile, bb, steps); StateChanged?.Invoke(); }
        PadRecording?.Invoke(bb, steps.Count);
    }

    /// <summary>What the last recording from the controller replaced, for the tray's "undo".</summary>
    (int Profile, BackButton Button, string Binding)? undo;
    public BackButton? CanUndoRecording => undo?.Button;
    /// <summary>A binding was put back as it was before a recording (for the window's copy).</summary>
    public event Action<int, ButtonBinding>? RecordingUndone;

    public void UndoRecording()
    {
        ButtonBinding old; int profile;
        lock (settingsGate)
        {
            if (undo is not { } u) return;
            undo = null;
            profile = u.Profile;
            old = JsonSerializer.Deserialize<ButtonBinding>(u.Binding)!;
            var binding = settings.Profiles[profile][u.Button];
            binding.Macro = old.Macro; binding.Enabled = old.Enabled;
            if (profile == settings.ActiveProfile) { engine.Load(settings.Active); ApplyTriggers(); }
        }
        log.LogInformation("Gravação em {B} desfeita: macro anterior de volta", old.Button);
        SaveSoon();
        RecordingUndone?.Invoke(profile, old);
        StateChanged?.Invoke();
    }

    /// <summary>Starts the armed recording once View is released (so the View press is not in the macro).</summary>
    void OnPadStateForRecording(PadState s)
    {
        if (padRecordArmed is not BackButton bb || (s.Buttons & PadButtons.Back) != 0) return;
        padRecordArmed = null;
        padRecording = bb;
        padRecordingSince = clock.ElapsedMilliseconds;
        StartRecording();
        Pulse(1);
        PadRecording?.Invoke(bb, -1);
    }

    /// <summary>Short vibration as feedback of the recording gesture (count pulses), played over the game's vibration.</summary>
    void Pulse(int count) => pump.Pulse(count, 120, 0.63f, 100, always: true);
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
        UpdateEngineEnabled();
        log.LogInformation("Gravação terminada: {N} passos", steps.Count);
        return steps;
    }

    bool disposed;

    public void Dispose()
    {
        if (disposed) return;
        log.LogInformation("Encerrando serviços");
        disposed = true;
        LatencyHistory.Flush();
        saveTimer.Dispose();
        healthTimer.Dispose();
        watchdogTimer.Dispose();
        lock (repeatGate) { repeating = null; repeatTimer?.Dispose(); }
        lock (padGate) LogGhostSummary(force: true);
        SaveNow();
        detector.Dispose();
        pump.Dispose();     // motors off before anything else goes away
        haptics.Dispose();
        engine.Dispose();
        mixer.SetSink(null);
        output.Dispose();
        modes.Dispose();
        foreground.Dispose();
        keys.Dispose();
        physical.Dispose();
        virtualPad.Dispose();
    }
}
