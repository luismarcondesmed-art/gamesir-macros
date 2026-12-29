using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using GameSirMacros.Core.Domain;
using GameSirMacros.Core.Engine;
using GameSirMacros.Infrastructure.Drivers;
using GameSirMacros.Infrastructure.Helper;
using GameSirMacros.Infrastructure.Input;
using GameSirMacros.Infrastructure.Ipc;
using GameSirMacros.Infrastructure.Logging;
using GameSirMacros.Infrastructure.Output;
using GameSirMacros.Infrastructure.Persistence;
using GameSirMacros.Infrastructure.Platform;
using GameSirMacros.Infrastructure.Timing;
using GameSirMacros.Infrastructure.Update;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Extensions.Logging;

namespace GameSirMacros.Agent;

/// <summary>
/// Background agent (GameSirMacros.Agent.exe): tray icon, controller input, macro engine, virtual
/// pad and automatic HidHide. Starts at sign-in (HKCU Run, set by the MSI). No WPF: the window
/// (GameSirMacros.exe) is a separate process started only when the user opens it.
/// </summary>
static class Program
{
    static Microsoft.Extensions.Logging.ILogger log = null!;
    static AgentRuntime? runtime;
    static CloakController? cloak;
    static AgentServer? server;
    static TrayIcon? tray;
    static SynchronizationContext? ui;
    static GameOverlay? overlay;
    static Notifier? notifier;
    static int exiting;

    [STAThread]
    static int Main(string[] args)
    {
        if (args is ["--demo-overlay"]) return DemoOverlay();
        if (args is ["--render-overlay", var folder]) { GameOverlay.RenderSamples(folder); return 0; }
        var started = Stopwatch.StartNew();
        bool readOnly = args.Contains("--readonly");
        using var mutex = new Mutex(true, AgentPipe.AgentMutex, out bool first);
        if (!first)
        {
            // Already running: "open" means show the window.
            if (args.Contains("--open")) OpenWindow(null);
            return 0;
        }

        var memory = new InMemoryLogSink();
        var serilog = LogSetup.Create(memory, "agente");
        Log.Logger = serilog;
        var factory = new SerilogLoggerFactory(serilog);
        loggerFactory = factory;
        log = factory.CreateLogger("Agente");
        log.LogInformation("==== GameSir Macros {Version} (agente) iniciando ==== args: [{Args}]{RO}",
            typeof(Program).Assembly.GetName().Version, string.Join(" ", args), readOnly ? " · somente leitura" : "");
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            log.LogCritical(e.ExceptionObject as Exception, "Erro fatal no agente (terminando: {T})", e.IsTerminating);
            if (!e.IsTerminating) return;
            // dump + last log lines for "Exportar diagnóstico"; the helper service reopens the agent (no "BYE" was sent)
            var dir = CrashReporter.Write(e.ExceptionObject as Exception, memory, "agente");
            if (dir is not null) log.LogCritical("Relatório do erro salvo em {Dir}", dir);
            try { runtime?.SaveNow(); } catch { }
            try { cloak?.ReleaseNow("erro fatal"); } catch { }
            Log.CloseAndFlush();
        };
        // An exception on the tray thread must not take the macros down: log it and keep running.
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => log.LogError(e.Exception, "Erro na bandeja (o app continua)");
        bool recovered = args.Contains("--recovered");
        if (args.Contains("--updated")) log.LogInformation("Reaberto pelo serviço depois da atualização");
        var crashDir = CrashReporter.TakePending();
        if (recovered || crashDir is not null)
            log.LogWarning("Iniciando depois de um fechamento inesperado{By}{Dir}", recovered ? " (reaberto pelo serviço)" : "", crashDir is null ? "" : $"; relatório em {crashDir}");
        TaskScheduler.UnobservedTaskException += (_, e) => { log.LogError(e.Exception, "Exceção de tarefa não observada"); e.SetObserved(); };
        // Macro timing: keep 1 ms timers and full speed even while a game is in front (Windows 11 EcoQoS).
        bool qos = ProcessTuning.ForInput();
        log.LogInformation("Economia de energia do Windows desligada para o agente: {Ok}; prioridade acima do normal", qos);

