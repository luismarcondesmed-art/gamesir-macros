using GameSirMacros.Core.Abstractions;
using GameSirMacros.Core.Domain;
using GameSirMacros.Infrastructure.Native;
using Microsoft.Extensions.Logging;

namespace GameSirMacros.Infrastructure.Input;

/// <summary>
/// Polls the physical controller through XInput on a dedicated thread: 250 Hz (or 1000 Hz in fast mode) while it is
/// in use, slowing down in steps while nobody touches it (lower idle CPU), back to full rate on the first input.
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
        thread = new Thread(Loop) { IsBackground = true, Name = "XInputPoll", Priority = ThreadPriority.AboveNormal };
        thread.Start();
        log.LogInformation("Leitura do controle físico iniciada ({Hz} Hz)", fast ? 1000 : 250);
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

    void Loop()
    {
        var delay = new Timing.HighResolutionDelay();
        uint lastPacket = 0;
        // Fixed-rate schedule (not "sleep 1 ms after the work"), so the loop really reaches 1000 Hz.
        var clock = System.Diagnostics.Stopwatch.StartNew();
        long next = 0;
        const long TicksPerMs = 10_000; // 100 ns units
        while (!cts.IsCancellationRequested)
        {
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
                        ConnectionChanged?.Invoke(this, new PadConnectionInfo { Connected = true, Slot = s });
                    }
                }
                if (s >= 0)
                {
                    if (Read((uint)s, out var st) != Win32.ERROR_SUCCESS || s == excluded)
                    {
                        slot = -1;
                        log.LogWarning("Controle físico desconectado (slot {Slot})", s);
                        state = PadState.Neutral;
                        StateChanged?.Invoke(this, state);
                        ConnectionChanged?.Invoke(this, new PadConnectionInfo { Connected = false });
                    }
                    else if (st.dwPacketNumber != lastPacket)
                    {
                        lastPacket = st.dwPacketNumber;
                        changes++;
                        var g = st.Gamepad;
                        state = new PadState((PadButtons)g.wButtons, g.bLeftTrigger, g.bRightTrigger, g.sThumbLX, g.sThumbLY, g.sThumbRX, g.sThumbRY);
                        if (IsActivity(state)) { activeRef = state; lastChangeAt = Environment.TickCount64; }
                        StateChanged?.Invoke(this, state);
                    }
                }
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
            // Nothing connected: scan twice a second. Connected: 1 ms, or 2 ms once the pad has been still for a while.
            long still = now - lastChangeAt;
            long period = (slot < 0 ? IdleScanMs
                : still > DeepAfterMs ? DeepPollMs
                : still > SleepAfterMs ? SleepPollMs
                : still > RestAfterMs ? RestPollMs
                : !fast || still > IdleAfterMs ? IdlePollMs : PollMs) * TicksPerMs;
            long nowTicks = clock.Elapsed.Ticks; // TimeSpan ticks = 100 ns
            next += period;
            if (next < nowTicks - period) next = nowTicks; // fell behind (PC busy): do not try to catch up
            delay.WaitTicks(next - nowTicks, cts.Token);
        }
    }

    public void Dispose()
    {
        cts.Cancel();
        thread?.Join(500);
    }
}
