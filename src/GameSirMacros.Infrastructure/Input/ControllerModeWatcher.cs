using GameSirMacros.Infrastructure.Native;
using Microsoft.Extensions.Logging;

namespace GameSirMacros.Infrastructure.Input;

public enum ControllerMode { None, Pc, Xbox }

/// <summary>
/// Tells which mode the GameSir controller is in, from the USB product id (read-only, no device access):
/// 0x6700/0x6701/0x100A = PC mode (back buttons reach us as Nexus keys), 0x109B/0x109C = Xbox/GIP mode (entered when
/// GameSir Nexus is opened; the back buttons cannot be read by this app, see docs/integracao-nativa.md).
/// </summary>
public sealed class ControllerModeWatcher : IDisposable
{
    readonly ILogger<ControllerModeWatcher> log;
    readonly Func<List<string>> readIds;
    readonly object gate = new();
    Timer? timer;
    UsbArrivalNotifier? usb;
    bool first = true;
    long xboxSince; // when Xbox mode was first seen, 0 = not waiting for confirmation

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
        timer = new Timer(_ => Check(), null, 0, EveryMs);
        usb = UsbArrivalNotifier.TryStart("VID_3537", Poke, out var error);
        if (usb is null) log.LogWarning("Aviso de USB do Windows indisponível (código {Error}): o modo do controle será verificado a cada {S} s", error, EveryMs / 1000);
        else log.LogDebug("Aviso de USB do Windows ativo para o controle");
    }

    /// <summary>The controller connected or disconnected: check the mode shortly.</summary>
    public void Poke() => Schedule(SettleMs);
    void Schedule(int ms) { try { timer?.Change(ms, EveryMs); } catch (ObjectDisposedException) { } }

    internal static ControllerMode ModeFrom(IEnumerable<string> usbIds)
    {
        bool pc = false;
        foreach (var id in usbIds)
        {
            bool Has(string pid) => id.Contains("VID_3537&PID_" + pid, StringComparison.OrdinalIgnoreCase);
            if (Has("109B") || Has("109C")) return ControllerMode.Xbox;
            pc |= Has("6700") || Has("6701") || Has("100A"); // 100A: same buttons and keyboard, plain Xbox 360 id
        }
        return pc ? ControllerMode.Pc : ControllerMode.None;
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
                if (mode != ControllerMode.Xbox) xboxSince = 0;
                if (mode == Mode) return;
                // Xbox mode turns the virtual pad off, so a controller that only passes through it while connecting must
                // not trigger that: it has to still be there 2 s later (not at start, when it is already settled).
                if (mode == ControllerMode.Xbox && !wasFirst)
                {
                    long now = Environment.TickCount64;
                    if (xboxSince == 0) xboxSince = now;
                    long left = ConfirmMs - (now - xboxSince);
                    if (left > 0) { Schedule((int)left + 20); return; }
                }
                xboxSince = 0;
                Mode = mode;
                log.LogInformation("Modo do controle: {Mode}", mode);
                Changed?.Invoke(mode);
            }
        }
        catch (Exception ex) { log.LogDebug(ex, "Falha lendo o modo do controle"); }
    }

    public void Dispose() { usb?.Dispose(); timer?.Dispose(); }
}

/// <summary>What keeps the app out of the controller's path, in words for the user; null when nothing does.</summary>
public static class ControllerPath
{
    public static string? Problem(ControllerMode mode, bool padConnected, bool inGame) =>
        mode == ControllerMode.Xbox ? "Controle no modo Xbox: sem macros nem pás"
        : !padConnected && inGame ? "Controle não detectado"
        : null;
}