        if (!readOnly)
        {
            LegacyInstall.StopOldApp(log);
            LegacyInstall.RemoveOldUserInstall(log);
        }

        // ---- composition (no DI container: fewer assemblies, less memory) ----
        var store = new JsonSettingsStore(factory.CreateLogger<JsonSettingsStore>());
        var mixer = new PadMixer();
        var engine = new MacroEngine(mixer, new HighResolutionDelay(), factory.CreateLogger<MacroEngine>());
        var physical = new XInputPhysicalPad(factory.CreateLogger<XInputPhysicalPad>());
        var virtualPad = new ViGEmVirtualPad(factory.CreateLogger<ViGEmVirtualPad>());
        runtime = new AgentRuntime(store, new LowLevelKeyboardSource(factory.CreateLogger<LowLevelKeyboardSource>()), physical, virtualPad,
            mixer, engine, new AutostartService(factory.CreateLogger<AutostartService>()), new ControllerModeWatcher(factory.CreateLogger<ControllerModeWatcher>()),
            factory.CreateLogger<AgentRuntime>(), factory) { ReadOnly = readOnly };
        cloak = new CloakController(new HelperClient(factory.CreateLogger<HelperClient>()), runtime, factory.CreateLogger<CloakController>());
        var drivers = new DriverManager(factory.CreateLogger<DriverManager>());
        var hidHide = new HidHideService(factory.CreateLogger<HidHideService>());
        var exporter = new DiagnosticsExporter(store, drivers, hidHide, physical, virtualPad, factory.CreateLogger<DiagnosticsExporter>());
        server = new AgentServer(runtime, cloak, memory, exporter, factory.CreateLogger<AgentServer>());
        server.ExitRequested += () => ui?.Post(_ => Exit("pedido da janela"), null);
        server.WindowDisconnected += () => Task.Delay(2000).ContinueWith(_ => TrimMemory("depois de fechar a janela"));
        server.Start();

        // ---- tray first, devices right after (the tray appears immediately at sign-in) ----
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        var context = new ApplicationContext();
        WindowsFormsSynchronizationContext.AutoInstall = true;
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        ui = SynchronizationContext.Current;

        tray = new TrayIcon(runtime);
        overlay = new GameOverlay(runtime);
        if (!overlay.HotkeyRegistered) log.LogInformation("Atalho Ctrl+Shift+G ocupado ao iniciar; tentando de novo por 2 minutos");
        overlay.HotkeyRecovered += () => log.LogInformation("Atalho Ctrl+Shift+G do painel registrado");
        runtime.StateChanged += () => ui!.Post(_ => overlay?.PopIfChanged(2.5), null);
        runtime.OverlayLookChanged += () => ui!.Post(_ => overlay?.Preview(3), null);
        runtime.PadRecording += (_, _) => ui!.Post(_ => overlay?.Pop(2.5), null);
        runtime.Engine.ShiftChanged += (_, _) => ui!.Post(_ => overlay?.PopShift(1.5), null);
        tray.OpenRequested += () => OpenWindow(null);
        tray.StatusRequested += () => OpenWindow("status");
        tray.LogsRequested += () => OpenWindow("logs");
        tray.UpdateRequested += () => OpenWindow("update");
        tray.BalloonClicked += () =>
        {
            if (DateTime.Now - crashNoticeAt < TimeSpan.FromSeconds(30)) { crashNoticeAt = default; ExportDiagnostics(exporter); return; }
            OpenWindow(pendingUpdate is null ? null : "update");
        };
        tray.ExitRequested += () => Exit("menu da bandeja");
        tray.SetupRequested += () => OpenWindow("setup");
        notifier = new Notifier(runtime, physical, (t, x) => ui?.Post(_ => tray?.Balloon(t, x), null), factory.CreateLogger<Notifier>());
        runtime.PadRecording += (b, n) => ui?.Post(_ => tray?.Balloon(n < 0 ? $"Gravando em {b}" : n > 0 ? $"Macro de {b} gravada" : "Nada gravado",
            n < 0 ? $"Faça a jogada no controle e aperte {b} de novo para terminar." : n > 0 ? $"{n} passos salvos no perfil atual. Para desfazer, use o menu deste ícone." : $"A macro de {b} não mudou."), null);
        tray.ProfileRequested += i => runtime.SetActiveProfile(i);
        tray.EnabledRequested += on => runtime.SetMacrosEnabled(on);
        runtime.StateChanged += () => ui!.Post(_ => tray?.Refresh(), null);

