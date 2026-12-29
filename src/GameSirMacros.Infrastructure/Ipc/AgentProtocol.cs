using System.Diagnostics;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using GameSirMacros.Core.Abstractions;
using GameSirMacros.Core.Domain;
using GameSirMacros.Core.Engine;

namespace GameSirMacros.Infrastructure.Ipc;

/// <summary>
/// Link between the background agent (owns the controller, the macro engine and the virtual pad)
/// and the window process. One JSON object per line: {"op":…, "id":…, "data":…}.
/// Requests carry an id &gt; 0 and get a reply with the same id; events use id 0.
/// </summary>
public static class AgentPipe
{
    public const string AgentExe = "GameSirMacros.Agent.exe";
    public const string UiExe = "GameSirMacros.exe";
    /// <summary>Held by the agent while it runs (one per Windows session).</summary>
    public const string AgentMutex = @"Local\GameSirMacros.Agent";
    /// <summary>Held by the window process while it runs.</summary>
    public const string UiMutex = @"Local\GameSirMacros.Window";
    /// <summary>Set to bring the running window to the front.</summary>
    public const string UiShowEvent = @"Local\GameSirMacros.Window.Show";
    /// <summary>Older versions (2.5.x, one process): their mutex and "please quit" event.</summary>
    public const string LegacyMutex = @"Local\GameSirMacros.v2", LegacyExitEvent = @"Local\GameSirMacros.v2.Exit";

    public static string Name => $"GameSirMacros.Agent.s{Process.GetCurrentProcess().SessionId}";

