using GameSirMacros.Core.Domain;

namespace GameSirMacros.Core.Abstractions;

/// <summary>Receives the macro's output (a virtual pad overlay).</summary>
public interface IMacroOutput
{
    void Press(PadButtons buttons);
    void Release(PadButtons buttons);
    void SetAxis(PadAxis axis, int value);
    void ResetAxis(PadAxis axis);
}

/// <summary>Blocking, cancellable, high-precision wait used by macro runners.</summary>
public interface IPrecisionDelay
{
    /// <returns>false when cancelled before the time elapsed.</returns>
    bool Wait(int milliseconds, CancellationToken token);
}

public sealed class KeyEventArgs(int virtualKey, bool isDown, bool injected = false, string? modifiers = null, string? via = null) : EventArgs
{
    /// <summary>Modifiers held when the key went down (e.g. "Win+Alt"), or null.</summary>
    public string? Modifiers { get; } = modifiers;
    /// <summary>True when sent by software (SendInput), e.g. by GameSir Nexus.</summary>
    public bool Injected { get; } = injected;
    public int VirtualKey { get; } = virtualKey;
    /// <summary>Stopwatch timestamp of when the key event was seen (latency trace: key → macro).</summary>
    public long SeenAt { get; } = Engine.LatencyMetric.Now();
    public bool IsDown { get; } = isDown;
    /// <summary>Null for the keyboard hook; "Raw Input" when the hook missed the key and the device read delivered it,
    /// "soltura perdida" for a release that never arrived and was made up.</summary>
    public string? Via { get; } = via;
}

/// <summary>Global keyboard source used to receive the keys GameSir Nexus emits for the back buttons.</summary>
public interface IKeyTriggerSource : IDisposable
{
    bool IsRunning { get; }
    void Start();
    /// <summary>Keys reported through <see cref="KeyChanged"/> and swallowed so games never see them.</summary>
    void SetWatchedKeys(IReadOnlyCollection<int> keys);
    /// <summary>Like SetWatchedKeys, but only while Win or Alt is held (a shortcut such as Win+Alt+PrintScreen);
    /// the plain key keeps working.</summary>
    void SetChordKeys(IReadOnlyCollection<int> keys) { }
    /// <summary>Keys taken like <see cref="SetWatchedKeys"/>, except while the user is typing: a keyboard's numeric keypad sends the
    /// same keys as the back buttons, and Windows cannot tell them apart before the key is taken.</summary>
    void SetIdleKeys(IReadOnlyCollection<int> keys) { }
    /// <summary>Installs the hook again now (after sleep, when Windows may have dropped it).</summary>
    void Rearm() { }
    /// <summary>Reports a key-up for every watched key still held (after sleep, when a release may have been lost).</summary>
    void ReleaseAll() { }
    /// <summary>Milliseconds since the hook thread last pumped a message (watchdog; 0 = unknown).</summary>
    long HookSilentMs => 0;
    /// <summary>Milliseconds the dispatch thread has been stuck in one key handler (0 = idle).</summary>
    long DispatchBusyMs => 0;
    /// <summary>Asks the hook thread for a sign of life (the watchdog then reads <see cref="HookSilentMs"/>).</summary>
    void Ping() { }
    /// <summary>Replaces a stalled hook or dispatch thread without stopping the app.</summary>
    void Recover(string why) { }
    event EventHandler<KeyEventArgs>? KeyChanged;
    /// <summary>Waits for the next physical key press (any key) and swallows it.</summary>
    Task<int?> CaptureNextKeyAsync(TimeSpan timeout, CancellationToken token);
    long EventsSeen { get; }
    /// <summary>Last time the given key was received (this session), or null.</summary>
    DateTime? LastSeen(int virtualKey);
    /// <summary>Most recent key press of any key (diagnostics).</summary>
    KeySignal? LastKey { get; }
}

public sealed class PadConnectionInfo
{
    public bool Connected { get; init; }
    public int? Slot { get; init; }
}

