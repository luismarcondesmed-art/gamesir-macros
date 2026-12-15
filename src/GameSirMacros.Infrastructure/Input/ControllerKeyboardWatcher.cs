using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Extensions.Logging;

namespace GameSirMacros.Infrastructure.Input;

/// <summary>
/// Second, read-only view of the keyboard through Raw Input (RIDEV_INPUTSINK, works in the background), which tells
/// which device each key came from. Only keys from the GameSir controller's own keyboard (VID 3537, PC mode) are reported.
/// A key that the low-level hook swallows never reaches Raw Input (checked on Windows 11: the hook runs first and a
/// swallowed key is gone), so a watched controller key seen here is one the hook missed — Windows skipped the hook
/// (LowLevelHooksTimeout) or it was not installed yet — and it is delivered from here instead, without doubles.
/// Nothing is ever sent to the device.
/// </summary>
public sealed class ControllerKeyboardWatcher(ILogger log) : IDisposable
{
    /// <summary>(virtual key, is down) for a key from the controller's keyboard. Raised on the Raw Input thread: return fast.</summary>
    public event Action<int, bool>? Key;
    public bool IsRunning { get; private set; }
    public long KeysSeen => Interlocked.Read(ref keysSeen);

    long keysSeen;
    Thread? thread;
    volatile uint threadId;
    WndProc? proc; // keep the delegate alive
    readonly Dictionary<IntPtr, bool> fromController = new();

    /// <summary>A Raw Input device interface path of the GameSir controller (any of its keyboard collections).</summary>
    public static bool IsControllerDevice(string? path) =>
        path is not null && path.Contains("VID_3537", StringComparison.OrdinalIgnoreCase);

    public void Start()
    {
        if (thread is not null) return;
        var ready = new ManualResetEventSlim();
        thread = new Thread(() => Loop(ready)) { IsBackground = true, Name = "RawKeyboard", Priority = ThreadPriority.AboveNormal };
        thread.Start();
        ready.Wait(3000);
    }

