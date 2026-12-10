using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using GameSirMacros.Core.Engine;
using Microsoft.Extensions.Logging;

namespace GameSirMacros.Infrastructure.Output;

/// <summary>
/// Microsoft GameInput (gameinput.dll shipped with Windows, API v0) used only for output: the four motors of the
/// controller (SetRumbleState: grips + impulse triggers) and its battery. Works for a process in the background.
/// Devices are tracked through GameInput's own connect/disconnect callback; only GameSir devices (VID 3537) are kept,
/// so the virtual Xbox 360 (045E:028E) can never receive its own vibration back.
/// Nothing is ever written to the controller's vendor channel: SetRumbleState is the standard rumble call.
/// </summary>
public sealed unsafe class GameInputDevices : IDisposable
{
    public const ushort GameSirVid = 0x3537;
    const uint KindController = 0x0000000E, KindGamepad = 0x00040000, StatusConnected = 0x1, AsyncEnumeration = 1;
    const uint MotorLow = 1, MotorHigh = 2, MotorLeftTrigger = 4, MotorRightTrigger = 8;

    [DllImport("gameinput.dll", ExactSpelling = true)] static extern int GameInputCreate(out IntPtr gameInput);

    [StructLayout(LayoutKind.Sequential)] struct RumbleParams { public float Low, High, LeftTrigger, RightTrigger; }
    [StructLayout(LayoutKind.Sequential)] struct BatteryState { public float ChargeRate, MaxChargeRate, Remaining, Full; public int Status; }

    sealed record Device(IntPtr Ptr, ushort Vid, ushort Pid, uint Motors);

    static GameInputDevices? instance; // the callback is static (unmanaged), one tracker per process
    readonly ILogger log;
    readonly object gate = new();
    readonly List<Device> devices = new();
    IntPtr gi;
    ulong token;

    GameInputDevices(ILogger log) { this.log = log; }