/// <summary>The real controller.</summary>
public interface IPhysicalPad : IDisposable
{
    bool IsConnected { get; }
    int? Slot { get; }
    PadState State { get; }
    void Start();
    /// <summary>XInput slot that belongs to our own virtual pad and must not be read as physical.</summary>
    void ExcludeSlot(int? slot);
    void SetRumble(byte large, byte small);
    /// <summary>Raw read of all four XInput slots (null = empty), for diagnostics and slot probing.</summary>
    IReadOnlyList<PadState?> ReadAllSlots();
    PadStats Stats { get; }
    /// <summary>Read the controller every 1 ms while in use (more CPU) instead of every 4 ms.</summary>
    bool FastPolling { get; set; }
    /// <summary>Battery description from XInput (e.g. "Com fio", "Alta"), or null.</summary>
    string? Battery { get; }
    /// <summary>A game is in front: never read slower than every 4 ms, however long the pad stays still.</summary>
    bool Responsive { get => false; set { } }
    /// <summary>Current time between two reads (ms).</summary>
    int PollPeriodMs => 4;
    /// <summary>Milliseconds since the read loop last ran (watchdog).</summary>
    long LoopSilentMs => 0;
    /// <summary>Replaces a stalled read loop with a new thread.</summary>
    void Recover(string why) { }
    /// <summary>Raised on the read thread after every read, changed or not (for time-based rechecks; keep it cheap).</summary>
    event Action? Polled { add { } remove { } }
    event EventHandler<PadState>? StateChanged;
    event EventHandler<PadConnectionInfo>? ConnectionChanged;
}

public enum VirtualPadStatus { NotInstalled, Disconnected, Connecting, Connected, Error }

public sealed class RumbleEventArgs(byte large, byte small) : EventArgs
{
    public byte Large { get; } = large;
    public byte Small { get; } = small;
}

/// <summary>The emulated Xbox 360 pad games read.</summary>
public interface IVirtualPad : IDisposable
{
    VirtualPadStatus Status { get; }
    string? LastError { get; }
    int? UserIndex { get; }
    bool Connect();
    void Disconnect();
    void Submit(in PadState state);
    long ReportsSent { get; }
    /// <summary>Average / worst time spent submitting a report to the driver, in microseconds.</summary>
    double AvgSubmitMicros { get; }
    double MaxSubmitMicros { get; }
    event EventHandler<VirtualPadStatus>? StatusChanged;
    event EventHandler<RumbleEventArgs>? Rumble;
}

/// <summary>The real controller's motors (grips and, where the API and the controller allow, the triggers).</summary>
public interface IHaptics : IDisposable
{
    /// <summary>API in use ("GameInput", "Windows.Gaming.Input", "XInput") or null when no controller can vibrate.</summary>
    string? Backend { get; }
    /// <summary>The trigger motors can be driven through the current API.</summary>
    bool TriggerMotors { get; }
    /// <summary>Plays the motors until the next call. False when nothing could take it.</summary>
    bool Set(in Engine.Rumble rumble);
    /// <summary>Charge in percent when the controller reports it (wireless), else null.</summary>
    int? BatteryPercent { get; }
    /// <summary>The API in use changed (controller plugged, mode switch, setting).</summary>
    event Action? BackendChanged;
}

public interface ISettingsStore
{
    string Location { get; }
    AppSettings Load();
    void Save(AppSettings settings);
}

public sealed record KeySignal(int VirtualKey, bool Injected, DateTime Time);

/// <summary>Read loop statistics. <c>PeakChangesPerSecond</c> = highest rate of new reports seen (≈ what the controller really sends, measured while moving a stick).</summary>
/// <param name="ReportsPerSecond">Reports the controller sent over USB in the last second, 0 while the app is not listening to them.</param>
/// <param name="OnArrivalPercent">Of the new states, how many were read the moment their report arrived (not by the timer).</param>
public readonly record struct PadStats(double PollHz, double ChangesPerSecond, long TotalChanges, double PeakChangesPerSecond = 0,
    double ReportsPerSecond = 0, double OnArrivalPercent = 0);
