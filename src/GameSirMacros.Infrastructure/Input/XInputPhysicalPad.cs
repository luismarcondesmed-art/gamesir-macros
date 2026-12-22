using GameSirMacros.Core.Abstractions;
using GameSirMacros.Core.Domain;
using GameSirMacros.Infrastructure.Native;
using Microsoft.Extensions.Logging;

namespace GameSirMacros.Infrastructure.Input;

/// <summary>
/// Polls the physical controller through XInput on a dedicated thread: 250 Hz (or 1000 Hz in fast mode) while it is
/// in use. Outside games it slows down in steps while nobody touches it (lower idle CPU), back to full rate on the
/// first input; while a game is in front (<see cref="Responsive"/>) it never reads slower than every 4 ms, so a short
/// tap or the first press after a pause is never missed or late. XInput has no "input arrived" event to wait on.
/// Our own virtual pad's slot is excluded so it is never mistaken for the real one.
/// </summary>
public sealed class XInputPhysicalPad(ILogger<XInputPhysicalPad> log) : IPhysicalPad
{
    // Default 4 ms (250 Hz): over XInput the G7 Pro delivers ~230 new reports/s, so this already sees nearly all of
    // them at ~0.3% of one core. Fast mode: 1 ms (1000 Hz, ~1%) while the player is doing something, back to 4 ms
    // after 250 ms still; resting stick jitter does not count as activity.
    volatile bool fast;
    public bool FastPolling { get => fast; set { fast = value; log.LogInformation("Leitura do controle: {Mode}", value ? "rápida (até 1000 Hz)" : "econômica (250 Hz)"); } }
    const int PollMs = 1, IdlePollMs = 4, IdleAfterMs = 250, StickActivity = 600;
    // Untouched pad: 125 Hz after 10 s, 60 Hz after 1 min (the first press after a long pause waits at most ~16 ms).
    const int RestAfterMs = 10_000, RestPollMs = 8, SleepAfterMs = 60_000, SleepPollMs = 16;
    // Untouched for 5 min (away from the PC, or a game left paused): 30 Hz, near zero CPU; the first press waits at most ~33 ms.
    const int DeepAfterMs = 300_000, DeepPollMs = 33;
    const int IdleScanMs = 500;
    readonly CancellationTokenSource cts = new();
    Thread? thread;
    volatile int generation;
    long heartbeat = Environment.TickCount64;
    volatile int period = IdlePollMs;
    volatile bool responsive;
    public long Recoveries { get; private set; }

    public bool Responsive
    {
        get => responsive;
        set { if (responsive == value) return; responsive = value; log.LogDebug("Leitura do controle: {Mode}", value ? "jogo em primeiro plano, nunca abaixo de 250 Hz" : "fora de jogo, economia quando parado"); }
    }
    public int PollPeriodMs => period;
    public long LoopSilentMs => thread is null ? 0 : Environment.TickCount64 - Interlocked.Read(ref heartbeat);
    public event Action? Polled;

    /// <summary>Time between reads: fast when in use, slower in steps while untouched, but never slower than
    /// <see cref="IdlePollMs"/> while a game is in front.</summary>
    public static int PeriodFor(bool connected, bool fast, bool responsive, long stillMs)
    {
        if (!connected) return IdleScanMs;
        // 5.0-b: in a game, fast mode stays at 1 ms even when the pad rests, so the first press after a pause is not
        // held up to 4 ms waiting for the next read (costs ~1% of one core, only while a game is in front)
        if (fast && (responsive || stillMs <= IdleAfterMs)) return PollMs;
        if (responsive) return IdlePollMs;
        return stillMs > DeepAfterMs ? DeepPollMs : stillMs > SleepAfterMs ? SleepPollMs : stillMs > RestAfterMs ? RestPollMs : IdlePollMs;
    }
    volatile int excluded = -1;
    volatile int slot = -1;
    PadState state;
    bool guideSupported = true;
    long polls, changes, windowPolls, windowChanges;
    long windowStart = Environment.TickCount64, lastChangeAt;
    PadState activeRef;

