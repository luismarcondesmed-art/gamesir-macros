// Log completo do app: %LOCALAPPDATA%\GameSirMacros\logs\GameSirMacros-AAAAMMDD.log
// Escrita em fila (thread própria) para não atrasar o hook nem as macros. Mantém 14 dias.
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Threading;

public static class Log
{
    public static string Dir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GameSirMacros", "logs"); } }
    public static readonly System.Collections.Generic.LinkedList<string> Recent = new System.Collections.Generic.LinkedList<string>();
    public static event Action<string> Added;
    static readonly BlockingCollection<string> q = new BlockingCollection<string>(new ConcurrentQueue<string>(), 20000);
    static Thread writer; static int started;

    public static void Start()
    {
        if (Interlocked.Exchange(ref started, 1) == 1) return;
        Directory.CreateDirectory(Dir);
        try { foreach (var f in Directory.GetFiles(Dir, "*.log")) if (File.GetLastWriteTime(f) < DateTime.Now.AddDays(-14)) File.Delete(f); } catch { }
        writer = new Thread(() =>
        {
            foreach (var line in q.GetConsumingEnumerable())
            {
                try { File.AppendAllText(Path.Combine(Dir, "GameSirMacros-" + DateTime.Now.ToString("yyyyMMdd") + ".log"), line + Environment.NewLine, Encoding.UTF8); }
                catch { }
            }
        }) { IsBackground = true, Name = "Log" };
        writer.Start();
        AppDomain.CurrentDomain.UnhandledException += (o, e) => { Error("Exceção não tratada", e.ExceptionObject as Exception); Flush(); };
        AppDomain.CurrentDomain.ProcessExit += (o, e) => Flush();
    }

    static void Write(string level, string area, string msg)
    {
        var line = string.Format("{0:yyyy-MM-dd HH:mm:ss.fff} [{1}] [{2}] (t{3}) {4}", DateTime.Now, level, area, Thread.CurrentThread.ManagedThreadId, msg);
        q.TryAdd(line);
        lock (Recent) { Recent.AddLast(line); if (Recent.Count > 3000) Recent.RemoveFirst(); }
        var h = Added; if (h != null) try { h(line); } catch { }
    }
    public static void Info(string area, string msg) { Write("INF", area, msg); }
    public static void Debug(string area, string msg) { Write("DBG", area, msg); }
    public static void Warn(string area, string msg) { Write("WRN", area, msg); }
    public static void Error(string area, Exception ex) { Write("ERR", area, ex == null ? "(sem detalhes)" : ex.ToString()); }
    public static void Error(string area, string msg) { Write("ERR", area, msg); }

    public static void Flush()
    {
        var until = DateTime.Now.AddSeconds(2);
        while (q.Count > 0 && DateTime.Now < until) Thread.Sleep(20);
        Thread.Sleep(30);
    }
    public static string ExportDiagnostics()
    {
        Flush();
        var tmp = Path.Combine(Path.GetTempPath(), "GameSirMacros-diag-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        Directory.CreateDirectory(tmp);
        foreach (var f in Directory.GetFiles(Dir, "*.log")) File.Copy(f, Path.Combine(tmp, Path.GetFileName(f)), true);
        if (File.Exists(Config.FilePath)) File.Copy(Config.FilePath, Path.Combine(tmp, "config.json"), true);
        File.WriteAllText(Path.Combine(tmp, "ambiente.txt"), EnvironmentReport(), Encoding.UTF8);
        var zip = Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.Desktop), Path.GetFileName(tmp) + ".zip");
        if (File.Exists(zip)) File.Delete(zip);
        System.IO.Compression.ZipFile.CreateFromDirectory(tmp, zip);
        Directory.Delete(tmp, true);
        Info("Log", "Diagnóstico exportado: " + zip);
        return zip;
    }
    public static string EnvironmentReport()
    {
        var sb = new StringBuilder();
        sb.AppendLine("App: GameSir Macros " + typeof(Log).Assembly.GetName().Version + " (" + typeof(Log).Assembly.Location + ")");
        sb.AppendLine("Windows: " + System.Environment.OSVersion.VersionString + (System.Environment.Is64BitOperatingSystem ? " x64" : ""));
        sb.AppendLine(".NET CLR: " + System.Environment.Version);
        sb.AppendLine("Usuário admin: " + new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent()).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator));
        sb.AppendLine("ViGEmBus: " + (Drivers.ViGEmInstalled() ? "instalado" : "não instalado") + " | HidHide: " + (Drivers.HidHideInstalled() ? "instalado" : "não instalado"));
        sb.AppendLine("Controle físico: " + (Pad.PhysSlot >= 0 ? "jogador " + (Pad.PhysSlot + 1) : "não detectado") + " | Virtual: " + Pad.Status);
        return sb.ToString();
    }
    public static void OpenFolder() { try { Directory.CreateDirectory(Dir); System.Diagnostics.Process.Start("explorer.exe", "\"" + Dir + "\""); } catch { } }
}


