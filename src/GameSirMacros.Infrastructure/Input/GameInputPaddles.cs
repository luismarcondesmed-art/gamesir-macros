using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;

namespace GameSirMacros.Infrastructure.Input;

/// <summary>
/// Experimental: reads the GameSir's extra controller buttons through Microsoft GameInput
/// (gameinput.dll, API v0 that ships with Windows). In Xbox (GIP) mode the controller reports
/// 18 buttons: 0–13 are the standard Xbox buttons and 14–17 are assumed to be the back paddles.
/// Only "current reading" calls are used: nothing is ever written to the device.
/// Every change of a button above 13 is logged with its index, so a wrong guess is visible in the log.
/// </summary>
public sealed unsafe class GameInputPaddles : IDisposable
{
    const uint KindController = 0x0000000E; // axis | button | switch
    const ushort GameSirVid = 0x3537;
    const int FirstExtra = 14;

    [DllImport("gameinput.dll", ExactSpelling = true)]
    static extern int GameInputCreate(out IntPtr gameInput);

    static IntPtr Slot(IntPtr obj, int i) => (*(IntPtr**)obj)[i];
    static void Release(IntPtr obj) { if (obj != IntPtr.Zero) ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Slot(obj, 2))(obj); }

    readonly ILogger log;
    readonly Action<int, bool> onExtra;
    readonly Action onFirstReading;
    readonly CancellationTokenSource cts = new();
    readonly Dictionary<IntPtr, (string Name, bool[] Buttons)> devices = new();
    Thread? thread;

    public GameInputPaddles(ILogger log, Action<int, bool> onExtra, Action onFirstReading)
    {
        this.log = log; this.onExtra = onExtra; this.onFirstReading = onFirstReading;
    }

    public int Devices { get; private set; }

    public void Start()
    {
        thread = new Thread(Run) { IsBackground = true, Name = "Paddles (GameInput)", Priority = ThreadPriority.AboveNormal };
        thread.Start();
    }

    void Run()
    {
        IntPtr gi;
        try
        {
            if (GameInputCreate(out gi) < 0 || gi == IntPtr.Zero) { log.LogInformation("GameInput indisponível neste Windows"); return; }
        }
        catch (Exception ex) { log.LogInformation("GameInput indisponível: {Msg}", ex.Message); return; }

        var getCurrent = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, IntPtr*, int>)Slot(gi, 4);
        log.LogInformation("Leitura experimental das pás pelo GameInput iniciada");
        bool first = true;
        long tick = 0;
        try
        {
            while (!cts.IsCancellationRequested)
            {
                // Discovery: "latest reading of any device". Cheap, so it runs every ~0.5 s,
                // or on every tick while no GameSir device is known yet.
                if (devices.Count == 0 || tick++ % 60 == 0)
                {
                    IntPtr r = IntPtr.Zero;
                    if (getCurrent(gi, KindController, IntPtr.Zero, &r) >= 0 && r != IntPtr.Zero)
                    {
                        try { Discover(r); } finally { Release(r); }
                    }
                }
                foreach (var dev in devices.Keys.ToArray())
                {
                    IntPtr r = IntPtr.Zero;
                    if (getCurrent(gi, KindController, dev, &r) < 0 || r == IntPtr.Zero) continue;
                    try
                    {
                        if (first) { first = false; onFirstReading(); }
                        Read(dev, r);
                    }
                    finally { Release(r); }
                }
                Thread.Sleep(devices.Count == 0 ? 500 : 8);
            }
        }
        catch (Exception ex) { log.LogWarning(ex, "Leitura das pás pelo GameInput parou"); }
        finally
        {
            foreach (var (dev, d) in devices)
            {
                for (int i = FirstExtra; i < d.Buttons.Length; i++) if (d.Buttons[i]) onExtra(i, false);
                Release(dev);
            }
            devices.Clear();
            Release(gi);
        }
    }

    void Discover(IntPtr reading)
    {
        IntPtr device = IntPtr.Zero;
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, void>)Slot(reading, 6))(reading, &device);
        if (device == IntPtr.Zero) return;
        if (devices.ContainsKey(device)) { Release(device); return; }
        var info = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr>)Slot(device, 3))(device);
        ushort vid = info == IntPtr.Zero ? (ushort)0 : *(ushort*)(info + 4);
        ushort pid = info == IntPtr.Zero ? (ushort)0 : *(ushort*)(info + 6);
        if (vid != GameSirVid) { Release(device); return; }
        uint count = ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Slot(reading, 10))(reading);
        devices[device] = ($"{vid:X4}:{pid:X4}", new bool[Math.Min(count, 64u)]);
        Devices = devices.Count;
        log.LogInformation("GameInput: controle GameSir {Id} com {N} botões (pás esperadas nos botões {First}+)", $"{vid:X4}:{pid:X4}", count, FirstExtra);
    }

    void Read(IntPtr dev, IntPtr reading)
    {
        var (name, prev) = devices[dev];
        uint count = ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Slot(reading, 10))(reading);
        if (count == 0 || count > 64) return;
        var now = new bool[count];
        fixed (bool* p = now) ((delegate* unmanaged[Stdcall]<IntPtr, uint, bool*, uint>)Slot(reading, 11))(reading, count, p);
        if (prev.Length != count) { devices[dev] = (name, now); return; }
        for (int i = 0; i < count; i++)
        {
            if (now[i] == prev[i]) continue;
            if (i >= FirstExtra)
            {
                log.LogInformation("GameInput {Id}: botão extra {I} {Edge}", name, i, now[i] ? "apertado" : "solto");
                onExtra(i, now[i]);
            }
            else log.LogDebug("GameInput {Id}: botão {I} {Edge}", name, i, now[i] ? "apertado" : "solto");
        }
        devices[dev] = (name, now);
    }

    public void Dispose()
    {
        cts.Cancel();
        thread?.Join(500);
    }
}
