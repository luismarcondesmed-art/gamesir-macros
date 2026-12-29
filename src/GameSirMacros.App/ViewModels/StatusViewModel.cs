using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GameSirMacros.App.Services;
using GameSirMacros.Core.Abstractions;
using GameSirMacros.Core.Domain;
using GameSirMacros.Infrastructure.Drivers;
using GameSirMacros.Infrastructure.Input;
using GameSirMacros.Infrastructure.Logging;
using GameSirMacros.Infrastructure.Nexus;
using Microsoft.Extensions.Logging;

namespace GameSirMacros.App.ViewModels;

public enum Health { Neutral, Ok, Warn, Bad }

public sealed partial class StatusRow(string label) : ObservableObject
{
    public string Label { get; } = label;
    [ObservableProperty] string value = "—";
    [ObservableProperty] Health health;
    [ObservableProperty] string? hint;
}

public sealed partial class StatusSection(string title, string icon) : ObservableObject
{
    public string Title { get; } = title;
    public string Icon { get; } = icon;
    public ObservableCollection<StatusRow> Rows { get; } = new();
    [ObservableProperty] Health health;
    [ObservableProperty] string summary = "";

    public StatusRow Row(string label)
    {
        var r = Rows.FirstOrDefault(x => x.Label == label);
        if (r is null) { r = new StatusRow(label); Rows.Add(r); }
        return r;
    }

    public void Set(string label, string value, Health h = Health.Neutral, string? hint = null)
    {
        var r = Row(label);
        if (r.Value != value) r.Value = value;
        if (r.Health != h) r.Health = h;
        if (r.Hint != hint) r.Hint = hint;
    }
}

/// <summary>Detailed, live status of every part of the pipeline (controller → Nexus → app → virtual pad).</summary>
public sealed partial class StatusViewModel : ObservableObject, IDisposable
{
    readonly MacroRuntime runtime;
    readonly AppServices services;
    readonly DriverManager drivers;
    readonly HidHideService hidHide;
    readonly NexusAssets nexus;
    readonly InMemoryLogSink memory;
    readonly ILogger<StatusViewModel> log;
    public InputMonitorViewModel Monitor { get; }
    readonly DispatcherTimer fast, slow;

    // slow-changing facts, refreshed off the UI thread
    ControllerLink link = ControllerLink.None;
    DriverInfo? vigem, hid;
    string? nexusVersion, nexusLocation;
    int hidDevices = -1;
    long pathSent, pathAt;
    double pathRate;

    public StatusViewModel(MacroRuntime runtime, AppServices services, DriverManager drivers, HidHideService hidHide,
        NexusAssets nexus, InMemoryLogSink memory, MainViewModel main, ILogger<StatusViewModel> log)
    {
        this.runtime = runtime; this.services = services; this.drivers = drivers; this.hidHide = hidHide;
        this.nexus = nexus; this.memory = memory; this.log = log;
        Monitor = main.Monitor;

        PathInfo = new("Caminho do controle", "PlugConnected24");
        Controller = new("Controle físico", "XboxController24");
        Virtual = new("Controle virtual", "Games24");
        Back = new("Botões traseiros (Nexus)", "Keyboard24");
        Engine = new("Motor de macros", "Flash24");
        Hide = new("HidHide", "EyeOff24");
        App = new("Aplicativo", "Apps24");
        Latency = new("Saúde · latência nos últimos 7 dias", "HeartPulse24");
        Sections = new[] { PathInfo, Controller, Virtual, Back, Engine, Hide, App, Latency };

        fast = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        fast.Tick += (_, _) => RefreshFast();
        slow = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        slow.Tick += async (_, _) => await RefreshSlowAsync();
        log.LogInformation("Painel de status aberto");
        _ = RefreshSlowAsync();
        RefreshFast();
        fast.Start(); slow.Start();
    }

    public StatusSection PathInfo { get; }
    public StatusSection Controller { get; }
    public StatusSection Virtual { get; }
    public StatusSection Back { get; }
    public StatusSection Engine { get; }
    public StatusSection Hide { get; }
    public StatusSection App { get; }
    public StatusSection Latency { get; }
    public IReadOnlyList<StatusSection> Sections { get; }
    public ObservableCollection<LogEntry> RecentProblems { get; } = new();

