using System.Diagnostics;
using GameSirMacros.Infrastructure.Native;

namespace GameSirMacros.Infrastructure.Platform;

/// <summary>Windows settings for the agent process, so macro timing does not depend on which window is in front.</summary>
public static class ProcessTuning
{
    /// <summary>Opts out of EcoQoS / timer-resolution throttling and raises the priority. Returns whether the opt-out took.</summary>
    public static bool ForInput()
    {
        bool ok = Win32.OptOutOfPowerThrottling();
        try { using var me = Process.GetCurrentProcess(); me.PriorityClass = ProcessPriorityClass.AboveNormal; } catch { }
        return ok;
    }
}
