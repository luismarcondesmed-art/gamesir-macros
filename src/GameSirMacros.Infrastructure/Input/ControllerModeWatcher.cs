using GameSirMacros.Infrastructure.Native;
using Microsoft.Extensions.Logging;

namespace GameSirMacros.Infrastructure.Input;

public enum ControllerMode { None, Pc, Xbox }

/// <summary>
/// Tells which mode the GameSir controller is in, from the USB product id (read-only, no device access):
/// 0x6700/0x6701 = PC mode (back buttons reach us as Nexus keys), 0x109B/0x109C = Xbox/GIP mode (entered when
/// GameSir Nexus is opened; the back buttons cannot be read by this app, see docs/integracao-nativa.md).
/// </summary>
public sealed class ControllerModeWatcher(ILogger<ControllerModeWatcher> log) : IDisposable
{
    Timer? timer;
    public ControllerMode Mode { get; private set; }
    public event Action<ControllerMode>? Changed;

    // SetupDi enumeration is not free: look rarely, and soon after the controller (re)connects (mode switches re-enumerate it).
    const int EveryMs = 60_000; // a mode switch re-enumerates the controller, which Pokes this: the timer is only a safety net
    public void Start() => timer ??= new Timer(_ => Check(), null, 0, EveryMs);
    /// <summary>The controller connected or disconnected: check the mode shortly.</summary>
    public void Poke() => timer?.Change(700, EveryMs);

    void Check()
    {
        try
        {
            var ids = Win32.PresentDeviceIds("USB");
            static bool Has(List<string> ids, string pid) => ids.Any(i => i.Contains("VID_3537&PID_" + pid, StringComparison.OrdinalIgnoreCase));
            var mode = Has(ids, "109B") || Has(ids, "109C") ? ControllerMode.Xbox
                     : Has(ids, "6700") || Has(ids, "6701") ? ControllerMode.Pc : ControllerMode.None;
            if (mode == Mode) return;
            Mode = mode;
            log.LogInformation("Modo do controle: {Mode}", mode);
            Changed?.Invoke(mode);
        }
        catch (Exception ex) { log.LogDebug(ex, "Falha lendo o modo do controle"); }
    }

    public void Dispose() => timer?.Dispose();
}