    /// <summary>Buttons or triggers changed, or a stick moved noticeably since the last activity (not resting jitter).</summary>
    bool IsActivity(in PadState s)
    {
        var r = activeRef;
        return s.Buttons != r.Buttons || s.LeftTrigger != r.LeftTrigger || s.RightTrigger != r.RightTrigger
            || Math.Abs(s.LeftX - r.LeftX) > StickActivity || Math.Abs(s.LeftY - r.LeftY) > StickActivity
            || Math.Abs(s.RightX - r.RightX) > StickActivity || Math.Abs(s.RightY - r.RightY) > StickActivity;
    }
    double peak;
    PadStats stats;

    public PadStats Stats => stats;

    public string? Battery
    {
        get
        {
            var s = slot;
            if (s < 0) return null;
            if (Win32.XInputGetBatteryInformation((uint)s, 0, out var b) != Win32.ERROR_SUCCESS) return null;
            return b.BatteryType switch
            {
                1 => "Com fio",
                0 => null,
                0xFF => "Desconhecida",
                _ => b.BatteryLevel switch { 0 => "Vazia", 1 => "Baixa", 2 => "Média", _ => "Cheia" },
            };
        }
    }

    public bool IsConnected => slot >= 0;
    public int? Slot => slot >= 0 ? slot : null;
    public PadState State => state;
    public event EventHandler<PadState>? StateChanged;
    public event EventHandler<PadConnectionInfo>? ConnectionChanged;

    public void Start()
    {
        if (thread is not null) return;
        StartThread();
        log.LogInformation("Leitura do controle físico iniciada ({Hz} Hz)", fast ? 1000 : 250);
    }

    void StartThread()
    {
        int gen = ++generation;
        Interlocked.Exchange(ref heartbeat, Environment.TickCount64);
        thread = new Thread(() => Loop(gen)) { IsBackground = true, Name = "XInputPoll", Priority = ThreadPriority.AboveNormal };
        thread.Start();
    }

    /// <summary>The read loop stopped answering (stuck in a driver call or a handler): a new thread takes over;
    /// the old one exits by itself if it ever comes back.</summary>
    public void Recover(string why)
    {
        if (thread is null || cts.IsCancellationRequested) return;
        Recoveries++;
        log.LogWarning("Leitura do controle parada há {Ms} ms ({Why}): nova thread de leitura ({N}ª recuperação)", LoopSilentMs, why, Recoveries);
        StartThread();
    }

    /// <summary>Connect/disconnect handlers (vibration backends opening Windows.Gaming.Input/GameInput, mode checks)
    /// can take 150 ms; run on the read thread they held the next read for that long (trace: "intervalo de leitura
    /// máx 147 ms" right at reconnect). They now run in order on the thread pool, never on the read loop.</summary>
    Task connectionChain = Task.CompletedTask;
    readonly object connectionGate = new();
    void RaiseConnection(PadConnectionInfo info)
    {
        lock (connectionGate)
            connectionChain = connectionChain.ContinueWith(_ =>
            {
                try { ConnectionChanged?.Invoke(this, info); }
                catch (Exception ex) { log.LogError(ex, "Erro tratando conexão do controle"); }
            }, TaskScheduler.Default);
    }

    public void ExcludeSlot(int? s)
    {
        excluded = s ?? -1;
        log.LogInformation("Slot XInput do controle virtual: {Slot}", s?.ToString() ?? "nenhum");
        if (slot >= 0 && slot == excluded) slot = -1; // re-scan
    }

    public void SetRumble(byte large, byte small)
    {
        var s = slot;
        if (s < 0) return;
        var v = new Win32.XINPUT_VIBRATION { wLeftMotorSpeed = (ushort)(large * 257), wRightMotorSpeed = (ushort)(small * 257) };
        Win32.XInputSetState((uint)s, ref v);
    }

    public IReadOnlyList<PadState?> ReadAllSlots()
    {
        var list = new PadState?[4];
        for (uint i = 0; i < 4; i++)
            if (Read(i, out var st) == Win32.ERROR_SUCCESS)
            {
                var g = st.Gamepad;
                list[i] = new PadState((PadButtons)g.wButtons, g.bLeftTrigger, g.bRightTrigger, g.sThumbLX, g.sThumbLY, g.sThumbRX, g.sThumbRY);
            }
        return list;
    }

    uint Read(uint i, out Win32.XINPUT_STATE st)
    {
        if (guideSupported)
        {
            try { return Win32.XInputGetStateEx(i, out st); }
            catch (EntryPointNotFoundException) { guideSupported = false; }
        }
        return Win32.XInputGetState(i, out st);
    }