    public static readonly JsonSerializerOptions Json = new()
    {
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    /// <summary>Pipe only the current user can open.</summary>
    public static NamedPipeServerStream CreateServer()
    {
        var sec = new PipeSecurity();
        sec.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(Name, PipeDirection.InOut, 2, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, sec);
    }
}

public sealed record Envelope(string Op, int Id, JsonElement Data)
{
    public T? As<T>() => Data.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ? default : Data.Deserialize<T>(AgentPipe.Json);
}

/// <summary>
/// Line-framed JSON over a pipe. Send never blocks the caller: a writer thread drains a bounded
/// queue, so a stalled peer can't freeze the macro engine. Read is for one reader thread.
/// </summary>
public sealed class PipeChannel : IDisposable
{
    readonly Stream stream;
    readonly StreamReader reader;
    readonly StreamWriter writer;
    readonly Channel<string> outbox = Channel.CreateBounded<string>(
        new BoundedChannelOptions(4000) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
    volatile bool broken;

    public PipeChannel(Stream stream)
    {
        this.stream = stream;
        reader = new StreamReader(stream, new UTF8Encoding(false), false, 8192, leaveOpen: true);
        writer = new StreamWriter(stream, new UTF8Encoding(false), 8192, leaveOpen: true) { NewLine = "\n" };
        new Thread(WriteLoop) { IsBackground = true, Name = "PipeWriter" }.Start();
    }

    void WriteLoop()
    {
        try
        {
            var r = outbox.Reader;
            while (r.WaitToReadAsync().AsTask().GetAwaiter().GetResult())
            {
                while (r.TryRead(out var line)) writer.WriteLine(line);
                writer.Flush();
            }
        }
        catch (Exception) { broken = true; try { stream.Dispose(); } catch { } }
    }

    public bool Send(string op, object? data = null, int id = 0)
    {
        if (broken) return false;
        var o = new JsonObject { ["op"] = op, ["id"] = id };
        if (data is not null) o["data"] = JsonSerializer.SerializeToNode(data, data.GetType(), AgentPipe.Json);
        return outbox.Writer.TryWrite(o.ToJsonString());
    }

    /// <summary>Next message, or null when the other side went away.</summary>
    public Envelope? Read()
    {
        string? line;
        try { line = reader.ReadLine(); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { return null; }
        if (line is null) return null;
        // The other side can die in the middle of a line (killed, crash, update). The cut line used to throw on the reader
        // thread and take this process down with it; now it only ends the connection, and a new one is made.
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            var data = root.TryGetProperty("data", out var d) ? d.Clone() : default;
            return new Envelope(root.GetProperty("op").GetString() ?? "", root.TryGetProperty("id", out var i) ? i.GetInt32() : 0, data);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException) { return null; }
    }

    public void Dispose()
    {
        outbox.Writer.TryComplete();
        try { stream.Dispose(); } catch { }
        reader.Dispose();
    }
}

/// <summary>Operation names.</summary>
public static class Op
{
    // window → agent (requests)
    public const string Hello = "hello", Live = "live", Apply = "apply", Profile = "profile", Enabled = "enabled",
        ConnectVirtual = "connectVirtual", Test = "test", RecordStart = "recStart", RecordStop = "recStop",
        CaptureKey = "captureKey", Autostart = "autostart", Export = "export", ExitAll = "exitAll", Ok = "ok",
        GameRule = "gameRule", HapticTest = "hapticTest", InstallUpdate = "installUpdate";
    // agent → window (events)
    public const string Snapshot = "snap", Trigger = "trigger", MacroState = "macro", SettingsChanged = "settings",
        Log = "log", Show = "show", Exit = "exit", Recorded = "recorded";
}

public sealed record PadDto(ushort B, byte Lt, byte Rt, short Lx, short Ly, short Rx, short Ry)
{
    public static PadDto From(in PadState s) => new((ushort)s.Buttons, s.LeftTrigger, s.RightTrigger, s.LeftX, s.LeftY, s.RightX, s.RightY);
    public PadState ToState() => new((PadButtons)B, Lt, Rt, Lx, Ly, Rx, Ry);
}

public sealed record TriggerDto(BackButton Button, bool Down);
/// <summary>A macro recorded from the controller (agent side) that the window must copy into its settings.</summary>
/// <param name="Restored">Set when a recording was undone: the whole binding as it was before.</param>
public sealed record RecordedDto(int Profile, BackButton Button, List<MacroStep> Steps, ButtonBinding? Restored = null);
public sealed record MacroStateDto(BackButton? Button, string Macro, bool Running);
public sealed record HelloReply(string Settings, AgentSnapshot Snapshot, List<LogDto> Logs, string Version, string AgentPath);
public sealed record LogDto(DateTime Time, int Level, string Module, int ThreadId, string Message, string? Exception);
public sealed record ShowDto(string? Page);

/// <summary>Everything the window shows about the agent, sent ~2×/s (60×/s while a live view is open).</summary>
public sealed class AgentSnapshot
{
    // physical controller
    public bool PhysConnected { get; set; }
    public int? PhysSlot { get; set; }
    public PadDto Phys { get; set; } = PadDto.From(PadState.Neutral);
    public double PollHz { get; set; }
    public double ChangesPerSecond { get; set; }
    public double PeakChangesPerSecond { get; set; }
    public long TotalChanges { get; set; }
    public double ReportsPerSecond { get; set; }
    public double OnArrivalPercent { get; set; }
    public string? Battery { get; set; }
    // mixer
    public PadDto Output { get; set; } = PadDto.From(PadState.Neutral);
    public ushort OverlayButtons { get; set; }
    public int OverriddenAxes { get; set; }
    // virtual pad
    public VirtualPadStatus VirtualStatus { get; set; }
    public string? VirtualError { get; set; }
    public int? VirtualUserIndex { get; set; }
    public long ReportsSent { get; set; }
    public double AvgSubmitMicros { get; set; }
    public double MaxSubmitMicros { get; set; }
    public int? VirtualSlot { get; set; }
    // engine
    public bool EngineEnabled { get; set; }
    public long TriggerCount { get; set; }
    public long RunsStarted { get; set; }
    public string? LastRun { get; set; }
    public List<MacroRunInfo> Runs { get; set; } = new();
    public bool IsRecording { get; set; }
    // back buttons
    public bool KeysRunning { get; set; }
    public long KeysSeen { get; set; }
    public KeySignal? LastKey { get; set; }
    public Dictionary<int, DateTime> KeyLastSeen { get; set; } = new();
    public string ControllerMode { get; set; } = "None";
    public string ShareStatus { get; set; } = "";
    public string? AutoProfileGame { get; set; }
    public List<string> RecentApps { get; set; } = new();
    /// <summary>Latency per game session, last 7 days, newest first (Status → Saúde).</summary>
    public List<GameSirMacros.Core.Engine.LatencySession> LatencySessions { get; set; } = new();
    public string? LastBackSignal { get; set; }
    // game detection
    public bool GameActive { get; set; }
    public bool GameTesting { get; set; }
    public string? GameExe { get; set; }
    public string? GameName { get; set; }
    public string? GameReason { get; set; }
    /// <summary>A game still running, in front or not: an update waits for it to close.</summary>
    public string? OpenGame { get; set; }
    public string? CandidateExe { get; set; }
    public string? CandidateVerdict { get; set; }
    // vibration
    public string? HapticsApi { get; set; }
    public string HapticsText { get; set; } = "";
    public bool HapticsTriggers { get; set; }
    public int? BatteryPercent { get; set; }
    // agent
    public DateTime StartedAt { get; set; }
    public bool MacrosEnabled { get; set; }
    public int ActiveProfile { get; set; }
    public bool StartWithWindows { get; set; }
    public string CloakText { get; set; } = "";
    public bool CloakServiceAvailable { get; set; }
    public string? CloakReply { get; set; }
    public long PrivateBytes { get; set; }
    public long WorkingSet { get; set; }
    public int Threads { get; set; }
    // ghost RB filter (4.2)
    public long GhostSuppressed { get; set; }
    public long GhostRecovered { get; set; }
    public long GhostDelayed { get; set; }
    public int GhostWindowMs { get; set; }
    public long GhostLeadMaxMs { get; set; }
    public long GhostLagMaxMs { get; set; }
    public long GhostStickyMaxMs { get; set; }
    // reliability (4.2)
    public int PollPeriodMs { get; set; }
    public long WatchdogRecoveries { get; set; }
    public long LostKeyReleases { get; set; }
    // back-button keys (4.2.1)
    /// <summary>Keys from the controller keyboard seen by Raw Input (-1 = reader off).</summary>
    public long ControllerKeys { get; set; } = -1;
    public long HookMisses { get; set; }
    public long PassedOutsideGame { get; set; }
    public string? LastPassedOutside { get; set; }
    public List<string> UnknownControllerKeys { get; set; } = new();
}

/// <summary>"Sempre / nunca é jogo" for an executable (Rule: true, false or null = automatic).</summary>
public sealed record GameRuleDto(string Exe, bool? Rule);
/// <summary>Reply to a vibration test: API used (null = none reached the controller) and whether triggers vibrate.</summary>
public sealed record HapticTestReply(string? Api, bool Triggers, string Detail);
/// <summary>Window → agent: install this downloaded update through the Helper service (silent, reopens the app).</summary>
public sealed record InstallUpdateRequest(string Path, bool RestorePoint);