    [ObservableProperty] Health overall;
    [ObservableProperty] string overallText = "";
    [ObservableProperty] string overallDetail = "";
    [ObservableProperty] bool isChecking;
    [ObservableProperty] string lastCheck = "";

    async Task RefreshSlowAsync()
    {
        if (IsChecking) return;
        IsChecking = true;
        try
        {
            await Task.Run(() =>
            {
                try { link = ControllerProbe.Read(); } catch (Exception ex) { log.LogDebug(ex, "Probe falhou"); }
                vigem = drivers.GetStatus(DriverKind.ViGEmBus, quiet: true);
                hid = drivers.GetStatus(DriverKind.HidHide, quiet: true);
                nexusVersion = nexus.NexusVersion;
                nexusLocation = nexus.InstallLocation;
                try
                {
                    hidDevices = hidHide.CountGamepads();
                }
                catch { hidDevices = -1; }
            });
            LastCheck = DateTime.Now.ToString("HH:mm:ss");
        }
        catch (Exception ex) { log.LogWarning(ex, "Falha ao atualizar status"); }
        finally { IsChecking = false; }
        RefreshFast();
    }

    static string Ago(DateTime? t)
    {
        if (t is not DateTime v) return "nenhum sinal nesta sessão";
        var s = (DateTime.Now - v).TotalSeconds;
        return s < 1 ? "agora" : s < 60 ? $"há {s:0} s" : s < 3600 ? $"há {s / 60:0} min" : v.ToString("HH:mm");
    }

