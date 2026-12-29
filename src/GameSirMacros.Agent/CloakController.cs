using System;
using System.Threading;
using System.Threading.Tasks;
using GameSirMacros.Core.Abstractions;
using GameSirMacros.Infrastructure.Helper;
using Microsoft.Extensions.Logging;

namespace GameSirMacros.Agent;

/// <summary>
/// Fully automatic: asks the "GameSir Macros Helper" service to hide the physical controller
/// from games only while this app runs with macros enabled and the virtual pad connected.
/// The service turns hiding off by itself when we pause, exit or crash (pipe closes), on logoff
/// and on shutdown. No user action is involved.
/// </summary>
public sealed class CloakController : IDisposable
{
    readonly HelperClient helper;
    readonly AgentRuntime runtime;
    readonly ILogger<CloakController> log;
    readonly object gate = new();
    readonly Timer heartbeat;
    bool? sent;
    volatile bool shuttingDown;
    int released;

    public CloakController(HelperClient helper, AgentRuntime runtime, ILogger<CloakController> log)
    {
        this.helper = helper; this.runtime = runtime; this.log = log;
        heartbeat = new Timer(_ => Apply("verificação periódica"), null, Timeout.Infinite, Timeout.Infinite);
        runtime.MacrosEnabledChanged += on => ApplyAsync(on ? "macros ativadas" : "macros pausadas");
        runtime.Virtual.StatusChanged += (_, s) => ApplyAsync("controle virtual " + s);
        // back from Xbox mode: if the virtual pad did not return in time, the controller must not stay hidden
        runtime.SteppedAsideChanged += aside => { ApplyAsync(aside ? runtime.XboxMode ? "modo Xbox" : "controle desligado" : "controle no modo PC"); if (!aside) Task.Delay(runtime.RejoinMs + 500).ContinueWith(_ => ApplyAsync("conferência depois da volta do controle")); };
    }

    /// <summary>Last reply from the service ("OK on hidhide", …) or null if unreachable.</summary>
    public string? LastReply { get; private set; }
    public bool ServiceAvailable { get; private set; }

    public string Describe()
    {
        if (runtime.ReadOnly) return "desligada (modo de teste)";
        if (!ServiceAvailable) return HelperClient.ServiceInstalled ? "serviço não responde" : "indisponível (serviço auxiliar não instalado)";
        if (LastReply?.Contains("nohidhide") == true) return "HidHide não instalado (jogos veem os dois controles)";
        if (LastReply?.StartsWith("OK on") == true) return runtime.SteppedAside ? "pronta: o controle volta já oculto" : "ativa: jogos veem só o controle virtual";
        return Desired ? "ligando…" : "pausada: controle físico visível";
    }

    bool Desired => ShouldHide(shuttingDown, runtime.Settings.MacrosEnabled, runtime.Virtual.Status == VirtualPadStatus.Connected, runtime.KeepHidden);
    internal static bool ShouldHide(bool shuttingDown, bool macrosOn, bool virtualConnected, bool keepHidden) => !shuttingDown && macrosOn && (virtualConnected || keepHidden);

    /// <summary>Hiding started with the controller visible and a game open: the game may keep the controller it already opened.</summary>
    public event Action? HidLate;

    public void OnStartup()
    {
        if (runtime.ReadOnly) return;
        ApplyAsync("início do app");
        heartbeat.Change(60_000, 60_000); // state changes call Apply directly; this only repairs a helper restart
    }

    public void ApplyAsync(string reason) { if (!runtime.ReadOnly) Task.Run(() => Apply(reason)); }

    void Apply(string reason)
    {
        // After ReleaseNow the pipe is closed on purpose. A late state change (the virtual pad disconnecting while the
        // agent shuts down) used to open a new connection without "BYE"; when the process then exited, the service
        // took it for a crash and reopened the agent: "Sair" on the tray brought the app back 5 s later.
        if (runtime.ReadOnly || shuttingDown) return;
        lock (gate)
        {
            if (shuttingDown) return;
            bool want = Desired;
            var reply = helper.Send(want ? "ENABLE" : "DISABLE");
            bool wasAvailable = ServiceAvailable;
            ServiceAvailable = reply is not null;
            if (reply is null)
            {
                if (wasAvailable || sent is null) log.LogWarning("Ocultação automática indisponível: serviço GameSir Macros Helper {State}", HelperClient.ServiceState);
                sent = null;
                LastReply = null;
                return;
            }
            if (sent != want || reply != LastReply)
                log.LogInformation("Ocultação automática: {Want} ({Reason}) → serviço: {Reply}", want ? "ligar" : "desligar", reason, reply);
            bool late = want && sent != true && reply.StartsWith("OK on hidhide") && runtime.Virtual.Status == VirtualPadStatus.Connected && runtime.Physical.IsConnected && runtime.LastGame is { Active: true, Testing: false };
            sent = want;
            LastReply = reply;
            if (late)
            {
                log.LogWarning("Controle ocultado com o jogo já aberto: o jogo pode continuar lendo o controle físico até ele ser reconectado");
                HidLate?.Invoke();
            }
        }
    }

    /// <summary>Exit/crash/logoff: synchronous; closing the pipe alone already makes the service un-hide.
    /// <paramref name="clean"/>: the user (or Windows) closed the app on purpose, so the service must not reopen it
    /// (without "BYE" a dropped connection means a crash and the service restarts the agent).</summary>
    public void ReleaseNow(string reason, bool clean = false)
    {
        // Exit calls this from the tray handler and again on the way out: the second call reopened the pipe after BYE
        // and sent BYE/DISABLE twice (21/12 22:39). Only the first one talks to the service.
        if (Interlocked.Exchange(ref released, 1) == 1) return;
        try
        {
            shuttingDown = true;
            heartbeat.Change(Timeout.Infinite, Timeout.Infinite);
            if (runtime.ReadOnly) { helper.Dispose(); return; }
            if (clean && ServiceAvailable && helper.Send("BYE") is string bye) log.LogDebug("Serviço avisado da saída: {Reply}", bye);
            if (sent != true) { helper.Dispose(); return; }
            var reply = helper.Send("DISABLE");
            log.LogInformation("Ocultação automática desligada ({Reason}) → {Reply}", reason, reply ?? "serviço indisponível");
            helper.Dispose();
        }
        catch (Exception ex) { log.LogError(ex, "Falha ao desligar a ocultação ({Reason})", reason); }
    }

    /// <summary>Asks the Helper service to install a downloaded update silently (it checks the file against the
    /// official manifest itself). Reply "OK x.y.z" / "ERR …", or null when the service is unreachable or too old.</summary>
    public string? RequestUpdate(string path, bool restorePoint, bool reopen)
    {
        if (runtime.ReadOnly || !HelperClient.ServiceInstalled || path.IndexOfAny(new[] { '\r', '\n' }) >= 0) return null;
        var reply = helper.Send($"UPDATE {(restorePoint ? 1 : 0)} {(reopen ? 1 : 0)} {path}");
        log.LogInformation("Atualização pelo serviço: {Reply}", reply ?? "serviço indisponível");
        return reply is not null && (reply.StartsWith("OK") || reply.StartsWith("ERR")) && !reply.Contains("comando desconhecido") ? reply : null;
    }

    public void Dispose() { heartbeat.Dispose(); helper.Dispose(); }
}