        cloak.HidLate += () => ui?.Post(_ => tray?.Balloon("Feche e abra o jogo", "Ele já estava aberto antes do app e pode ler o controle sem as correções (RB fantasma)."), null);
        runtime.XboxModeInGame += _ => ui?.Post(_ => overlay?.Pop(6), null);

        runtime.GameChanged += (now, before) => ui?.Post(_ =>
        {
            tray?.Refresh();
            // the panel shows up when a game is recognised (not when leaving one, nor for the app's own window)
            if (now.Active && !now.Testing && !string.Equals(now.Exe, before.Exe, StringComparison.OrdinalIgnoreCase)) overlay?.Pop(2.5);
            else overlay?.RefreshIfVisible();
        }, null);
        Microsoft.Win32.SystemEvents.PowerModeChanged += (_, e) =>
        {
            if (e.Mode == Microsoft.Win32.PowerModes.Suspend) runtime?.OnSuspend();
            else if (e.Mode == Microsoft.Win32.PowerModes.Resume)
            {
                runtime?.OnResume();
                cloak?.ApplyAsync("retorno da suspensão");
            }
        };
        Microsoft.Win32.SystemEvents.SessionEnding += (_, _) =>
        {
            log.LogInformation("Windows encerrando a sessão");
            // Windows may end the process right after this: save pending changes and the log now
            try { runtime.SaveNow(); } catch { }
            cloak.ReleaseNow("Windows encerrando a sessão", clean: true);
        };

        var init = new Thread(() =>
        {
            try
            {
                runtime.Start();
                if (!readOnly) cloak.OnStartup();
                notifier?.AnnounceVersion(typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "");
                var sinceProcess = DateTime.Now - Process.GetCurrentProcess().StartTime;
                log.LogInformation("Agente pronto em {Ms:0} ms (desde o início do processo: {ProcMs:0} ms)", started.Elapsed.TotalMilliseconds, sinceProcess.TotalMilliseconds);
                ui!.Post(_ => tray!.Refresh(), null);
                log.LogInformation("Ambiente:{NL}{Report}", Environment.NewLine, exporter.EnvironmentReport());
                if (args.Contains("--open")) ui!.Post(_ => OpenWindow(null), null);
                if (!runtime.Settings.SetupCompleted && !readOnly) ui!.Post(_ => OpenWindow(null), null);
                if (recovered || crashDir is not null)
                    ui!.Post(_ => { crashNoticeAt = DateTime.Now; tray?.Balloon("GameSir Macros foi reaberto", "Fechou de forma inesperada. Clique para exportar o diagnóstico."); }, null);
                Thread.Sleep(3000);
                TrimMemory("após iniciar");
            }
            catch (Exception ex) { log.LogError(ex, "Falha ao iniciar o agente"); }
        }) { IsBackground = true, Name = "AgentInit", Priority = ThreadPriority.BelowNormal };
        init.Start();

        if (!readOnly) _ = CheckUpdatesLaterAsync(factory);

        Application.Run(context);