    void RefreshFast()
    {
        // ---- physical ----
        var p = runtime.Physical;
        var st = p.Stats;
        Controller.Set("Modelo", (nexus.Resolve().ProductType == "G7Pro" ? "GameSir G7 Pro" : nexus.Resolve().ProductType) + " (Xbox)");
        Controller.Set("Estado", p.IsConnected ? "Conectado" : "Desconectado", p.IsConnected ? Health.Ok : Health.Bad,
            p.IsConnected ? null : "Ligue o controle no cabo ou no receptor 2.4 GHz.");
        Controller.Set("Conexão", link.Connection, link.DeviceNodes > 0 ? Health.Ok : Health.Neutral);
        Controller.Set("Protocolo", link.Mode);
        Controller.Set("IDs USB", link.ProductIds.Count == 0 ? "—" : "VID 3537 · PID " + string.Join(", ", link.ProductIds));
        Controller.Set("Slot XInput", p.Slot is int s ? $"#{s + 1}" : "—");
        var snap = runtime.Snap;
        Controller.Set("Bateria", snap.BatteryPercent is int pct ? $"{pct}%" + (p.Battery is { } lvl ? $" ({lvl})" : "") : p.Battery ?? "—",
            p.Battery is "Vazia" or "Baixa" || snap.BatteryPercent < 20 ? Health.Warn : Health.Neutral);
        Controller.Set("Vibração", snap.HapticsApi is null ? snap.HapticsText : snap.HapticsText, snap.HapticsApi is null ? (p.IsConnected ? Health.Warn : Health.Neutral) : Health.Ok,
            "API do Windows que leva a vibração do jogo ao controle. GameInput e Windows.Gaming.Input acionam também os motores dos gatilhos; XInput só os dois dos grips.");
        Controller.Set("Jogo em primeiro plano", !runtime.AgentConnected ? "—" : snap.GameActive ? $"{snap.GameName} ({snap.GameReason})" : runtime.Settings.GameDetection.OnlyInGames ? "nenhum · macros em espera" : "nenhum · detecção desligada",
            snap.GameActive ? Health.Ok : Health.Neutral, snap.CandidateExe is null ? null : "Último app: " + snap.CandidateExe + " · " + snap.CandidateVerdict);
        bool resting = runtime.AgentConnected && snap.PollPeriodMs > 4;
        Controller.Set("Leitura", p.IsConnected ? $"{st.PollHz:0} Hz" + (resting ? " · economia (parado, fora de jogo)" : "") : "—",
            p.IsConnected && st.PollHz < 150 && !resting ? Health.Warn : Health.Neutral,
            "Frequência com que o app lê o controle: 250 Hz, ou até 1000 Hz com a leitura rápida. Em jogo nunca fica abaixo de 250 Hz; fora de jogo, parado, economiza.");
        Controller.Set("Leitura na chegada", !p.IsConnected ? "—" : st.ReportsPerSecond > 0 ? $"{st.OnArrivalPercent:0}% das mudanças · o controle envia {st.ReportsPerSecond:0}/s" : "só em jogo", Health.Neutral,
            "Em jogo, o app lê o controle no instante em que ele envia, sem esperar a próxima leitura. O número por segundo é o que o próprio controle entrega: é o limite dele, não do app.");
        Controller.Set("Relatórios do controle", p.IsConnected ? $"{st.ChangesPerSecond:0}/s agora · pico {st.PeakChangesPerSecond:0}/s" : "—", Health.Neutral,
            "Quantas leituras novas o controle entrega por segundo. Mexa um analógico sem parar para ver a taxa real dele (pico).");
        if (!runtime.Settings.FixGhostRbOnDpadDown)
            Controller.Set("RB fantasma", "correção desligada");
        else
        {
            Controller.Set("RB fantasma", !runtime.AgentConnected ? "—" : $"{snap.GhostSuppressed:N0} filtrados · {snap.GhostRecovered:N0} toques de RB recuperados",
                Health.Neutral, "RB que o defeito do direcional ↓ gera sozinho e o app esconde. Toques recuperados: RB rápidos que antes podiam se perder.");
            Controller.Set("Janela do RB", !runtime.AgentConnected ? "—"
                : $"espera {snap.GhostWindowMs} ms" + (snap.GhostSuppressed > 0 ? $" · medido: RB até {snap.GhostLeadMaxMs} ms antes do ↓" : "")
                + (runtime.Settings.GhostRbStrict ? " · modo estrito" : ""),
                runtime.Settings.GhostRbStrict ? Health.Warn : Health.Neutral,
                runtime.Settings.GhostRbStrict ? "Modo estrito: o RB fica bloqueado enquanto o ↓ estiver apertado e por 150 ms depois." : "Tempo máximo que um RB apertado sozinho espera para ver se o ↓ vem junto.");
        }
        Controller.Health = p.IsConnected ? Health.Ok : Health.Bad;
        Controller.Summary = p.IsConnected ? link.Connection : "Desconectado";

        // ---- virtual ----
        var v = runtime.Virtual;
        bool vOk = v.Status == VirtualPadStatus.Connected;
        bool off = runtime.ControllerMode == "Off";
        bool aside = !vOk && (off || runtime.ControllerMode == "Xbox") && runtime.Settings.StepAsideInXboxMode;
        Virtual.Set("Driver ViGEmBus", vigem is null ? "verificando…" : vigem.Installed ? $"{vigem.Version ?? "instalado"}{(vigem.Running ? "" : " (parado)")}" : "não instalado",
            vigem is null ? Health.Neutral : vigem.Installed && vigem.Running ? Health.Ok : Health.Bad);
        Virtual.Set("Estado", v.Status switch
        {
            VirtualPadStatus.Connected => "Ativo (Xbox 360)",
            VirtualPadStatus.NotInstalled => "Driver ausente",
            VirtualPadStatus.Connecting => "Conectando…",
            VirtualPadStatus.Error => "Erro",
            _ => aside ? off ? "Em espera · volta quando o controle ligar" : "Desligado de propósito (controle no modo Xbox)" : "Desligado",
        }, vOk ? Health.Ok : aside ? Health.Neutral : Health.Bad);
        Virtual.Set("Slot XInput", runtime.VirtualSlot is int u ? $"#{u + 1}" : "—");
        Virtual.Set("Relatórios enviados", v.ReportsSent.ToString("N0"));
        Virtual.Set("Envio ao driver", v.ReportsSent == 0 ? "—" : $"média {v.AvgSubmitMicros:0} µs · pior {v.MaxSubmitMicros / 1000:0.0} ms",
            v.AvgSubmitMicros > 2000 ? Health.Warn : Health.Neutral);
        Virtual.Set("Vibração repassada", runtime.Settings.Haptics.Enabled ? $"Sim · {runtime.Settings.Haptics.Intensity}% · gatilhos {runtime.Settings.Haptics.TriggerMode}" : "Não");
        Virtual.Set("Último erro", string.IsNullOrEmpty(v.LastError) ? "nenhum" : v.LastError!, string.IsNullOrEmpty(v.LastError) ? Health.Neutral : Health.Bad);
        Virtual.Health = vOk ? Health.Ok : aside ? Health.Neutral : Health.Bad;
        Virtual.Summary = vOk ? "Ativo" : aside ? off ? "Em espera" : "Modo Xbox" : "Inativo";

        // ---- the path, in the order a press travels it (5.0-a) ----
        var pathMode = runtime.ControllerMode;
        long sent = v.ReportsSent, tickNow = Environment.TickCount64;
        if (sent < pathSent || tickNow - pathAt >= 1000)
        {
            pathRate = pathAt == 0 || sent < pathSent ? 0 : (sent - pathSent) * 1000.0 / (tickNow - pathAt);
            pathSent = sent; pathAt = tickNow;
        }
        bool hidden = services.Cloak.LastReply?.StartsWith("OK on") == true;
        PathInfo.Set("1. Modo", pathMode switch { "Pc" => "PC", "Xbox" => "Xbox · o app não lê o controle", "Off" => "controle desligado · receptor pronto", _ => "controle desligado ou desconectado" },
            pathMode == "Pc" ? Health.Ok : pathMode == "Xbox" ? Health.Bad : Health.Neutral);
        PathInfo.Set("2. App lê o controle", p.IsConnected ? $"sim · {st.PollHz:0} leituras/s" : "não", p.IsConnected ? Health.Ok : pathMode is "None" or "Off" ? Health.Neutral : Health.Bad);
        PathInfo.Set("3. Controle físico escondido", hidden ? "sim" : "não", hidden ? Health.Ok : Health.Neutral,
            "Escondido, o jogo vê só o controle virtual e não recebe cada botão duas vezes.");
        PathInfo.Set("4. Enviado ao jogo", vOk ? $"{pathRate:0} estados/s" : aside && !off ? "nada · o jogo lê o controle direto" : "nada", vOk ? Health.Ok : aside ? Health.Neutral : Health.Bad,
            "Só há envio quando algo muda: com o controle parado, 0 é normal.");
        PathInfo.Health = pathMode == "Xbox" ? Health.Bad : p.IsConnected && vOk ? Health.Ok : Health.Neutral;
        PathInfo.Summary = pathMode == "Xbox" ? "App fora do caminho" : p.IsConnected && vOk ? "Completo" : "Sem controle";

        // ---- back buttons (Nexus key mapping) ----
        var keys = runtime.Keys;
        int seen = 0;
        foreach (var b in BackButtons.Paddles)
        {
            int vk = runtime.Settings.Triggers[b];
            var last = vk == 0 ? null : keys.LastSeen(vk);
            if (last is not null) seen++;
            var binding = runtime.Settings.Active[b];
            string macro = binding.Enabled ? $"\"{binding.Macro.Name}\"" : "desligado";
            Back.Set(b.ToString(), $"{Names.Key(vk)}  ·  {Ago(last)}  ·  {macro}",
                vk == 0 ? Health.Bad : last is not null ? Health.Ok : Health.Neutral,
                vk == 0 ? "Sem tecla definida: refaça o passo de mapeamento no assistente." : "Tecla enviada pelo GameSir Nexus quando o botão é apertado.");
        }
        Back.Set("Último sinal", runtime.LastBackSignal ?? "aguardando · aperte L4, L5, R4 ou R5", runtime.LastBackSignal is null ? Health.Neutral : Health.Ok,
            "Mostra por onde o último botão traseiro chegou: tecla do Nexus.");
        var lk = keys.LastKey;
        Back.Set("Última tecla (qualquer)", lk is null ? "nenhuma" : $"{Names.Key(lk.VirtualKey)} (0x{lk.VirtualKey:X2}) · {(lk.Injected ? "por software" : "teclado/HID")} · {Ago(lk.Time)}", Health.Neutral,
            "Qualquer tecla que o Windows entregou. Se o Nexus usa outra tecla, ela aparece aqui.");
        var sh = runtime.ShareStatus;
        Back.Set("Botão Share", string.IsNullOrEmpty(sh) ? "—" : sh, sh.StartsWith("com macro") ? Health.Ok : Health.Neutral,
            "No modo PC o Share envia o atalho de captura de tela do Windows (PrintScreen) pelo teclado do controle. Com macro no Share o app segura esse atalho e roda a macro; sem macro a captura continua normal. Enquanto o Share tiver macro, a tecla PrintScreen do teclado também aciona essa macro.");
        if (runtime.AgentConnected)
        {
            Back.Set("Teclado do controle", snap.ControllerKeys < 0 ? "leitura direta indisponível" : $"{snap.ControllerKeys:N0} teclas lidas direto do controle"
                + (snap.HookMisses > 0 ? $" · {snap.HookMisses:N0} recuperadas (o gancho perdeu)" : ""),
                snap.ControllerKeys < 0 ? Health.Warn : Health.Neutral,
                "O app também lê o teclado do próprio controle (Raw Input). Se o gancho de teclado perder uma pá, a macro é acionada por essa leitura.");
            Back.Set("Pás fora de jogo", snap.PassedOutsideGame == 0 ? "nenhuma" : $"{snap.PassedOutsideGame:N0} · última: {snap.LastPassedOutside}",
                snap.PassedOutsideGame == 0 ? Health.Neutral : Health.Warn,
                "Pás apertadas sem jogo detectado em primeiro plano vão para o Windows como teclas. Se aconteceu dentro de um jogo, marque esse jogo como \"Sempre é jogo\".");
            if (snap.UnknownControllerKeys.Count > 0)
                Back.Set("Teclas desconhecidas", string.Join(", ", snap.UnknownControllerKeys), Health.Bad,
                    "O controle enviou teclas que nenhuma pá usa: as teclas das pás mudaram no Nexus. Refaça a detecção das pás no assistente.");
        }
        var mode = runtime.ControllerMode;
        Back.Set("Modo do controle", mode switch { "Pc" => "PC · pás chegam pelas teclas do Nexus", "Xbox" => runtime.Settings.StepAsideInXboxMode ? "Xbox · app fora do caminho (controle virtual desligado)" : "Xbox · as pás não chegam ao app", "Off" => "controle desligado · receptor pronto", _ => "nenhum GameSir conectado" },
            mode == "Xbox" ? Health.Bad : mode == "Pc" ? Health.Ok : Health.Neutral,
            "O controle entra no modo Xbox quando o GameSir Nexus é aberto. Nesse modo só o Nexus lê as pás. Feche o Nexus e desconecte/reconecte o controle para voltar ao modo PC.");
        Back.Set("Gancho de teclado", keys.IsRunning ? $"ativo · {keys.EventsSeen:N0} teclas vistas" : "parado", keys.IsRunning ? Health.Ok : Health.Bad);
        if (runtime.LastBackSignal is not null && seen == 0) seen = 1;
        Back.Health = !keys.IsRunning ? Health.Bad : seen > 0 ? Health.Ok : Health.Neutral;
        Back.Summary = seen == 0 ? "Aguardando o 1º aperto" : $"{seen}/4 confirmados";

        // ---- engine ----
        var e = runtime.Engine;
        var runs = e.ActiveRuns();
        Engine.Set("Macros", e.Enabled ? "Ativadas" : "Desativadas", e.Enabled ? Health.Ok : Health.Warn);
        Engine.Set("Perfil ativo", runtime.Settings.Active.Name);
        Engine.Set("Em execução", runs.Count == 0 ? "nenhuma" : string.Join("\n", runs.Select(r => $"{r.Who}: \"{r.Macro}\" · passo {r.Step}/{r.StepCount} · ciclo {r.Loops + 1} · {r.ElapsedMs} ms")),
            runs.Count > 0 ? Health.Ok : Health.Neutral);
        Engine.Set("Disparos / execuções", $"{e.TriggerCount:N0} / {e.RunsStarted:N0}");
        Engine.Set("Última execução", e.LastRun ?? "—");
        Engine.Health = e.Enabled ? Health.Ok : Health.Warn;
        Engine.Summary = runs.Count > 0 ? $"{runs.Count} rodando" : e.Enabled ? "Pronto" : "Desligado";

        // ---- latency per game session (5.0-b) ----
        var sessions = runtime.LatencySessions;
        var labels = sessions.Select(s => $"{s.Start:dd/MM HH:mm} · {s.Game}").ToList();
        foreach (var old in Latency.Rows.Where(r => !labels.Contains(r.Label)).ToList()) Latency.Rows.Remove(old);
        if (sessions.Count == 0) Latency.Set("Sem sessões", "jogue por mais de 30 s com o controle no modo PC");
        for (int i = 0; i < sessions.Count; i++)
        {
            var ls = sessions[i];
            Latency.Set(labels[i], $"{Math.Max(1, (int)ls.Duration.TotalMinutes)} min · p99 {ls.TypicalP99Ms:0.00} ms · pico {ls.MaxMs:0.0} ms · maior intervalo de leitura {ls.PollMaxMs:0.0} ms",
                ls.MeetsTarget ? Health.Ok : Health.Warn,
                "p99: 99% dos comandos chegam ao jogo em menos que isso (medido da leitura do controle até o envio). Meta da 5.0: p99 abaixo de 0,5 ms, picos abaixo de 5 ms e nenhum intervalo de leitura acima de 12 ms.");
        }
        Latency.Health = sessions.Count == 0 ? Health.Neutral : sessions[0].MeetsTarget ? Health.Ok : Health.Warn;
        Latency.Summary = sessions.Count == 0 ? "Sem dados" : $"{sessions.Count(s => s.MeetsTarget)} de {sessions.Count} na meta";

        // ---- HidHide ----
        Hide.Set("Driver", hid is null ? "verificando…" : hid.Installed ? $"{hid.Version ?? "instalado"}{(hid.Running ? "" : " (parado)")}" : "não instalado",
            hid is null ? Health.Neutral : hid.Installed ? Health.Ok : Health.Warn,
            "Opcional: esconde o controle físico dos jogos para não haver comando duplicado.");
        Hide.Set("Ferramenta (CLI)", hidHide.CliPath is null ? "não encontrada" : System.IO.Path.GetFileName(hidHide.CliPath), hidHide.CliPath is null ? Health.Warn : Health.Ok);
        Hide.Set("Gamepads GameSir (HID)", hidDevices < 0 ? "—" : hidDevices.ToString());
        var cloak = services.Cloak;
        Hide.Set("Serviço auxiliar", GameSirMacros.Infrastructure.Helper.HelperClient.ServiceState, cloak.ServiceAvailable ? Health.Ok : Health.Warn);
        Hide.Set("Ocultação automática", cloak.Describe(), cloak.LastReply?.StartsWith("OK on") == true ? Health.Ok : Health.Neutral);
        Hide.Health = hid?.Installed == true ? Health.Ok : Health.Warn;
        Hide.Summary = hid?.Installed == true ? "Instalado" : "Não instalado";

        // ---- app ----
        var proc = Process.GetCurrentProcess();
        var up = DateTime.Now - runtime.StartedAt;
        App.Set("Versão", "v" + typeof(StatusViewModel).Assembly.GetName().Version?.ToString(3));
        App.Set("Em execução há", up.TotalHours >= 1 ? $"{(int)up.TotalHours} h {up.Minutes} min" : $"{up.Minutes} min {up.Seconds} s");
        App.Set("Memória", $"janela {proc.PrivateMemorySize64 / 1048576.0:0} MB · agente {runtime.AgentPrivateBytes / 1048576.0:0} MB (privados)");
        App.Set("Agente em segundo plano", runtime.AgentConnected ? $"conectado · v{runtime.AgentVersion}" : "não conectado", runtime.AgentConnected ? Health.Ok : Health.Bad);
        App.Set("Logs", "Debug · " + LogSetup.Folder);
        App.Set("GameSir Nexus", nexusLocation is null ? "não instalado" : $"v{nexusVersion}", nexusLocation is null ? Health.Warn : Health.Ok,
            "O Nexus envia as teclas dos botões traseiros e fornece a imagem do controle.");
        App.Set("Imagem do controle", "desenho do app (vetorial, frente e trás)");
        App.Health = Health.Ok;
        App.Summary = "v" + typeof(StatusViewModel).Assembly.GetName().Version?.ToString(3);

        // ---- problems ----
        var problems = memory.Snapshot().Where(l => l.Level >= LogLevelKind.Warning).TakeLast(12).Reverse().ToList();
        if (problems.Count != RecentProblems.Count || (problems.Count > 0 && problems[0] != RecentProblems[0]))
        {
            RecentProblems.Clear();
            foreach (var l in problems) RecentProblems.Add(l);
        }

        // ---- overall ----
        if (runtime.ControllerMode == "Xbox") { Overall = Health.Warn; OverallText = "Controle no modo Xbox"; OverallDetail = "O jogo lê o controle direto, sem macros nem pás. Feche o Nexus e reconecte o controle."; }
        else if (off) { Overall = Health.Neutral; OverallText = "Controle desligado"; OverallDetail = "O receptor está pronto. Ligue o G7 Pro e tudo volta sozinho."; }
        else if (!p.IsConnected) { Overall = Health.Bad; OverallText = "Controle desconectado"; OverallDetail = "Conecte o G7 Pro pelo cabo ou receptor."; }
        else if (!vOk) { Overall = Health.Bad; OverallText = "Controle virtual inativo"; OverallDetail = "Instale ou reconecte o ViGEmBus."; }
        else if (!keys.IsRunning) { Overall = Health.Bad; OverallText = "Botões traseiros sem leitura"; OverallDetail = "Reinicie o app."; }
        else if (!e.Enabled) { Overall = Health.Warn; OverallText = "Macros desativadas"; OverallDetail = "Ative no topo da janela principal."; }
        else { Overall = Health.Ok; OverallText = "Tudo funcionando"; OverallDetail = seen == 0 ? "Aperte um botão traseiro para confirmar o mapeamento do Nexus." : "Controle → Nexus → app → controle virtual ativos."; }
    }

