using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace GameSirMacros.Infrastructure.Logging;

/// <summary>
/// When the agent dies on an unhandled exception: a small minidump, the exception and the last log lines go to
/// <c>logs\crash\&lt;time&gt;\</c>, with a marker so the next start can show a discreet notice. Keeps the newest 5.
/// Everything here is best effort and never throws (it runs while the process is going down).
/// </summary>
public static class CrashReporter
{
    public static readonly string Folder = Path.Combine(LogSetup.Folder, "crash");
    const string Marker = "pendente.txt";
    const int Keep = 5, LogLines = 400;

    public static string? Write(Exception? ex, InMemoryLogSink? memory, string process)
    {
        try
        {
            var dir = Path.Combine(Folder, $"{DateTime.Now:yyyyMMdd-HHmmss}-{process}");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "erro.txt"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} · {process} · {typeof(CrashReporter).Assembly.GetName().Version}{Environment.NewLine}{ex}", Encoding.UTF8);
            if (memory is not null)
            {
                var sb = new StringBuilder();
                foreach (var e in memory.Snapshot().TakeLast(LogLines)) sb.AppendLine(e.ToString());
                File.WriteAllText(Path.Combine(dir, "log.txt"), sb.ToString(), Encoding.UTF8);
            }
            WriteDump(Path.Combine(dir, process + ".dmp"));
            File.WriteAllText(Path.Combine(dir, Marker), "");
            Prune();
            return dir;
        }
        catch { return null; }
    }

    /// <summary>A crash not yet shown to the user (its folder), and marks it as shown.</summary>
    public static string? TakePending()
    {
        try
        {
            if (!Directory.Exists(Folder)) return null;
            var dir = Directory.EnumerateDirectories(Folder).Where(d => File.Exists(Path.Combine(d, Marker))).OrderByDescending(d => d).FirstOrDefault();
            if (dir is null) return null;
            foreach (var d in Directory.EnumerateDirectories(Folder)) try { File.Delete(Path.Combine(d, Marker)); } catch { }
            return dir;
        }
        catch { return null; }
    }

    static void Prune()
    {
        foreach (var old in Directory.EnumerateDirectories(Folder).OrderByDescending(d => d).Skip(Keep))
            try { Directory.Delete(old, true); } catch { }
    }

    static void WriteDump(string path)
    {
        try
        {
            using var p = Process.GetCurrentProcess();
            using var fs = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
            // threads, stacks and module list: enough to see where it died, a few MB at most
            const uint Flags = 0x00000000 /* Normal */ | 0x00001000 /* WithThreadInfo */ | 0x00000040 /* WithIndirectlyReferencedMemory */;
            MiniDumpWriteDump(p.Handle, (uint)p.Id, fs.SafeFileHandle, Flags, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        }
        catch { }
    }

    [DllImport("dbghelp.dll", SetLastError = true)]
    static extern bool MiniDumpWriteDump(IntPtr process, uint processId, Microsoft.Win32.SafeHandles.SafeFileHandle file, uint type, IntPtr exceptionParam, IntPtr userStreamParam, IntPtr callbackParam);
}
