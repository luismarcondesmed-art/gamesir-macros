using GameSirMacros.Core.Abstractions;
using GameSirMacros.Core.Domain;
using GameSirMacros.Core.Engine;
using Microsoft.Extensions.Logging;

namespace GameSirMacros.Infrastructure.Output;

/// <summary>
/// Drives the real controller's motors through the best standard Windows API that can see it:
/// GameInput (4 motors, works in the background) → Windows.Gaming.Input Gamepad.Vibration (4 motors) → XInputSetState
/// (2 grip motors). Which API reaches the controller depends on its mode and on HidHide (a cloaked device is only visible
/// to whitelisted processes, and GameInput reads through a Windows service), so the choice is re-made whenever the
/// controller connects, disconnects or switches mode. The virtual Xbox 360 is never a target.
/// </summary>
public sealed class ControllerHaptics : IHaptics
{
    readonly IPhysicalPad physical;
    readonly Func<HapticsApi> preferred;
    readonly ILogger log;
    readonly object gate = new();
    GameInputDevices? gameInput;
    bool gameInputTried;
    WgiGamepads? wgi;
    string? backend;
    Rumble last;

    public ControllerHaptics(IPhysicalPad physical, Func<HapticsApi> preferred, ILogger log)
    {
        this.physical = physical; this.preferred = preferred; this.log = log;
        physical.ConnectionChanged += (_, _) => Reselect("controle " + (physical.IsConnected ? "conectado" : "desconectado"));
    }

    public string? Backend => backend;
    public bool TriggerMotors => backend switch
    {
        "GameInput" => gameInput?.TriggerMotors == true,
        "Windows.Gaming.Input" => true,
        _ => false,
    };
    public event Action? BackendChanged;

    /// <summary>Detail for the status page ("GameInput · VID 3537 PID 6701 · 4 motores").</summary>
    public string Describe() => backend switch
    {
        null => physical.IsConnected ? "nenhuma API alcança o controle" : "controle desconectado",
        "GameInput" => "GameInput · " + (gameInput?.Describe() ?? "?"),
        "XInput" => $"XInput · slot {physical.Slot} · 2 motores (sem gatilhos)",
        _ => backend + " · 4 motores",
    };

    public int? BatteryPercent => backend == "GameInput" ? gameInput?.BatteryPercent : backend == "Windows.Gaming.Input" ? wgi?.BatteryPercent : null;

    public void Start()
    {
        EnsureGameInput();
        Reselect("início");
    }

    void EnsureGameInput()
    {
        if (gameInputTried) return;
        gameInputTried = true;
        gameInput = GameInputDevices.TryCreate(log);
        if (gameInput is not null) gameInput.Changed += () => Reselect("GameInput");
    }

    /// <summary>The setting changed or a device came and went: pick the API again.</summary>
    public void Reselect(string why)
    {
        string? chosen;
        string? before;
        lock (gate)
        {
            var want = preferred();
            EnsureGameInput();
            bool gi = gameInput?.HasDevice == true;
            if (want == HapticsApi.WindowsGamingInput || (want == HapticsApi.Auto && !gi && physical.IsConnected))
            {
                // Loaded only when needed: Windows.Gaming.Input brings the WinRT runtime into the agent.
                wgi ??= WgiGamepads.TryCreate(log, () => Reselect("Windows.Gaming.Input"));
            }
            bool w = wgi?.HasDevice == true;
            chosen = want switch
            {
                HapticsApi.GameInput => gi ? "GameInput" : null,
                HapticsApi.WindowsGamingInput => w ? "Windows.Gaming.Input" : null,
                HapticsApi.XInput => physical.IsConnected ? "XInput" : null,
                _ => gi ? "GameInput" : w ? "Windows.Gaming.Input" : physical.IsConnected ? "XInput" : null,
            };
            before = backend;
            if (chosen == before) return;
            if (before is not null && !last.IsOff) Write(before, Rumble.Off); // nothing keeps playing on the API we leave
            backend = chosen;
            last = Rumble.Off;
        }
        log.LogInformation("Vibração: {Api} ({Why}; escolha {Pref})", chosen is null ? "nenhuma API disponível" : Describe(), why, preferred());
        BackendChanged?.Invoke();
    }

