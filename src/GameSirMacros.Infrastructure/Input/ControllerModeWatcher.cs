using GameSirMacros.Infrastructure.Native;
using Microsoft.Extensions.Logging;

namespace GameSirMacros.Infrastructure.Input;

/// <summary>Off: the 2.4 GHz receiver is plugged in with no controller on it (switched off or asleep).</summary>
public enum ControllerMode { None, Pc, Xbox, Off }

/// <summary>
/// Tells which mode the GameSir controller is in, from the USB product id (read-only, no device access):
/// 0x6700/0x6701/0x100A = PC mode (back buttons reach us as Nexus keys), 0x109B/0x109C = Xbox/GIP mode (entered when
/// GameSir Nexus is opened; the back buttons cannot be read by this app, see docs/integracao-nativa.md).
/// The receiver also shows up as 0x109C while no controller is on it. With one, Windows adds a gamepad under it
/// (045E:02FF, same serial number); without that child the controller is off, not in Xbox mode (24–28/12: 29 false
/// "modo Xbox" notices, all with the controller off).
/// </summary>
public sealed class ControllerModeWatcher : IDisposable
{
    readonly ILogger<ControllerModeWatcher> log;
    readonly Func<List<string>> readIds;
    readonly object gate = new();
    Timer? timer;
    UsbArrivalNotifier? usb, xboxPad;
    volatile bool followUp;
    bool first = true;
    long pendingSince; // when an Xbox or Off mode was first seen, 0 = not waiting for confirmation
    ControllerMode pendingMode;

    public ControllerModeWatcher(ILogger<ControllerModeWatcher> log) : this(log, () => Win32.PresentDeviceIds("USB")) { }
    internal ControllerModeWatcher(ILogger<ControllerModeWatcher> log, Func<List<string>> readIds) { this.log = log; this.readIds = readIds; }

    public ControllerMode Mode { get; private set; }
    public event Action<ControllerMode>? Changed;

    // Windows tells us when a GameSir USB device comes or goes, so the timer is only a safety net. Before that
    // notification existed, a controller that came back in Xbox mode (which XInput does not see, so nothing poked this)
    // was noticed only by the timer: 60 s late on 21/12 and 22/12, with an idle virtual pad in slot 1 meanwhile.
    const int EveryMs = 60_000, SettleMs = 700;
    internal int ConfirmMs { get; init; } = 2000;

    public void Start()
    {
        if (timer is not null) return;
        timer = new Timer(_ => Tick(), null, 0, EveryMs);
        xboxPad = UsbArrivalNotifier.TryStart(XboxPadId, Poke, out _, UsbArrivalNotifier.HidDevice); // the child comes after the receiver
        usb = UsbArrivalNotifier.TryStart("VID_3537", Poke, out var error);
        if (usb is null) log.LogWarning("Aviso de USB do Windows indisponível (código {Error}): o modo do controle será verificado a cada {S} s", error, EveryMs / 1000);
        else log.LogDebug("Aviso de USB do Windows ativo para o controle");
    }

    /// <summary>The controller connected or disconnected: check the mode shortly.</summary>
    public void Poke() => Schedule(SettleMs);
    /// <summary>XInput already sees the controller, so its USB device is there: look now, and once more when it settled.</summary>
    public void PokeNow() { followUp = true; Schedule(0); }
    void Tick()
    {
        bool again = followUp;
        followUp = false;
        Check();
        if (again && Mode != ControllerMode.Pc) Schedule(SettleMs);
    }
    void Schedule(int ms) { try { timer?.Change(ms, EveryMs); } catch (ObjectDisposedException) { } }

    /// <summary>The gamepad Windows creates under a receiver or cable in Xbox mode.</summary>
    const string XboxPadId = "VID_045E&PID_02FF";

    internal static ControllerMode ModeFrom(IReadOnlyCollection<string> usbIds)
    {
        bool pc = false, off = false;
        foreach (var id in usbIds)
        {
            bool Has(string pid) => id.Contains("VID_3537&PID_" + pid, StringComparison.OrdinalIgnoreCase);
            if (Has("109B")) return ControllerMode.Xbox; // on the cable there is always a controller
            if (Has("109C"))
            {
                // the serial number tells this receiver's gamepad from a real Xbox controller plugged in beside it
                var serial = id[(id.LastIndexOf('\\') + 1)..];
                if (usbIds.Any(x => x.Contains(XboxPadId, StringComparison.OrdinalIgnoreCase) && x.EndsWith(serial, StringComparison.OrdinalIgnoreCase))) return ControllerMode.Xbox;
                off = true; // an empty receiver; the controller may still be on the cable
            }
            pc |= Has("6700") || Has("6701") || Has("100A"); // 100A: same buttons and keyboard, plain Xbox 360 id
        }
        return pc ? ControllerMode.Pc : off ? ControllerMode.Off : ControllerMode.None;
    }

    internal void Check()
    {
        try
        {
            lock (gate)
            {
                var mode = ModeFrom(readIds());
                bool wasFirst = first;
                first = false;
                bool away = mode is ControllerMode.Xbox or ControllerMode.Off;
                if (!away || mode != pendingMode) pendingSince = 0;
                if (mode == Mode) { pendingSince = 0; return; }
                // Both turn the virtual pad off, so a controller that only passes through 109C while connecting must
                // not trigger that: it has to still be there 2 s later (not at start, when it is already settled).
                if (away && !wasFirst)
                {
                    long now = Environment.TickCount64;
                    if (pendingSince == 0) { pendingSince = now; pendingMode = mode; }
                    long left = ConfirmMs - (now - pendingSince);
                    if (left > 0) { Schedule((int)left + 20); return; }
                }
                pendingSince = 0;
                Mode = mode;
                log.LogInformation("Modo do controle: {Mode}", mode);
                Changed?.Invoke(mode);
            }
        }
        catch (Exception ex) { log.LogDebug(ex, "Falha lendo o modo do controle"); }
    }

    public void Dispose() { usb?.Dispose(); xboxPad?.Dispose(); timer?.Dispose(); }
}

/// <summary>What keeps the app out of the controller's path, in words for the user; null when nothing does.</summary>
public static class ControllerPath
{
    public static string? Problem(ControllerMode mode, bool padConnected, bool inGame) =>
        mode == ControllerMode.Xbox ? "Controle no modo Xbox: sem macros nem pás"
        : mode == ControllerMode.Off && inGame ? "Controle desligado"
        : !padConnected && inGame ? "Controle não detectado"
        : null;
}