    [RelayCommand] async Task Recheck() { log.LogInformation("Status: verificação manual"); await RefreshSlowAsync(); }
    [RelayCommand] void Reconnect() { runtime.ConnectVirtual(); RefreshFast(); }
    [RelayCommand] void OpenSetup() => services.ShowSetup();
    [RelayCommand] void OpenLogs() => services.ShowLogs();
    [RelayCommand] void Export() => services.ExportDiagnostics();

    [RelayCommand]
    void CopyReport()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"GameSir Macros — status {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"Geral: {OverallText} — {OverallDetail}");
        foreach (var s in Sections)
        {
            sb.AppendLine().AppendLine($"[{s.Title}]");
            foreach (var r in s.Rows) sb.AppendLine($"  {r.Label}: {r.Value.Replace("\n", " | ")}");
        }
        if (RecentProblems.Count > 0)
        {
            sb.AppendLine().AppendLine("[Avisos e erros recentes]");
            foreach (var l in RecentProblems) sb.AppendLine("  " + l);
        }
        try { Clipboard.SetText(sb.ToString()); services.Toast("Relatório copiado", "Cole onde quiser (Ctrl+V)."); }
        catch (Exception ex) { log.LogWarning(ex, "Falha ao copiar relatório"); }
    }

    public void Dispose()
    {
        fast.Stop(); slow.Stop();
        log.LogInformation("Painel de status fechado");
    }
}