    public bool Set(in Rumble r)
    {
        lock (gate)
        {
            if (backend is null) return false;
            bool ok = Write(backend, r);
            if (ok) last = r;
            return ok;
        }
    }

    bool Write(string api, in Rumble r)
    {
        try
        {
            switch (api)
            {
                case "GameInput": return gameInput?.Set(r) == true;
                case "Windows.Gaming.Input": return wgi?.Set(r) == true;
                case "XInput":
                    if (!physical.IsConnected) return false;
                    physical.SetRumble((byte)MathF.Round(r.Low * 255), (byte)MathF.Round(r.High * 255));
                    return true;
            }
        }
        catch (Exception ex) { log.LogDebug(ex, "Falha ao vibrar via {Api}", api); }
        return false;
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (backend is not null) Write(backend, Rumble.Off);
            backend = null;
        }
        wgi?.Dispose();
        gameInput?.Dispose();
    }
}

/// <summary>Windows.Gaming.Input gamepads made by GameSir (VID 3537): 4-motor vibration and battery report.</summary>
sealed class WgiGamepads : IDisposable
{
    readonly ILogger log;
    readonly Action changed;
    readonly object gate = new();
    Windows.Gaming.Input.Gamepad? pad;

    WgiGamepads(ILogger log, Action changed) { this.log = log; this.changed = changed; }

    public static WgiGamepads? TryCreate(ILogger log, Action changed)
    {
        try
        {
            var w = new WgiGamepads(log, changed);
            Windows.Gaming.Input.Gamepad.GamepadAdded += w.OnChanged;
            Windows.Gaming.Input.Gamepad.GamepadRemoved += w.OnChanged;
            w.Refresh();
            log.LogInformation("Windows.Gaming.Input aberto para vibração ({State})", w.pad is null ? "controle GameSir não visto" : "controle GameSir visto");
            return w;
        }
        catch (Exception ex) { log.LogInformation("Windows.Gaming.Input indisponível: {Error}", ex.Message); return null; }
    }

    void OnChanged(object? sender, Windows.Gaming.Input.Gamepad e)
    {
        bool had = HasDevice;
        Refresh();
        if (had != HasDevice) changed();
    }

    void Refresh()
    {
        Windows.Gaming.Input.Gamepad? found = null;
        foreach (var g in Windows.Gaming.Input.Gamepad.Gamepads)
        {
            var raw = Windows.Gaming.Input.RawGameController.FromGameController(g);
            if (raw?.HardwareVendorId == GameInputDevices.GameSirVid) { found = g; break; }
        }
        lock (gate) pad = found;
    }

    public bool HasDevice { get { lock (gate) return pad is not null; } }

    public bool Set(in Rumble r)
    {
        lock (gate)
        {
            if (pad is null) return false;
            pad.Vibration = new Windows.Gaming.Input.GamepadVibration { LeftMotor = r.Low, RightMotor = r.High, LeftTrigger = r.LeftTrigger, RightTrigger = r.RightTrigger };
            return true;
        }
    }

    public int? BatteryPercent
    {
        get
        {
            Windows.Gaming.Input.Gamepad? p;
            lock (gate) p = pad;
            var b = p?.TryGetBatteryReport();
            if (b?.FullChargeCapacityInMilliwattHours is int full && full > 0 && b.RemainingCapacityInMilliwattHours is int rem)
                return Math.Clamp((int)Math.Round(rem * 100.0 / full), 0, 100);
            return null;
        }
    }

    public void Dispose()
    {
        try
        {
            Windows.Gaming.Input.Gamepad.GamepadAdded -= OnChanged;
            Windows.Gaming.Input.Gamepad.GamepadRemoved -= OnChanged;
            lock (gate) { if (pad is not null) pad.Vibration = default; pad = null; }
        }
        catch (Exception ex) { log.LogDebug(ex, "Erro ao fechar o Windows.Gaming.Input"); }
    }
}
