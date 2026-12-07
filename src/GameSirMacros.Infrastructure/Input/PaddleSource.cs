using GameSirMacros.Core.Domain;
using Microsoft.Extensions.Logging;
using Windows.Gaming.Input;

namespace GameSirMacros.Infrastructure.Input;

/// <summary>
/// Reads the back paddles natively through Windows.Gaming.Input (Xbox/GIP mode exposes them as
/// Paddle1–4, like on the Elite controller). Works without any keyboard mapping in Nexus.
/// Only GameSir hardware (VID 0x3537) is read, so our own virtual pad is never picked up.
/// The pad list is refreshed only when Windows reports a pad added/removed; with no GameSir pad
/// present the thread just sleeps.
/// </summary>
public sealed class PaddleSource(ILogger<PaddleSource> log) : IDisposable
{
    const ushort GameSirVid = 0x3537;
    const int PollMs = 8;
    const int IdleMs = 1000;
    static readonly (GamepadButtons Bit, BackButton Button, string Name)[] Map =
    {
        (GamepadButtons.Paddle1, BackButton.R5, "Paddle1"),
        (GamepadButtons.Paddle2, BackButton.R4, "Paddle2"),
        (GamepadButtons.Paddle3, BackButton.L5, "Paddle3"),
        (GamepadButtons.Paddle4, BackButton.L4, "Paddle4"),
    };
    const GamepadButtons PaddleMask = GamepadButtons.Paddle1 | GamepadButtons.Paddle2 | GamepadButtons.Paddle3 | GamepadButtons.Paddle4;

    readonly CancellationTokenSource cts = new();
    readonly AutoResetEvent listChanged = new(true);
    readonly object gate = new();
    Thread? thread;
    GameInputPaddles? gameInput;
    GamepadButtons last;      // from Windows.Gaming.Input
    GamepadButtons extra;     // from GameInput (buttons 14–17)
    GamepadButtons combined;  // what the engine has been told
    Gamepad[] pads = Array.Empty<Gamepad>();
    int seen = -1;
    string? lastSummary;

    public event Action<BackButton, bool>? PaddleChanged;
    int wgiPads;
    public int Pads => wgiPads + (gameInput?.Devices ?? 0);
    /// <summary>True once Windows has delivered at least one non-empty reading to this app.</summary>
    public bool ReceivesInput { get; private set; }
    public string? LastPaddle { get; private set; }
    public DateTime? LastPaddleTime { get; private set; }

    public void Start()
    {
        if (thread is not null) return;
        try
        {
            Gamepad.GamepadAdded += OnListChanged;
            Gamepad.GamepadRemoved += OnListChanged;
        }
        catch (Exception ex) { log.LogWarning(ex, "Eventos do Windows.Gaming.Input indisponíveis"); }
        thread = new Thread(Run) { IsBackground = true, Name = "Paddles (WGI)", Priority = ThreadPriority.AboveNormal };
        thread.Start();
        try
        {
            gameInput = new GameInputPaddles(log, OnGameInputExtra, () => { if (!ReceivesInput) { ReceivesInput = true; log.LogInformation("GameInput está entregando leituras do GameSir a este app"); } });
            gameInput.Start();
        }
        catch (Exception ex) { log.LogWarning(ex, "GameInput indisponível"); }
    }

    void OnListChanged(object? sender, Gamepad e) => listChanged.Set();

    void Refresh()
    {
        var all = Gamepad.Gamepads;
        seen = all.Count;
        var found = new List<Gamepad>();
        var ids = new List<string>();
        foreach (var g in all)
        {
            try
            {
                var raw = RawGameController.FromGameController(g);
                if (raw is not null && raw.HardwareVendorId == GameSirVid) found.Add(g);
                ids.Add(raw is null ? "?" : $"{raw.HardwareVendorId:X4}:{raw.HardwareProductId:X4}");
            }
            catch (Exception ex) { log.LogDebug(ex, "Falha lendo controle WGI"); }
        }
        pads = found.ToArray();
        wgiPads = pads.Length;
        var summary = pads.Length + "|" + string.Join(",", ids);
        if (summary == lastSummary) return;
        lastSummary = summary;
        log.LogInformation("Windows.Gaming.Input: {N} controle(s) GameSir visível(is); todos: {All}", pads.Length, ids.Count == 0 ? "nenhum" : string.Join(", ", ids));
    }

    void Run()
    {
        var handles = new WaitHandle[] { cts.Token.WaitHandle, listChanged };
        try
        {
            log.LogInformation("Leitura nativa das pás (Windows.Gaming.Input) iniciada");
            while (!cts.IsCancellationRequested)
            {
                var current = pads;
                if (current.Length == 0)
                {
                    Release();
                    // Sleep until a pad is added (or a safety re-check every second).
                    if (WaitHandle.WaitAny(handles, IdleMs) == 1) Refresh();
                    else if (Gamepad.Gamepads.Count != seen) Refresh(); // safety net if an event was missed
                    continue;
                }

                GamepadButtons now = GamepadButtons.None;
                foreach (var g in current)
                {
                    var r = g.GetCurrentReading();
                    if (!ReceivesInput && (r.Buttons != GamepadButtons.None || r.LeftTrigger > 0.05 || Math.Abs(r.LeftThumbstickX) > 0.2))
                    {
                        log.LogInformation("Windows.Gaming.Input está entregando leituras a este app");
                        ReceivesInput = true;
                    }
                    now |= r.Buttons;
                }
                Apply(now);
                if (WaitHandle.WaitAny(handles, PollMs) == 1) Refresh();
            }
        }
        catch (Exception ex) { log.LogWarning(ex, "Leitura nativa das pás indisponível"); }
    }

    /// <summary>A pad that disappears while a paddle is held must not leave the macro stuck.</summary>
    void Release() { if ((last & PaddleMask) != 0) Apply(GamepadButtons.None); }

    /// <summary>GameInput extra button index (14–17) → Paddle1–4 (same order as the Elite controller).</summary>
    void OnGameInputExtra(int index, bool down)
    {
        var bit = index switch { 14 => GamepadButtons.Paddle1, 15 => GamepadButtons.Paddle2, 16 => GamepadButtons.Paddle3, 17 => GamepadButtons.Paddle4, _ => GamepadButtons.None };
        if (bit == GamepadButtons.None) return;
        lock (gate)
        {
            extra = down ? extra | bit : extra & ~bit;
            Emit("GameInput");
        }
    }

    void Apply(GamepadButtons now)
    {
        lock (gate) { last = now; Emit("Windows.Gaming.Input"); }
    }

    void Emit(string source)
    {
        var now = (last | extra) & PaddleMask;
        var changed = (now ^ combined) & PaddleMask;
        combined = now;
        if (changed == GamepadButtons.None) return;
        foreach (var (bit, button, name) in Map)
        {
            if ((changed & bit) == 0) continue;
            bool down = (now & bit) != 0;
            if (down) { LastPaddle = $"{name} → {button}"; LastPaddleTime = DateTime.Now; }
            log.LogInformation("Pá nativa {Name} ({Button}) {Edge} via {Source}", name, button, down ? "apertada" : "solta", source);
            try { PaddleChanged?.Invoke(button, down); } catch (Exception ex) { log.LogError(ex, "Erro tratando pá {Name}", name); }
        }
    }

    public void Dispose()
    {
        try { Gamepad.GamepadAdded -= OnListChanged; Gamepad.GamepadRemoved -= OnListChanged; } catch { }
        gameInput?.Dispose();
        cts.Cancel();
        thread?.Join(500);
    }
}