    /// <summary>Opens GameInput and starts tracking devices; null when GameInput is not available on this PC.</summary>
    public static GameInputDevices? TryCreate(ILogger log)
    {
        try
        {
            if (instance is not null) return instance;
            int hr = GameInputCreate(out var gi);
            if (hr < 0 || gi == IntPtr.Zero) { log.LogInformation("GameInput indisponível (0x{Hr:X8})", hr); return null; }
            var t = new GameInputDevices(log) { gi = gi };
            instance = t;
            // IGameInput v0: 9 RegisterDeviceCallback(device, kind, statusFilter, enumerationKind, context, callback, out token)
            var register = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, IntPtr, IntPtr, ulong*, int>)Slot(gi, 9);
            ulong tok;
            hr = register(gi, IntPtr.Zero, KindController | KindGamepad, StatusConnected, AsyncEnumeration, IntPtr.Zero,
                (IntPtr)(delegate* unmanaged[Stdcall]<ulong, IntPtr, IntPtr, ulong, uint, uint, void>)&OnDevice, &tok);
            if (hr < 0) { log.LogInformation("GameInput: registro de dispositivos falhou (0x{Hr:X8})", hr); t.Dispose(); return null; }
            t.token = tok;
            log.LogInformation("GameInput aberto (saída de vibração e bateria)");
            return t;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or SEHException)
        {
            log.LogInformation("GameInput indisponível: {Error}", ex.Message);
            return null;
        }
    }

    /// <summary>A GameSir device appeared or went away.</summary>
    public event Action? Changed;

    /// <summary>"VID 3537 PID 6701 · 4 motores", or null when no GameSir device is visible to GameInput.</summary>
    public string? Describe()
    {
        lock (gate)
        {
            var d = Pick();
            if (d is null) return null;
            int motors = System.Numerics.BitOperations.PopCount(d.Motors);
            return $"VID {d.Vid:X4} PID {d.Pid:X4} · {motors} motor{(motors == 1 ? "" : "es")}";
        }
    }

    public bool HasDevice { get { lock (gate) return Pick() is not null; } }
    public bool TriggerMotors { get { lock (gate) return Pick() is { } d && (d.Motors & (MotorLeftTrigger | MotorRightTrigger)) != 0; } }

    Device? Pick() => devices.FirstOrDefault(d => d.Vid == GameSirVid && d.Motors != 0);

    public bool Set(in Rumble r)
    {
        lock (gate)
        {
            var d = Pick();
            if (d is null) return false;
            var p = new RumbleParams { Low = r.Low, High = r.High, LeftTrigger = r.LeftTrigger, RightTrigger = r.RightTrigger };
            // IGameInputDevice v0: 10 SetRumbleState(const GameInputRumbleParams*)
            ((delegate* unmanaged[Stdcall]<IntPtr, RumbleParams*, void>)Slot(d.Ptr, 10))(d.Ptr, r.IsOff ? null : &p);
            return true;
        }
    }

    /// <summary>Charge in percent (wireless only, when the controller reports capacity).</summary>
    public int? BatteryPercent
    {
        get
        {
            lock (gate)
            {
                var d = Pick();
                if (d is null) return null;
                BatteryState b;
                // IGameInputDevice v0: 5 GetBatteryState(GameInputBatteryState*)
                ((delegate* unmanaged[Stdcall]<IntPtr, BatteryState*, void>)Slot(d.Ptr, 5))(d.Ptr, &b);
                if (b.Full <= 0 || b.Remaining < 0 || b.Status <= 0) return null;
                return (int)Math.Clamp(Math.Round(b.Remaining / b.Full * 100), 0, 100);
            }
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static void OnDevice(ulong token, IntPtr context, IntPtr device, ulong timestamp, uint current, uint previous)
    {
        try { instance?.Track(device, (current & StatusConnected) != 0); }
        catch { /* never throw into GameInput */ }
    }

    void Track(IntPtr device, bool connected)
    {
        bool changed = false;
        lock (gate)
        {
            var known = devices.FirstOrDefault(d => d.Ptr == device);
            if (connected && known is null)
            {
                // IGameInputDevice v0: 3 GetDeviceInfo → GameInputDeviceInfo* (vendorId @4, productId @6, supportedRumbleMotors @108)
                var info = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr>)Slot(device, 3))(device);
                if (info == IntPtr.Zero) return;
                uint size = *(uint*)info;
                ushort vid = *(ushort*)(info + 4), pid = *(ushort*)(info + 6);
                uint motors = size >= 112 ? *(uint*)(info + 108) : 0;
                ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Slot(device, 1))(device); // AddRef: kept until it goes away
                devices.Add(new Device(device, vid, pid, motors));
                log.LogInformation("GameInput: dispositivo VID {Vid:X4} PID {Pid:X4} conectado (motores 0x{Motors:X})", vid, pid, motors);
                changed = vid == GameSirVid;
            }
            else if (!connected && known is not null)
            {
                devices.Remove(known);
                Release(known.Ptr);
                log.LogInformation("GameInput: dispositivo VID {Vid:X4} PID {Pid:X4} desconectado", known.Vid, known.Pid);
                changed = known.Vid == GameSirVid;
            }
        }
        if (changed) Changed?.Invoke();
    }

    static IntPtr Slot(IntPtr obj, int i) => (*(IntPtr**)obj)[i];
    static void Release(IntPtr obj) { if (obj != IntPtr.Zero) ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Slot(obj, 2))(obj); }

    public void Dispose()
    {
        if (gi == IntPtr.Zero) return;
        try
        {
            // 13 UnregisterCallback(token, timeoutMicroseconds): waits for a callback in progress
            if (token != 0) ((delegate* unmanaged[Stdcall]<IntPtr, ulong, ulong, byte>)Slot(gi, 13))(gi, token, 500_000);
            lock (gate)
            {
                foreach (var d in devices)
                {
                    if (d.Vid == GameSirVid) ((delegate* unmanaged[Stdcall]<IntPtr, RumbleParams*, void>)Slot(d.Ptr, 10))(d.Ptr, null);
                    Release(d.Ptr);
                }
                devices.Clear();
            }
            Release(gi);
        }
        catch (Exception ex) { log.LogDebug(ex, "Erro ao fechar o GameInput"); }
        gi = IntPtr.Zero;
        if (ReferenceEquals(instance, this)) instance = null;
    }
}
