using Serilog;
using Serilog.Events;

namespace GameSirMacros.Infrastructure.Logging;

public static class LogSetup
{
    public static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GameSirMacros", "logs");
    public const string Template = "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level:u3}] {Proc} [{Module}] (t{ThreadId}) {Message:lj}{NewLine}{Exception}";

    /// <summary>Rolling daily files (14 kept, 20 MB cap each) + in-memory sink for the live viewer.</summary>
    public static Serilog.Core.Logger Create(InMemoryLogSink memory, string process = "janela")
    {
        Directory.CreateDirectory(Folder);
        return new LoggerConfiguration()
            .MinimumLevel.Debug()
            .Enrich.FromLogContext()
            .Enrich.WithProperty("Proc", process)
            .Enrich.WithThreadId()
            .Enrich.With(new ModuleEnricher())
            .WriteTo.File(Path.Combine(Folder, "GameSirMacros-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 14,
                fileSizeLimitBytes: 20 * 1024 * 1024,
                rollOnFileSizeLimit: true,
                shared: true,
                flushToDiskInterval: TimeSpan.FromSeconds(1),
                outputTemplate: Template)
            .WriteTo.Sink(memory, LogEventLevel.Debug)
            .CreateLogger();
    }
}