    void Loop(ManualResetEventSlim ready)
    {
        try
        {
            threadId = GetCurrentThreadId();
            proc = WindowProc;
            var cls = new WNDCLASSEX
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(), lpfnWndProc = proc, hInstance = GetModuleHandle(null),
                lpszClassName = "GameSirMacrosRawKeys" + threadId,
            };
            if (RegisterClassEx(ref cls) == 0) { log.LogWarning("Raw Input do teclado indisponível (classe: Win32 {Err})", Marshal.GetLastWin32Error()); return; }
            var hwnd = CreateWindowEx(0, cls.lpszClassName, "", 0, 0, 0, 0, 0, HWND_MESSAGE, IntPtr.Zero, cls.hInstance, IntPtr.Zero);
            var rid = new[] { new RAWINPUTDEVICE { usUsagePage = 1, usUsage = 6, dwFlags = RIDEV_INPUTSINK | RIDEV_DEVNOTIFY, hwndTarget = hwnd } };
            if (hwnd == IntPtr.Zero || !RegisterRawInputDevices(rid, 1, (uint)Marshal.SizeOf<RAWINPUTDEVICE>()))
            {
                log.LogWarning("Raw Input do teclado indisponível (Win32 {Err}); só o gancho de teclado lê as pás", Marshal.GetLastWin32Error());
                return;
            }
            IsRunning = true;
            log.LogInformation("Raw Input do teclado ativo: teclas do controle conferidas pelo dispositivo");
            ready.Set();
            while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0) { DispatchMessage(ref msg); }
            DestroyWindow(hwnd);
        }
        catch (Exception ex) { log.LogWarning(ex, "Raw Input do teclado parou"); }
        finally { IsRunning = false; ready.Set(); }
    }

    IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WM_INPUT_DEVICE_CHANGE) { lock (fromController) fromController.Remove(lParam); return IntPtr.Zero; }
        if (msg != WM_INPUT) return DefWindowProc(hwnd, msg, wParam, lParam);
        try { Read(lParam); } catch { /* never let a bad report take the thread down */ }
        return DefWindowProc(hwnd, msg, wParam, lParam); // lets Windows clean up the input
    }

    unsafe void Read(IntPtr handle)
    {
        const int Size = 64; // header (24 on x64) + RAWKEYBOARD (16)
        byte* buf = stackalloc byte[Size];
        uint size = Size, header = (uint)sizeof(RAWINPUTHEADER);
        if (GetRawInputData(handle, RID_INPUT, (IntPtr)buf, ref size, header) == unchecked((uint)-1)) return;
        var h = (RAWINPUTHEADER*)buf;
        if (h->dwType != RIM_TYPEKEYBOARD || h->hDevice == IntPtr.Zero) return; // hDevice 0 = injected by software
        if (!FromController(h->hDevice)) return;
        var k = (RAWKEYBOARD*)(buf + header);
        int vk = k->VKey;
        if (vk is 0 or 0xFF) return; // part of a key sequence with no key of its own
        bool down = (k->Flags & RI_KEY_BREAK) == 0;
        Interlocked.Increment(ref keysSeen);
        Key?.Invoke(vk, down);
    }

    bool FromController(IntPtr device)
    {
        lock (fromController)
        {
            if (fromController.TryGetValue(device, out var known)) return known;
            uint chars = 0;
            GetRawInputDeviceInfo(device, RIDI_DEVICENAME, null, ref chars);
            var sb = new StringBuilder((int)chars + 1);
            GetRawInputDeviceInfo(device, RIDI_DEVICENAME, sb, ref chars);
            bool mine = IsControllerDevice(sb.ToString());
            fromController[device] = mine;
            if (mine) log.LogInformation("Teclado do controle visto pelo Raw Input: {Path}", sb.ToString());
            return mine;
        }
    }

    public void Dispose()
    {
        if (threadId != 0) PostThreadMessage(threadId, 0x12 /* WM_QUIT */, IntPtr.Zero, IntPtr.Zero);
        thread?.Join(1000);
        thread = null;
    }

    // ---- interop ----
    const uint WM_INPUT = 0x00FF, WM_INPUT_DEVICE_CHANGE = 0x00FE, RID_INPUT = 0x10000003, RIDI_DEVICENAME = 0x20000007;
    const uint RIDEV_INPUTSINK = 0x100, RIDEV_DEVNOTIFY = 0x2000, RIM_TYPEKEYBOARD = 1;
    const ushort RI_KEY_BREAK = 1;
    static readonly IntPtr HWND_MESSAGE = new(-3);
    delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WNDCLASSEX
    {
        public uint cbSize, style; public WndProc lpfnWndProc; public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground; public string? lpszMenuName; public string lpszClassName; public IntPtr hIconSm;
    }
    [StructLayout(LayoutKind.Sequential)] struct RAWINPUTDEVICE { public ushort usUsagePage, usUsage; public uint dwFlags; public IntPtr hwndTarget; }
    [StructLayout(LayoutKind.Sequential)] struct RAWINPUTHEADER { public uint dwType, dwSize; public IntPtr hDevice, wParam; }
    [StructLayout(LayoutKind.Sequential)] struct RAWKEYBOARD { public ushort MakeCode, Flags, Reserved, VKey; public uint Message, ExtraInformation; }
    [StructLayout(LayoutKind.Sequential)] struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern ushort RegisterClassEx(ref WNDCLASSEX c);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateWindowEx(uint ex, string cls, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern IntPtr DefWindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", SetLastError = true)] static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] devices, uint count, uint size);
    [DllImport("user32.dll")] static extern uint GetRawInputData(IntPtr handle, uint command, IntPtr data, ref uint size, uint headerSize);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint GetRawInputDeviceInfo(IntPtr device, uint command, StringBuilder? data, ref uint size);
    [DllImport("user32.dll")] static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] static extern IntPtr DispatchMessage(ref MSG msg);
    [DllImport("user32.dll")] static extern bool PostThreadMessage(uint threadId, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string? name);
}
