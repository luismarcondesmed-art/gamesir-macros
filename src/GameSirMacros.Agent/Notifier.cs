using System;
using System.Threading;
using GameSirMacros.Core.Abstractions;
using Microsoft.Extensions.Logging;

namespace GameSirMacros.Agent;

/// <summary>
/// Discreet Windows notifications through the tray icon (shown as toasts, so Windows' Do not disturb and
/// game mode silence them). Only things worth knowing: the controller dropped, the battery is low,
/// an update was installed, a game switched the profile while the in-game panel is off.
/// No timers run while the controller is disconnected.
/// </summary>
public sealed class Notifier : IDisposable
{
    readonly AgentRuntime runtime;
    readonly IPhysicalPad pad;
    readonly Action<string, string> show;
    readonly ILogger log;
    readonly Timer disconnectTimer, batteryTimer;
    long connectedAt;
    bool batteryWarned;
    const int DisconnectGraceMs = 4000, MinConnectedMs = 15_000, BatteryEveryMs = 5 * 60_000;

    public Notifier(AgentRuntime runtime, IPhysicalPad pad, Action<string, string> show, ILogger log)
    {
        this.runtime = runtime; this.pad = pad; this.show = show; this.log = log;
        disconnectTimer = new Timer(_ => DisconnectedForReal(), null, Timeout.Infinite, Timeout.Infinite);
        batteryTimer = new Timer(_ => CheckBattery(), null, Timeout.Infinite, Timeout.Infinite);
        pad.ConnectionChanged += (_, c) =>
        {
            if (c.Connected)
            {
                disconnectTimer.Change(Timeout.Infinite, Timeout.Infinite);
                connectedAt = Environment.TickCount64;
                batteryWarned = false;
                batteryTimer.Change(30_000, BatteryEveryMs);
            }
            else
            {
                batteryTimer.Change(Timeout.Infinite, Timeout.Infinite);
                // a mode switch or a cable wiggle reconnects within a second or two: only a real drop is announced
                if (connectedAt != 0 && Environment.TickCount64 - connectedAt >= MinConnectedMs) disconnectTimer.Change(DisconnectGraceMs, Timeout.Infinite);
            }
        };
        runtime.AutoProfileSwitched += (exe, profile) =>
        {
            if (!runtime.Settings.OverlayEnabled) Show($"Perfil: {profile}", $"Trocado automaticamente para {exe}.");
        };
        runtime.GameChanged += (now, before) =>
        {
            if (!runtime.Settings.GameDetection.Notify || !now.Active || now.Testing || string.Equals(now.Exe, before.Exe, StringComparison.OrdinalIgnoreCase)) return;
            Show($"Jogo detectado: {now.Name}", "Macros e botões traseiros ativos.");
        };
    }

    /// <summary>Once, at start: the app was updated since it last ran.</summary>
    public void AnnounceVersion(string version)
    {
        var last = runtime.Settings.LastRunVersion;
        if (last == version) return;
        runtime.Settings.LastRunVersion = version;
        runtime.SaveSoon();
        if (last is not null) Show("GameSir Macros atualizado", $"Versão {version} instalada.");
    }

    void DisconnectedForReal()
    {
        if (pad.IsConnected) return;
        Show("Controle desconectado", "As macros voltam sozinhas quando ele reconectar.");
    }

    void CheckBattery()
    {
        var b = pad.Battery;
        if (batteryWarned || b is not ("Baixa" or "Vazia")) return;
        batteryWarned = true;
        Show("Bateria do controle baixa", b == "Vazia" ? "Quase sem carga: conecte o cabo." : "Hora de carregar o controle.");
    }

    void Show(string title, string text)
    {
        if (!runtime.Settings.Notifications || runtime.ReadOnly) return;
        log.LogInformation("Notificação: {Title} · {Text}", title, text);
        show(title, text);
    }

    public void Dispose()
    {
        disconnectTimer.Dispose();
        batteryTimer.Dispose();
    }
}
