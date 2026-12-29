using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace GameSirMacros.Infrastructure.Input;

/// <summary>
/// Wakes the read loop the moment the controller's input report arrives from USB (5.1). XInput has no such event, so the
/// loop used to look every 1 ms and a new state waited up to a whole period for the next look. Here the standard gamepad
/// HID collection is only listened to: the report's content is not used (XInput still decodes it), and nothing is ever
/// written to the device. Not thread-safe: the read loop owns it, except for <see cref="TryOpen"/>.
/// </summary>
internal sealed class HidReportSignal : IDisposable
{
    const uint GENERIC_READ = 0x80000000, FILE_SHARE_READ_WRITE = 3, OPEN_EXISTING = 3, FILE_FLAG_OVERLAPPED = 0x40000000;
    const int ERROR_IO_PENDING = 997;

    [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid guid);
    [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(SafeFileHandle device, out IntPtr data);
    [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr data);
    [DllImport("hid.dll")] static extern unsafe int HidP_GetCaps(IntPtr data, ushort* caps); // HIDP_CAPS: 32 USHORTs, [2] = InputReportByteLength
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_Interface_List_SizeW(out int length, ref Guid cls, string? id, int flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_Interface_ListW(ref Guid cls, string? id, [Out] char[] buffer, int length, int flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sec, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)] static extern unsafe bool ReadFile(SafeFileHandle file, byte* buffer, int size, IntPtr read, NativeOverlapped* overlapped);
    [DllImport("kernel32.dll", SetLastError = true)] static extern unsafe bool GetOverlappedResult(SafeFileHandle file, NativeOverlapped* overlapped, out int read, bool wait);
    [DllImport("kernel32.dll", SetLastError = true)] static extern unsafe bool CancelIoEx(SafeFileHandle file, NativeOverlapped* overlapped);

    readonly SafeFileHandle file;
    readonly ManualResetEvent arrived = new(false);
    readonly int size;
    unsafe byte* buffer;
    unsafe NativeOverlapped* overlapped;
    bool pending, disposed;

    /// <summary>Signalled when a report arrived; then call <see cref="Take"/>.</summary>
    public WaitHandle Arrived => arrived;
    public long Reports { get; private set; }

    unsafe HidReportSignal(SafeFileHandle file, int size)
    {
        this.file = file; this.size = size;
        buffer = (byte*)NativeMemory.AllocZeroed((nuint)size);
        overlapped = (NativeOverlapped*)NativeMemory.AllocZeroed((nuint)sizeof(NativeOverlapped));
        overlapped->EventHandle = arrived.SafeWaitHandle.DangerousGetHandle();
    }

    /// <summary>The G7 Pro's gamepad collection in PC mode (cable, receiver, plain Xbox 360 id).</summary>
    public static bool IsController(string path) =>
        (path.Contains("VID_3537&PID_6700", StringComparison.OrdinalIgnoreCase) || path.Contains("VID_3537&PID_6701", StringComparison.OrdinalIgnoreCase)
         || path.Contains("VID_3537&PID_100A", StringComparison.OrdinalIgnoreCase)) && path.Contains("&IG_", StringComparison.OrdinalIgnoreCase);

    /// <summary>Opens the first present HID collection whose path matches; null with the reason when none can be read.</summary>
    public static HidReportSignal? TryOpen(Func<string, bool> match, out string detail)
    {
        detail = "nenhum dispositivo HID do controle";
        foreach (var path in Paths().Where(match))
        {
            var h = CreateFileW(path, GENERIC_READ, FILE_SHARE_READ_WRITE, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_OVERLAPPED, IntPtr.Zero);
            if (h.IsInvalid) { detail = $"não abriu (Win32 {Marshal.GetLastWin32Error()})"; h.Dispose(); continue; }
            int size = InputLength(h);
            if (size <= 0) { detail = "sem relatório de entrada"; h.Dispose(); continue; }
            var s = new HidReportSignal(h, size);
            detail = $"relatório de {size} bytes";
            return s;
        }
        return null;
    }

    static List<string> Paths()
    {
        HidD_GetHidGuid(out var hid);
        for (int attempt = 0; attempt < 3; attempt++) // the list can grow between the two calls
        {
            if (CM_Get_Device_Interface_List_SizeW(out int n, ref hid, null, 0) != 0 || n <= 1) return new();
            var chars = new char[n];
            if (CM_Get_Device_Interface_ListW(ref hid, null, chars, n, 0) == 0)
                return new string(chars).Split('\0', StringSplitOptions.RemoveEmptyEntries).ToList();
        }
        return new();
    }

    static unsafe int InputLength(SafeFileHandle h)
    {
        if (!HidD_GetPreparsedData(h, out var data)) return 0;
        try { ushort* caps = stackalloc ushort[64]; return HidP_GetCaps(data, caps) == 0x00110000 ? caps[2] : 0; }
        finally { HidD_FreePreparsedData(data); }
    }

    /// <summary>Asks for the next report. False when the device is gone. The read loop makes the first call itself: Windows
    /// cancels a pending read when the thread that asked for it ends.</summary>
    public unsafe bool Arm()
    {
        // a report already queued completes at once and also sets the event: Take() sees it like any other
        pending = ReadFile(file, buffer, size, IntPtr.Zero, overlapped) || Marshal.GetLastWin32Error() == ERROR_IO_PENDING;
        return pending;
    }

    /// <summary>Collects every report that already arrived (after a delay there can be several) and waits for the next.
    /// Returns how many, or -1 when the device is gone.</summary>
    public unsafe int Take()
    {
        int n = 0;
        while (pending)
        {
            if (!GetOverlappedResult(file, overlapped, out _, false))
            {
                if (Marshal.GetLastWin32Error() == 996) { Reports += n; return n; } // ERROR_IO_INCOMPLETE: nothing more for now
                pending = false;
                return -1;
            }
            pending = false;
            n++;
            if (!Arm()) return -1;
            if (n >= 64) break; // never stay here, whatever the device does
        }
        Reports += n;
        return n;
    }

    public unsafe void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (pending)
        {
            // Windows writes into the buffer until the read ends: wait for the cancellation before freeing it
            CancelIoEx(file, overlapped);
            GetOverlappedResult(file, overlapped, out _, true);
        }
        file.Dispose();
        NativeMemory.Free(buffer); buffer = null;
        NativeMemory.Free(overlapped); overlapped = null;
        arrived.Dispose();
    }
}
