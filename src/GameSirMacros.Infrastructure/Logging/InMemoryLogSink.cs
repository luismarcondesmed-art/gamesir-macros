using Serilog.Core;
using Serilog.Events;

namespace GameSirMacros.Infrastructure.Logging;

/// <summary>Keeps the most recent log entries in memory for the live log viewer.</summary>
public sealed class InMemoryLogSink : ILogEventSink
{
    public const int Capacity = 5000;
    readonly LinkedList<LogEntry> entries = new();
    readonly object gate = new();

    public event Action<LogEntry>? Emitted;

    public IReadOnlyList<LogEntry> Snapshot() { lock (gate) return entries.ToList(); }

    /// <summary>Entries from another process (the background agent).</summary>
    public void Add(LogEntry entry)
    {
        lock (gate)
        {
            entries.AddLast(entry);
            if (entries.Count > Capacity) entries.RemoveFirst();
        }
        Emitted?.Invoke(entry);
    }

    public void Emit(LogEvent e)
    {
        var module = e.Properties.TryGetValue("Module", out var m) && m is ScalarValue { Value: string s } ? s : "App";
        var tid = e.Properties.TryGetValue("ThreadId", out var t) && t is ScalarValue { Value: int i } ? i : 0;
        var entry = new LogEntry(e.Timestamp.LocalDateTime, (LogLevelKind)(int)e.Level, module, tid, e.RenderMessage(), e.Exception?.ToString());
        lock (gate)
        {
            entries.AddLast(entry);
            if (entries.Count > Capacity) entries.RemoveFirst();
        }
        Emitted?.Invoke(entry);
    }
}

/// <summary>Adds a short "Module" property (last segment of the SourceContext type name).</summary>
public sealed class ModuleEnricher : ILogEventEnricher
{
    public void Enrich(LogEvent e, ILogEventPropertyFactory f)
    {
        var ctx = e.Properties.TryGetValue("SourceContext", out var v) && v is ScalarValue { Value: string s } ? s : "App";
        var dot = ctx.LastIndexOf('.');
        e.AddPropertyIfAbsent(f.CreateProperty("Module", dot >= 0 ? ctx[(dot + 1)..] : ctx));
    }
}
