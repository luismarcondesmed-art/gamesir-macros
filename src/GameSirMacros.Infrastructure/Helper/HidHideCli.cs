using System.Diagnostics;

namespace GameSirMacros.Infrastructure.Helper;

/// <summary>Runs Nefarius' HidHideCLI (from Program Files) without a window.</summary>
public static class HidHideCli
{
    public static string? Find()
    {
        foreach (var r in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) })
        {
            var dir = Path.Combine(r, "Nefarius Software Solutions");
            if (!Directory.Exists(dir)) continue;
            var hit = Directory.EnumerateFiles(dir, "HidHideCLI.exe", SearchOption.AllDirectories)
                .OrderByDescending(f => f.Contains(@"\x64\", StringComparison.OrdinalIgnoreCase)).FirstOrDefault();
            if (hit is not null) return hit;
        }
        return null;
    }

    public static (int Code, string Output) Run(string cli, string args, int timeoutMs = 30_000)
    {
        using var p = Process.Start(new ProcessStartInfo(cli, args)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
        })!;
        p.StandardInput.Close(); // the CLI can wait on an open stdin
        var err = p.StandardError.ReadToEndAsync();
        var output = p.StandardOutput.ReadToEndAsync();
        if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch { } return (-1, "(tempo esgotado)"); }
        return (p.ExitCode, (output.Result + err.Result).Trim());
    }
}
