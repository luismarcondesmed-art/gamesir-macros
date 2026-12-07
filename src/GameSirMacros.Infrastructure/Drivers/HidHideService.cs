using GameSirMacros.Infrastructure.Helper;
using GameSirMacros.Infrastructure.Native;
using Microsoft.Extensions.Logging;

namespace GameSirMacros.Infrastructure.Drivers;

/// <summary>
/// Read-only view of HidHide for the UI. Hiding itself is automatic and owned by the
/// "GameSir Macros Helper" service (see <see cref="HelperService"/>).
/// </summary>
public sealed class HidHideService(ILogger<HidHideService> log)
{
    public const string GameSirVid = "VID_3537";

    public string? CliPath => HidHideCli.Find();

    /// <summary>GameSir gamepad HID collections (IG_) present in Windows.</summary>
    public int CountGamepads() => Win32.PresentDeviceIds("HID").Count(id => id.Contains(GameSirVid, StringComparison.OrdinalIgnoreCase) && id.Contains("IG_", StringComparison.OrdinalIgnoreCase));

    public List<string> FindGamepadInstances()
    {
        var all = Win32.PresentDeviceIds("HID");
        var pads = all.Where(id => id.Contains(GameSirVid, StringComparison.OrdinalIgnoreCase) && id.Contains("IG_", StringComparison.OrdinalIgnoreCase)).ToList();
        log.LogInformation("HID presentes: {All}; GameSir (gamepad): {Pads}", all.Count, pads.Count == 0 ? "nenhum" : string.Join(" | ", pads));
        return pads;
    }
}
