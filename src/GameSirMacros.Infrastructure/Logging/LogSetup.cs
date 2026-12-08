using Serilog;
using Serilog.Events;

namespace GameSirMacros.Infrastructure.Logging;

public static class LogSetup
{
    public static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GameSirMacros", "logs");
    public const string Template = "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level:u3}] {Proc} [{Module}] (t{ThreadId}) {Message:lj}{NewLine}{Exception}";

    /// <summary>
    /// Rolling daily files (14 kept, 20 MB cap each), one file per process, + in-memory sink for the live viewer.
    /// One file per process: with a single shared file, a process that failed to open it (locked by
    /// another one at that moment) silently lost every log line until it restarted.
    /// Serilog's own errors go to serilog-erros.txt.
    /// </summary>
    public static Serilog.Core.Logger Create(InMemoryLogSink memory, string process = "janela")
    {
        Directory.CreateDirectory(Folder);
        try
        {
            var selfLog = TextWriter.Synchronized(new StreamWriter(new FileStream(Path.Combine(Folder, $"serilog-erros-{process}.txt"), FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete)) { AutoFlush = true });
            Serilog.Debugging.SelfLog.Enable(selfLog);
        }
        catch { }
        return new LoggerConfiguration()
            .MinimumLevel.Debug()
            .Enrich.FromLogContext()
            .Enrich.WithProperty("Proc", process)
            .Enrich.WithThreadId()
            .Enrich.With(new ModuleEnricher())
            .WriteTo.File(Path.Combine(Folder, $"GameSirMacros-{process}-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 14,
                fileSizeLimitBytes: 20 * 1024 * 1024,
                rollOnFileSizeLimit: true,
                buffered: true, // one disk write per second instead of one per line
                flushToDiskInterval: TimeSpan.FromSeconds(1),
                outputTemplate: Template)
            .WriteTo.Sink(memory, LogEventLevel.Debug)
            .CreateLogger();
    }
}