        Shutdown();
        GC.KeepAlive(mutex);
        return 0;
    }

    /// <summary>--demo-overlay: the real panel window for ~2 s in each position, with no devices, keys or driver, beside
    /// the installed agent and without saving anything (visual check).</summary>
    static int DemoOverlay()
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        var none = Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance;
        var mixer = new PadMixer();
        using var rt = new AgentRuntime(new JsonSettingsStore(none.CreateLogger<JsonSettingsStore>()), new LowLevelKeyboardSource(none.CreateLogger<LowLevelKeyboardSource>()),
            new XInputPhysicalPad(none.CreateLogger<XInputPhysicalPad>()), new ViGEmVirtualPad(none.CreateLogger<ViGEmVirtualPad>()), mixer,
            new MacroEngine(mixer, new HighResolutionDelay(), none.CreateLogger<MacroEngine>()), new AutostartService(none.CreateLogger<AutostartService>()),
            new ControllerModeWatcher(none.CreateLogger<ControllerModeWatcher>()), none.CreateLogger<AgentRuntime>()) { ReadOnly = true, LatencyHistory = new LatencyHistory(null) };
        using var panel = new GameOverlay(rt);
        rt.Settings.OverlayEnabled = true;
        int step = 0;
        var next = new System.Windows.Forms.Timer { Interval = 2000 };
        void Show()
        {
            if (step >= 6) { Application.ExitThread(); return; }
            rt.Settings.OverlayPosition = (OverlayPosition)(step % 5);
            rt.Settings.OverlayDetailed = step++ == 5;
            panel.Preview(1.4);
        }
        next.Tick += (_, _) => Show();
        Show();
        next.Start();
        Application.Run();
        return 0;
    }

    static UpdateInfo? pendingUpdate;
    /// <summary>The last balloon was the "reopened after a crash" notice: a click exports the diagnostics.</summary>
    static DateTime crashNoticeAt;

    static void ExportDiagnostics(DiagnosticsExporter exporter)
    {
        Task.Run(() =>
        {
            try
            {
                var zip = exporter.Export();
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{zip}\"") { UseShellExecute = false });
            }
            catch (Exception ex) { log.LogError(ex, "Falha ao exportar o diagnóstico"); }
        });
    }
    static ILoggerFactory? loggerFactory;
    /// <summary>Verified installer downloaded in the background, installed when the user quits from the tray.</summary>
    static string? downloadedUpdate;

    /// <summary>One minute after the start and then every 12 hours: the PC may stay on (or sleep) for days, and the check
    /// used to run only once per start.</summary>
    static async Task CheckUpdatesLaterAsync(ILoggerFactory factory)
    {
        var wait = TimeSpan.FromSeconds(60);
        while (true)
        {
            await Task.Delay(wait);
            wait = TimeSpan.FromHours(12);
            try { await CheckUpdateOnceAsync(factory); }
            catch (Exception ex) { log.LogInformation("Verificação de atualização não concluída: {Error}", ex.GetBaseException().Message); }
        }
    }

    static async Task CheckUpdateOnceAsync(ILoggerFactory factory)
    {
        if (runtime is null || !runtime.Settings.CheckUpdatesOnStartup) return;
        var u = await new UpdateService(factory.CreateLogger<UpdateService>()).CheckAsync(runtime.Settings.UpdateFeedUrl, CancellationToken.None);
        if (u is null || u.Version == pendingUpdate?.Version) return; // nothing new since the last notice
        if (runtime.Settings.AutoUpdate)
        {
            try
            {
                downloadedUpdate = await new UpdateService(factory.CreateLogger<UpdateService>()).DownloadAsync(u, null, CancellationToken.None);
                pendingUpdate = u;
                ui?.Post(_ =>
                {
                    tray?.ShowUpdate(u.Version.ToString(3));
                    tray?.Balloon($"GameSir Macros {u.Version.ToString(3)} baixada", "Clique para atualizar agora, ou ela será instalada quando você sair do app pela bandeja.");
                }, null);
                return;
            }
            catch (Exception ex) { log.LogWarning("Download da atualização em segundo plano falhou: {Error}", ex.GetBaseException().Message); }
        }
        pendingUpdate = u;
        ui?.Post(_ =>
        {
            tray?.ShowUpdate(u.Version.ToString(3));
            tray?.Balloon($"GameSir Macros {u.Version.ToString(3)} disponível", "Clique para ver o que mudou e atualizar.");
        }, null);
    }

    /// <summary>Brings the window process forward, starting it if needed.</summary>
    static void OpenWindow(string? page)
    {
        try
        {
            if (server?.Show(page) == true) return;
            if (EventWaitHandle.TryOpenExisting(AgentPipe.UiShowEvent, out var show)) { using (show) show.Set(); return; }
            var exe = Path.Combine(AppContext.BaseDirectory, AgentPipe.UiExe);
            if (!File.Exists(exe)) { log?.LogWarning("Janela não encontrada em {Exe}", exe); return; }
            Process.Start(new ProcessStartInfo(exe, page is null ? "" : "--page " + page) { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory });
            log?.LogInformation("Janela aberta{Page}", page is null ? "" : " na página " + page);
        }
        catch (Exception ex) { log?.LogError(ex, "Falha ao abrir a janela"); }
    }

    static void Exit(string why)
    {
        if (Interlocked.Exchange(ref exiting, 1) == 1) return;
        log.LogInformation("Saindo ({Why})", why);
        server?.NotifyExit();
        // Update on exit: the service installs it with no window or permission prompt (it must be asked before the
        // goodbye below closes the connection); the old route (installer asking for permission) is the fallback.
        bool updateQueued = false, updateOnExit = why == "menu da bandeja" && downloadedUpdate is not null && runtime?.Settings.AutoUpdate == true;
        if (updateOnExit)
            try { updateQueued = cloak?.RequestUpdate(downloadedUpdate!, runtime!.Settings.RestorePointOnUpdate, reopen: false)?.StartsWith("OK") == true; }
            catch (Exception ex) { log.LogWarning("Serviço não aceitou a atualização: {Error}", ex.Message); }
        cloak?.ReleaseNow("saída do agente", clean: true);
        if (updateOnExit && !updateQueued)
        {
            try { new UpdateService(loggerFactory!.CreateLogger<UpdateService>()).StartSilentInstall(downloadedUpdate!, runtime!.Settings.RestorePointOnUpdate); }
            catch (Exception ex) { log.LogWarning("Atualização ao sair não iniciada: {Error}", ex.GetBaseException().Message); }
        }
        Application.ExitThread();
    }

    static void Shutdown()
    {
        // each step on its own: one that fails must not skip the next ones
        Step("ocultação", () => cloak?.ReleaseNow("saída do agente", clean: true));
        Step("bandeja", () => tray?.Dispose());
        Step("painel", () => overlay?.Dispose());
        Step("avisos", () => notifier?.Dispose());
        Step("janela", () => server?.Dispose());
        Step("serviços", () => runtime?.Dispose());
        Step("serviço de ocultação", () => cloak?.Dispose());
        log.LogInformation("==== Agente encerrado ====");
        Log.CloseAndFlush();
    }

    static void Step(string what, Action close)
    {
        try { close(); }
        catch (Exception ex) { log.LogError(ex, "Erro ao encerrar ({What})", what); }
    }

    /// <summary>After start-up or after the window closes: give back pages no longer needed (the agent idles in the tray).</summary>
    static void TrimMemory(string when)
    {
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, true, true);
        GC.WaitForPendingFinalizers();
        // The working set is left alone: paging out the keyboard hook's code would make its first callback
        // slow enough for Windows to skip (or drop) the hook, and the Nexus key would reach the game.
        using var p = Process.GetCurrentProcess();
        log.LogInformation("Memória {When}: {Private:0.0} MB privados · {WS:0.0} MB em uso", when, p.PrivateMemorySize64 / 1048576.0, p.WorkingSet64 / 1048576.0);
    }

}
