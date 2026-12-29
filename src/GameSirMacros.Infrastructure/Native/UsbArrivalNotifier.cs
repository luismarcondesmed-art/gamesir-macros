using System.Runtime.InteropServices;

namespace GameSirMacros.Infrastructure.Native;

/// <summary>Calls back when a USB device whose path contains a given text is plugged in or removed
/// (CM_Register_Notification: no window needed, no polling).</summary>
public sealed class UsbArrivalNotifier : IDisposable
{
    const int FilterTypeDeviceInterface = 0, ActionArrival = 0, ActionRemoval = 1;
    static readonly Guid UsbDevice = new("A5DCBF10-6530-11D2-901F-00C04FB951ED"); // GUID_DEVINTERFACE_USB_DEVICE
    public static readonly Guid HidDevice = new("4D1E55B2-F16F-11CF-88CB-001111000030"); // GUID_DEVINTERFACE_HID

    // CM_NOTIFY_FILTER: the union is as large as its biggest member (WCHAR InstanceId[200])
    [StructLayout(LayoutKind.Explicit, Size = 416)]
    struct Filter
    {
        [FieldOffset(0)] public int Size;
        [FieldOffset(4)] public int Flags;
        [FieldOffset(8)] public int Type;
        [FieldOffset(12)] public int Reserved;
        [FieldOffset(16)] public Guid ClassGuid;
    }
    const int SymbolicLinkOffset = 24; // CM_NOTIFY_EVENT_DATA: type, reserved, class guid, then the device path

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    delegate int Callback(IntPtr notify, IntPtr context, int action, IntPtr data, int size);
    [DllImport("cfgmgr32.dll")] static extern int CM_Register_Notification(ref Filter filter, IntPtr context, Callback callback, out IntPtr handle);
    [DllImport("cfgmgr32.dll")] static extern int CM_Unregister_Notification(IntPtr handle);

    readonly Callback callback; // kept alive: Windows holds only the raw pointer
    IntPtr handle;

    UsbArrivalNotifier(string match, Action changed) => callback = (_, _, action, data, size) =>
    {
        try
        {
            if (action is ActionArrival or ActionRemoval && size > SymbolicLinkOffset
                && Marshal.PtrToStringUni(data + SymbolicLinkOffset)?.Contains(match, StringComparison.OrdinalIgnoreCase) == true) changed();
        }
        catch { } // an exception must not cross into Windows
        return 0;
    };

    /// <summary>Null when Windows refuses; <paramref name="error"/> then holds the CONFIGRET code.</summary>
    public static UsbArrivalNotifier? TryStart(string match, Action changed, out int error, Guid? interfaceClass = null)
    {
        var n = new UsbArrivalNotifier(match, changed);
        var f = new Filter { Size = Marshal.SizeOf<Filter>(), Type = FilterTypeDeviceInterface, ClassGuid = interfaceClass ?? UsbDevice };
        error = CM_Register_Notification(ref f, IntPtr.Zero, n.callback, out n.handle);
        return error == 0 ? n : null;
    }

    public void Dispose()
    {
        var h = Interlocked.Exchange(ref handle, IntPtr.Zero);
        if (h != IntPtr.Zero) CM_Unregister_Notification(h); // waits for a running callback
        GC.KeepAlive(callback);
    }
}
