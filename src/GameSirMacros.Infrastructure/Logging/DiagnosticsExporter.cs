using System.IO.Compression;
using System.Text;
using GameSirMacros.Core.Abstractions;
using GameSirMacros.Infrastructure.Drivers;
using GameSirMacros.Infrastructure.Persistence;
using Microsoft.Extensions.Logging;

namespace GameSirMacros.Infrastructure.Logging;

/// <summary>Bundles logs, settings and an environment report into a zip on the Desktop.</summary>
public sealed class DiagnosticsExporter(ISettingsStore store, DriverManager drivers, HidHideService hidHide,
    IPhysicalPad physical, IVirtualPad virtualPad, ILogger<DiagnosticsExporter> log)
{
    public string EnvironmentReport()
    {
        var sb = new StringBuilder();
        void L(string k, object? v) => sb.Append(k.PadRight(24)).Append(": ").AppendLine(v?.ToString() ?? "—");
        L("Data", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss zzz"));
        L("App", typeof(DiagnosticsExporter).Assembly.GetName().Version);
        L("Executável", Environment.ProcessPath);
        L("Windows", Environment.OSVersion.VersionString + (Environment.Is64BitOperatingSystem ? " x64" : ""));
        L("Runtime", System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription);
        L("Idioma", System.Globalization.CultureInfo.CurrentUICulture.Name);
        L("Admin", new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent()).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator));
        foreach (var k in Enum.GetValues<DriverKind>())
        {
            var s = drivers.GetStatus(k);
            L(k.ToString(), s.Installed ? $"instalado {s.Version}, {(s.Running ? "rodando" : "parado")}" : "não instalado");
        }
        L("HidHideCLI", hidHide.CliPath);
        L("Controle físico", physical.IsConnected ? $"slot {physical.Slot}" : "não detectado");
        L("Controle virtual", $"{virtualPad.Status} slot {virtualPad.UserIndex?.ToString() ?? "—"} {virtualPad.LastError}");
        sb.AppendLine().AppendLine("Dispositivos GameSir (VID_3537):");
        foreach (var id in Native.Win32.PresentDeviceIds(null).Where(i => i.Contains(HidHideService.GameSirVid, StringComparison.OrdinalIgnoreCase)))
            sb.Append("  ").AppendLine(id);
        sb.AppendLine().AppendLine("Processos relevantes:");
        foreach (var p in System.Diagnostics.Process.GetProcesses().Where(p => p.ProcessName.Contains("GameSir", StringComparison.OrdinalIgnoreCase) || p.ProcessName.Contains("Nexus", StringComparison.OrdinalIgnoreCase)))
            sb.Append("  ").Append(p.ProcessName).Append(" #").AppendLine(p.Id.ToString());
        return sb.ToString();
    }

    public string Export()
    {
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var zipPath = Path.Combine(desktop, $"GameSirMacros-diagnostico-{DateTime.Now:yyyyMMdd-HHmmss}.zip");
        log.LogInformation("Exportando diagnóstico para {Zip}", zipPath);
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            foreach (var f in Directory.EnumerateFiles(LogSetup.Folder, "*.log").Concat(Directory.EnumerateFiles(LogSetup.Folder, "serilog-erros-*.txt")))
                AddShared(zip, f, "logs/" + Path.GetFileName(f));
            if (File.Exists(store.Location)) AddShared(zip, store.Location, "settings.json");
            if (Directory.Exists(CrashReporter.Folder))
                foreach (var f in Directory.EnumerateFiles(CrashReporter.Folder, "*", SearchOption.AllDirectories).Where(f => !f.EndsWith(".dmp", StringComparison.OrdinalIgnoreCase) || new FileInfo(f).Length < 64 * 1024 * 1024))
                    AddShared(zip, f, "crash/" + Path.GetRelativePath(CrashReporter.Folder, f).Replace('\\', '/'));
            var helperLog = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "GameSirMacros", "helper.log");
            if (File.Exists(helperLog)) AddShared(zip, helperLog, "helper.log");
            var env = zip.CreateEntry("ambiente.txt");
            using var w = new StreamWriter(env.Open(), new UTF8Encoding(true));
            w.Write(EnvironmentReport());
        }
        log.LogInformation("Diagnóstico exportado ({Bytes} bytes)", new FileInfo(zipPath).Length);
        return zipPath;
    }

    static void AddShared(ZipArchive zip, string file, string name)
    {
        using var src = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var dst = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
        src.CopyTo(dst);
    }
}
