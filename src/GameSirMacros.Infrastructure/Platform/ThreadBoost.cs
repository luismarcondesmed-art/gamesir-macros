using System.Runtime.InteropServices;

namespace GameSirMacros.Infrastructure.Platform;

/// <summary>
/// Registers the calling thread with the Multimedia Class Scheduler (MMCSS, task "Games", priority High), the same
/// service Windows uses for game audio and input. With a game holding the CPU at 100%, a normal "above normal" thread
/// waited up to 34 ms for its turn (latency trace, 21/12, "vodka"); MMCSS threads run in the real-time band for
/// most of each period, so the controller is read on time. Safe for these threads: they sleep 1–4 ms between short
/// reads (about 1% of one core), and MMCSS itself throttles a registered thread that hogs the CPU.
/// </summary>
public static class ThreadBoost
{
    const int AVRT_PRIORITY_HIGH = 1;

    /// <summary>Registers the current thread. Returns a description for the log ("MMCSS Games/alta" or why not).</summary>
    public static string ForInput()
    {
        try
        {
            uint index = 0;
            IntPtr h = AvSetMmThreadCharacteristics("Games", ref index);
            if (h == IntPtr.Zero) return $"MMCSS indisponível (Win32 {Marshal.GetLastWin32Error()})";
            bool high = AvSetMmThreadPriority(h, AVRT_PRIORITY_HIGH);
            return high ? "MMCSS Games, prioridade alta" : "MMCSS Games, prioridade normal";
        }
        catch (Exception ex) { return "MMCSS indisponível: " + ex.Message; }
    }

    [DllImport("avrt.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr AvSetMmThreadCharacteristics(string taskName, ref uint taskIndex);
    [DllImport("avrt.dll", SetLastError = true)]
    static extern bool AvSetMmThreadPriority(IntPtr handle, int priority);
}