    void Loop(int gen)
    {
        var delay = new Timing.HighResolutionDelay();
        log.LogInformation("Thread de leitura do controle: {Boost}", Platform.ThreadBoost.ForInput());
        uint lastPacket = 0;
        // Fixed-rate schedule (not "sleep 1 ms after the work"), so the loop really reaches 1000 Hz.
        var clock = System.Diagnostics.Stopwatch.StartNew();
        long next = 0;
        const long TicksPerMs = 10_000; // 100 ns units
        long prevIter = 0;
        while (!cts.IsCancellationRequested && gen == generation)
        {
            Interlocked.Exchange(ref heartbeat, Environment.TickCount64);
            long iterAt = Core.Engine.LatencyMetric.Now();
            // only the gap the loop is meant to keep (connected, ≤ 4 ms period) says anything about scheduling delays
            if (prevIter != 0 && slot >= 0 && period <= IdlePollMs) Core.Engine.LatencyTrace.PollGap.RecordSince(prevIter);
            prevIter = iterAt;
            try
            {
                int s = slot;
                if (s < 0)
                {
                    for (uint i = 0; i < 4; i++)
                        if (i != excluded && Read(i, out _) == Win32.ERROR_SUCCESS) { s = (int)i; break; }
                    if (s >= 0)
                    {
                        slot = s;
                        lastPacket = uint.MaxValue; // always emit the first reading
                        lastChangeAt = Environment.TickCount64;
                        log.LogInformation("Controle físico conectado no slot XInput {Slot}", s);
                        RaiseConnection(new PadConnectionInfo { Connected = true, Slot = s });
                    }
                }
                if (s >= 0)
                {
                    long readAt = Core.Engine.LatencyMetric.Now();
                    uint rc = Read((uint)s, out var st);
                    Core.Engine.LatencyTrace.Read.RecordSince(readAt);
                    if (rc != Win32.ERROR_SUCCESS || s == excluded)
                    {
                        slot = -1;
                        log.LogWarning("Controle físico desconectado (slot {Slot})", s);
                        state = PadState.Neutral;
                        StateChanged?.Invoke(this, state);
                        RaiseConnection(new PadConnectionInfo { Connected = false });
                    }
                    else if (gen != generation) break; // replaced while stuck in the read: never deliver a stale state
                    else if (st.dwPacketNumber != lastPacket)
                    {
                        lastPacket = st.dwPacketNumber;
                        changes++;
                        var g = st.Gamepad;
                        state = new PadState((PadButtons)g.wButtons, g.bLeftTrigger, g.bRightTrigger, g.sThumbLX, g.sThumbLY, g.sThumbRX, g.sThumbRY);
                        if (IsActivity(state)) { activeRef = state; lastChangeAt = Environment.TickCount64; }
                        long handleAt = Core.Engine.LatencyMetric.Now();
                        Core.Engine.LatencyTrace.CurrentReadAt = handleAt; // stamped on the state posted to the virtual pad
                        try { StateChanged?.Invoke(this, state); }
                        finally { Core.Engine.LatencyTrace.CurrentReadAt = 0; Core.Engine.LatencyTrace.Handle.RecordSince(handleAt); }
                    }
                }
                Polled?.Invoke();
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Erro lendo o controle físico");
                cts.Token.WaitHandle.WaitOne(500);
            }
            polls++;
            var now = Environment.TickCount64;
            if (now - windowStart >= 1000)
            {
                double secs = (now - windowStart) / 1000.0;
                double rate = (changes - windowChanges) / secs;
                if (rate > peak) peak = rate;
                stats = new PadStats((polls - windowPolls) / secs, rate, changes, peak);
                windowPolls = polls; windowChanges = changes; windowStart = now;
            }
            // Nothing connected: scan twice a second. Connected: see PeriodFor.
            int ms = PeriodFor(slot >= 0, fast, responsive, now - lastChangeAt);
            period = ms;
            long step = ms * TicksPerMs;
            long nowTicks = clock.Elapsed.Ticks; // TimeSpan ticks = 100 ns
            next += step;
            if (next < nowTicks - step) next = nowTicks; // fell behind (PC busy): do not try to catch up
            delay.WaitTicks(next - nowTicks, cts.Token);
        }
    }

    public void Dispose()
    {
        cts.Cancel();
        thread?.Join(500);
    }
}
