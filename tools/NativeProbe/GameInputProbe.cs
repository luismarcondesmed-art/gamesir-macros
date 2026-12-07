using System.Runtime.InteropServices;

namespace NativeProbe;

/// <summary>
/// Minimal read-only access to Microsoft GameInput (gameinput.dll, API v0 shipped with Windows).
/// Only "current reading" calls are used; nothing is written to any device.
/// </summary>
static unsafe class GameInputProbe
{
    const uint KindController = 0x0000000E, KindGamepad = 0x00040000;

    [DllImport("gameinput.dll", ExactSpelling = true)]
    static extern int GameInputCreate(out IntPtr gameInput);

    [StructLayout(LayoutKind.Sequential)]
    struct GamepadState { public uint Buttons; public float LT, RT, LX, LY, RX, RY; }

    static IntPtr Slot(IntPtr obj, int i) => (*(IntPtr**)obj)[i];
    static void Release(IntPtr obj) { if (obj != IntPtr.Zero) ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Slot(obj, 2))(obj); }

    sealed class Seen { public string Name = ""; public bool[] Buttons = Array.Empty<bool>(); public uint Pad; public SortedSet<int> Changed = new(); public uint PadSeen; }

    public static void Run(Action<string> log, TimeSpan duration)
    {
        IntPtr gi;
        try
        {
            int hr = GameInputCreate(out gi);
            if (hr < 0 || gi == IntPtr.Zero) { log($"GameInput: GameInputCreate falhou (0x{hr:X8})"); return; }
        }
        catch (Exception ex) { log("GameInput indisponível: " + ex.Message); return; }
        log("GameInput (gameinput.dll do Windows) aberto.");
        // IGameInput: 0-2 IUnknown, 3 GetCurrentTimestamp, 4 GetCurrentReading
        var getCurrent = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, IntPtr*, int>)Slot(gi, 4);
        var devices = new Dictionary<IntPtr, Seen>();
        log(">>> Mexa um analógico do controle para a sonda encontrá-lo...");
        var ready = DateTime.UtcNow + TimeSpan.FromSeconds(20);
        while (DateTime.UtcNow < ready && !devices.Values.Any(d => d.Name.Contains("VID 3537")))
        {
            foreach (var kind in new[] { KindController, KindGamepad })
            {
                IntPtr reading = IntPtr.Zero;
                if (getCurrent(gi, kind, IntPtr.Zero, &reading) < 0 || reading == IntPtr.Zero) continue;
                try { Inspect(reading, kind, devices, log); } finally { Release(reading); }
            }
            Thread.Sleep(20);
        }
        log(">>> AGORA: aperte L4, L5, R4, R5 (um de cada vez, devagar), espere 3 s, depois A e B.");
        var end = DateTime.UtcNow + duration;
        while (DateTime.UtcNow < end)
        {
            foreach (var kind in new[] { KindController, KindGamepad })
            {
                // Ask once for "any device" (discovers new ones), then per known device: with the virtual
                // ViGEm pad mirroring the GameSir, the "latest of any device" reading is often the virtual one.
                foreach (var dev in new[] { IntPtr.Zero }.Concat(devices.Keys.ToArray()))
                {
                    IntPtr reading = IntPtr.Zero;
                    if (getCurrent(gi, kind, dev, &reading) < 0 || reading == IntPtr.Zero) continue;
                    try { Inspect(reading, kind, devices, log); }
                    finally { Release(reading); }
                }
            }
            Thread.Sleep(5);
        }
        foreach (var d in devices.Values)
            log($"GameInput {d.Name}: botões (controller) que mudaram = {(d.Changed.Count > 0 ? string.Join(", ", d.Changed) : "nenhum")} de {d.Buttons.Length}; gamepad visto = 0x{d.PadSeen:X}");
        Release(gi);
    }

    static void Inspect(IntPtr reading, uint kind, Dictionary<IntPtr, Seen> devices, Action<string> log)
    {
        // IGameInputReading: 3 GetInputKind, 4 GetSequenceNumber, 5 GetTimestamp, 6 GetDevice, 7 GetRawReport,
        // 8 GetControllerAxisCount, 9 GetControllerAxisState, 10 GetControllerButtonCount, 11 GetControllerButtonState,
        // ..., 23 GetGamepadState
        IntPtr device = IntPtr.Zero;
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, void>)Slot(reading, 6))(reading, &device);
        if (device == IntPtr.Zero) return;
        if (!devices.TryGetValue(device, out var seen))
        {
            // IGameInputDevice: 3 GetDeviceInfo → GameInputDeviceInfo* (infoSize u32, vendorId u16, productId u16, ...)
            var info = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr>)Slot(device, 3))(device);
            ushort vid = info == IntPtr.Zero ? (ushort)0 : *(ushort*)(info + 4), pid = info == IntPtr.Zero ? (ushort)0 : *(ushort*)(info + 6);
            seen = devices[device] = new Seen { Name = $"VID {vid:X4} PID {pid:X4}" };
            log($"GameInput: dispositivo {seen.Name}");
        }
        else Release(device);

        if (kind == KindController)
        {
            uint count = ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Slot(reading, 10))(reading);
            if (count == 0 || count > 256) return;
            var state = new bool[count];
            fixed (bool* p = state) ((delegate* unmanaged[Stdcall]<IntPtr, uint, bool*, uint>)Slot(reading, 11))(reading, count, p);
            if (seen.Buttons.Length != count) { seen.Buttons = state; log($"GameInput {seen.Name}: {count} botões (controller)"); return; }
            for (int k = 0; k < count; k++)
                if (state[k] != seen.Buttons[k]) { log($"GameInput {seen.Name} botão {k} {(state[k] ? "APERTADO" : "solto")}"); if (state[k]) seen.Changed.Add(k); }
            seen.Buttons = state;
        }
        else
        {
            GamepadState g;
            if (!((delegate* unmanaged[Stdcall]<IntPtr, GamepadState*, byte>)Slot(reading, 23))(reading, &g).Equals((byte)0) && g.Buttons != seen.Pad)
            {
                log($"GameInput {seen.Name} gamepad: botões 0x{g.Buttons:X}");
                seen.PadSeen |= g.Buttons & ~seen.Pad;
                seen.Pad = g.Buttons;
            }
        }
    }
}
