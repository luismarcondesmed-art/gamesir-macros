namespace GameSirMacros.Infrastructure.Logging;

public enum LogLevelKind { Verbose, Debug, Information, Warning, Error, Fatal }

public sealed record LogEntry(DateTime Time, LogLevelKind Level, string Module, int ThreadId, string Message, string? Exception)
{
    public string LevelShort => Level switch
    {
        LogLevelKind.Verbose => "VRB", LogLevelKind.Debug => "DBG", LogLevelKind.Information => "INF",
        LogLevelKind.Warning => "WRN", LogLevelKind.Error => "ERR", _ => "FTL",
    };

    public override string ToString() =>
        $"{Time:HH:mm:ss.fff} {LevelShort} [{Module}] {Message}" + (Exception is null ? "" : Environment.NewLine + Exception);
}
