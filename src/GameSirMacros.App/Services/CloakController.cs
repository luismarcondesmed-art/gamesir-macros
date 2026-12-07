using System;
using System.Threading;
using System.Threading.Tasks;
using GameSirMacros.Infrastructure.Drivers;
using Microsoft.Extensions.Logging;

namespace GameSirMacros.App.Services;

/// <summary>
/// Keeps the physical controller hidden from games only while the app is active: cloak on while
/// running with macros enabled; off when macros are paused, on exit, crash or Windows logoff, and
/// on the next start if a previous session died with it on. Every change is logged.
/// </summary>
public sealed class CloakController
{
    readonly HidHideService hid;
    readonly MacroRuntime runtime;
    readonly ILogger<CloakController> log;
    readonly object gate = new();
    bool shuttingDown;
    bool? tasks;

    public CloakController(HidHideService hid, MacroRuntime runtime, ILogger<CloakController> log)
    {
        this.hid = hid; this.runtime = runtime; this.log = log;
        runtime.MacrosEnabledChanged += on => ApplyAsync(on ? "macros ativadas" : "macros pausadas");
    }

    bool Enabled => !runtime.ReadOnly;

    /// <summary>Whether automatic hiding is configured (user chose it and the tasks exist).</summary>
    public bool Configured => runtime.Settings.HidePhysicalWhileActive && (tasks ?? false);
    public bool TasksInstalled => tasks ?? false;
    public bool IsOn => runtime.Settings.CloakOnByApp;

    public string Describe() =>
        !runtime.Settings.HidePhysicalWhileActive ? "desligada (controle físico visível)"
        : tasks == false ? "escolhida, mas falta configurar (clique em Ocultar de novo)"
        : IsOn ? "ativa: jogos veem só o controle virtual" : "pausada: controle físico visível";

    /// <summary>Called once after the runtime started.</summary>
    public void OnStartup()
    {
        if (!Enabled) return;
        Task.Run(() =>
        {
            tasks = hid.CloakTasksInstalled;
            log.LogInformation("Ocultação automática: escolhida={Chosen}, tarefas={Tasks}, estado anterior={Prev}",
                runtime.Settings.HidePhysicalWhileActive, tasks, runtime.Settings.CloakOnByApp ? "ligada" : "desligada");
            if (runtime.Settings.CloakOnByApp && !Desired)
                log.LogWarning("A sessão anterior deixou o controle oculto; mostrando de novo");
            Apply("início do app", force: runtime.Settings.CloakOnByApp || Desired);
        });
    }

    bool Desired => runtime.Settings.HidePhysicalWhileActive && runtime.Settings.MacrosEnabled && !shuttingDown;

    public void ApplyAsync(string reason) { if (Enabled) Task.Run(() => Apply(reason)); }

    void Apply(string reason, bool force = false)
    {
        lock (gate)
        {
            bool want = Desired, current = runtime.Settings.CloakOnByApp;
            if (want == current && !force) return;
            if (!want && !current) return; // nothing of ours to undo
            if (want && tasks == false) { log.LogWarning("Ocultação automática indisponível: tarefas não registradas (clique em Ocultar de novo)"); return; }
            if (hid.SetCloak(want, reason)) Persist(want);
        }
    }

    void Persist(bool on)
    {
        runtime.Settings.CloakOnByApp = on;
        runtime.SaveNow();
    }

    /// <summary>Exit/crash/logoff: synchronous, bounded, never throws.</summary>
    public void ReleaseNow(string reason)
    {
        try
        {
            shuttingDown = true;
            if (!Enabled || !runtime.Settings.CloakOnByApp) return;
            bool locked = Monitor.TryEnter(gate, 3000);
            try
            {
                if (hid.SetCloak(false, reason)) Persist(false);
                else log.LogWarning("Controle pode continuar oculto; será mostrado no próximo início do app");
            }
            finally { if (locked) Monitor.Exit(gate); }
        }
        catch (Exception ex) { log.LogError(ex, "Falha ao desligar a ocultação ({Reason})", reason); }
    }

    /// <summary>User chose "Ocultar": one UAC prompt configures HidHide and the prompt-free tasks.</summary>
    public async Task<bool> HideAsync()
    {
        var ok = await hid.HideAsync(CancellationToken.None);
        if (!ok) return false;
        tasks = await Task.Run(() => hid.CloakTasksInstalled);
        runtime.Settings.HidePhysicalWhileActive = true;
        Persist(true); // the elevated step turned cloaking on
        log.LogInformation("Ocultação automática configurada (tarefas: {Tasks})", tasks);
        if (!runtime.Settings.MacrosEnabled) ApplyAsync("macros pausadas");
        return true;
    }

    public async Task<bool> UnhideAsync()
    {
        var ok = await hid.UnhideAsync(CancellationToken.None);
        if (ok)
        {
            runtime.Settings.HidePhysicalWhileActive = false;
            Persist(false);
            log.LogInformation("Ocultação automática desligada pelo usuário");
        }
        return ok;
    }
}
