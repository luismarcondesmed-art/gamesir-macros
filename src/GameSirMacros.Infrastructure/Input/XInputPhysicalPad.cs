using GameSirMacros.Core.Abstractions;
using GameSirMacros.Core.Domain;
using GameSirMacros.Infrastructure.Native;
using Microsoft.Extensions.Logging;

namespace GameSirMacros.Infrastructure.Input;

/// <summary>
/// Polls the physical controller through XInput at 250 Hz on a dedicated thread.
/// Our own virtual pad's slot is excluded so it is never mistaken for the real one.
/// </summary>
public sealed class XInputPhysicalPad(ILogger<XInputPhysicalPad> log) : IPhysicalPad
{
    const int PollMs = 4;
    const int IdleScanMs = 500;
    readonly CancellationTokenSource cts = new();
    Thread? thread;
    volatile int excluded = -1;
    volatile int slot = -1;
    PadState state;
    bool guideSupported = true;
    long polls, changes, windowPolls, windowChanges;
    long windowStart = Environment.TickCount64;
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
        log.LogInformation("Leitura do controle físico iniciada ({Hz} Hz)", 1000 / PollMs);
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
                stats = new PadStats((polls - windowPolls) / secs, (changes - windowChanges) / secs, changes);
                windowPolls = polls; windowChanges = changes; windowStart = now;
            }
            // Nothing connected: scan twice a second instead of spinning at 250 Hz.
            delay.Wait(slot < 0 ? IdleScanMs : PollMs, cts.Token);
        }
    }

    public void Dispose()
    {
        cts.Cancel();
        thread?.Join(500);
    }
}
