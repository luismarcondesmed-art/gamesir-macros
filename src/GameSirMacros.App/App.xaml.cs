using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using GameSirMacros.App.Services;
using GameSirMacros.App.ViewModels;
using GameSirMacros.App.Views;
using GameSirMacros.Core.Abstractions;
using GameSirMacros.Core.Engine;
using GameSirMacros.Infrastructure.Drivers;
using GameSirMacros.Infrastructure.Input;
using GameSirMacros.Infrastructure.Logging;
using GameSirMacros.Infrastructure.Nexus;
using GameSirMacros.Infrastructure.Output;
using GameSirMacros.Infrastructure.Persistence;
using GameSirMacros.Infrastructure.Platform;
using GameSirMacros.Infrastructure.Timing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;

namespace GameSirMacros.App;

public partial class App : Application
{
    const string MutexName = @"Local\GameSirMacros.v2";
    const string ShowEventName = @"Local\GameSirMacros.v2.Show";

    IHost? host;
    Mutex? mutex;
    EventWaitHandle? showSignal;
    EventWaitHandle? exitSignal;
    TrayIcon? tray;
    MainWindow? main;
    Microsoft.Extensions.Logging.ILogger? log;
    bool exiting;

    public IServiceProvider Services => host!.Services;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var args = e.Args;
        // Elevated helper (one UAC prompt): configure HidHide and exit. No UI, no single-instance check.
        if (args.Length > 0 && args[0] == HidHideService.AdminArg) { Shutdown(HidHideAdmin.Run(args[1..])); return; }
        if (Installer.IsSetupLaunch(args) || args.Contains(Installer.UninstallArg))
        {
            Wpf.Ui.Appearance.ApplicationAccentColorManager.Apply(Color.FromRgb(0xE5, 0x32, 0x3B), Wpf.Ui.Appearance.ApplicationTheme.Dark);
            var setup = new InstallerWindow(uninstall: args.Contains(Installer.UninstallArg));
            setup.Closed += (_, _) => Shutdown();
            setup.Show();
            return;
        }
        string? shotDir = ArgValue(args, "--screenshots");

        if (shotDir is null && !AcquireSingleInstance()) { Shutdown(); return; }

        // ---- logging first, so everything after this is recorded ----
        var memory = new InMemoryLogSink();
        var serilog = LogSetup.Create(memory);
        Log.Logger = serilog;

        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true, Args = args });
        builder.Logging.ClearProviders();
        builder.Logging.SetMinimumLevel(LogLevel.Debug);
        builder.Logging.AddSerilog(serilog, dispose: false);
        ConfigureServices(builder.Services, memory);
        host = builder.Build();

        log = Services.GetRequiredService<ILoggerFactory>().CreateLogger("App");
        log.LogInformation("==== GameSir Macros {Version} iniciando ==== args: [{Args}]", typeof(App).Assembly.GetName().Version, string.Join(" ", args));
        HookUnhandledExceptions();
        Wpf.Ui.Appearance.ApplicationAccentColorManager.Apply(Color.FromRgb(0xE5, 0x32, 0x3B), Wpf.Ui.Appearance.ApplicationTheme.Dark);

        try
        {
            log.LogInformation("Ambiente:{NL}{Report}", Environment.NewLine, Services.GetRequiredService<DiagnosticsExporter>().EnvironmentReport());
        }
        catch (Exception ex) { log.LogWarning(ex, "Falha ao gerar relatório de ambiente"); }

        var runtime = Services.GetRequiredService<MacroRuntime>();
        if (shotDir is not null) runtime.ReadOnly = true;
        runtime.Start();

        if (shotDir is not null)
        {
            try { await ScreenshotRunner.RunAsync(Services, shotDir); }
            catch (Exception ex) { log.LogError(ex, "Falha nas capturas de tela"); }
            ExitApp();
            return;
        }

        Services.GetRequiredService<CloakController>().OnStartup();
        SessionEnding += (_, _) => { log?.LogInformation("Windows encerrando a sessão"); ReleaseCloak("Windows encerrando a sessão"); };

        main = Services.GetRequiredService<MainWindow>();
        main.HiddenToTray += (_, _) => OnHiddenToTray();
        MainWindow = main;

        tray = new TrayIcon(runtime);
        tray.OpenRequested += ShowMain;
        tray.LogsRequested += () => Services.GetRequiredService<AppServices>().ShowLogs();
        tray.ExitRequested += ExitApp;
        tray.ProfileRequested += i => main.ViewModel.ActiveProfile = i;
        tray.EnabledRequested += on => main.ViewModel.MacrosEnabled = on;

        bool minimized = args.Contains(AutostartService.MinimizedArg) && runtime.Settings.SetupCompleted;
        if (!minimized) main.Show();
        else log.LogInformation("Iniciado minimizado na bandeja");

        if (!runtime.Settings.SetupCompleted)
        {
            main.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Services.GetRequiredService<AppServices>().ShowSetup();
        }
    }

    static string? ArgValue(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    bool AcquireSingleInstance()
    {
        mutex = new Mutex(true, MutexName, out bool created);
        if (!created)
        {
            try { EventWaitHandle.OpenExisting(ShowEventName).Set(); } catch { /* first instance is starting */ }
            return false;
        }
        showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        new Thread(() =>
        {
            while (showSignal.WaitOne())
            {
                if (exiting) return;
                Dispatcher.BeginInvoke(ShowMain);
            }
        }) { IsBackground = true, Name = "SingleInstance" }.Start();
        // The installer/uninstaller asks us to quit cleanly (so the controller is un-hidden first).
        exitSignal = new EventWaitHandle(false, EventResetMode.AutoReset, Installer.ExitEventName);
        new Thread(() =>
        {
            if (exitSignal.WaitOne() && !exiting) { log?.LogInformation("Instalador pediu para fechar o app"); Dispatcher.BeginInvoke(ExitApp); }
        }) { IsBackground = true, Name = "ExitSignal" }.Start();
        return true;
    }

    static void ConfigureServices(IServiceCollection s, InMemoryLogSink memory)
    {
        s.AddSingleton(memory);
        // Core
        s.AddSingleton<PadMixer>();
        s.AddSingleton<IMacroOutput>(sp => sp.GetRequiredService<PadMixer>());
        s.AddSingleton<IPrecisionDelay, HighResolutionDelay>();
        s.AddSingleton<MacroEngine>();
        // Infrastructure
        s.AddSingleton<ISettingsStore, JsonSettingsStore>();
        s.AddSingleton<IKeyTriggerSource, LowLevelKeyboardSource>();
        s.AddSingleton<IPhysicalPad, XInputPhysicalPad>();
        s.AddSingleton<IVirtualPad, ViGEmVirtualPad>();
        s.AddSingleton<DriverManager>();
        s.AddSingleton<HidHideService>();
        s.AddSingleton<DiagnosticsExporter>();
        s.AddSingleton<AutostartService>();
        s.AddSingleton<ShellService>();
        s.AddSingleton<NexusAssets>();
        s.AddSingleton<PaddleSource>();
        s.AddTransient<StatusViewModel>();
        s.AddTransient<StatusWindow>();
        // App
        s.AddSingleton<MacroRuntime>();
        s.AddSingleton<CloakController>();
        s.AddSingleton<AppServices>();
        s.AddSingleton<MainViewModel>();
        s.AddSingleton<MainWindow>();
        s.AddTransient<LogViewModel>();
        s.AddTransient<LogWindow>();
        s.AddTransient<SetupViewModel>();
        s.AddTransient<SetupWindow>();
    }

    void HookUnhandledExceptions()
    {
        DispatcherUnhandledException += (_, e) =>
        {
            log?.LogError(e.Exception, "Erro não tratado na interface");
            e.Handled = true;
            try { Services.GetRequiredService<AppServices>().Toast("Algo deu errado", e.Exception.GetBaseException().Message); } catch { }
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            log?.LogCritical(e.ExceptionObject as Exception, "Erro fatal (terminando: {T})", e.IsTerminating);
            if (e.IsTerminating) ReleaseCloak("erro fatal");
            Log.CloseAndFlush();
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            log?.LogError(e.Exception, "Exceção de tarefa não observada");
            e.SetObserved();
        };
    }

    void ShowMain()
    {
        if (main is null) return;
        main.Show();
        if (main.WindowState == WindowState.Minimized) main.WindowState = WindowState.Normal;
        main.Activate();
        main.Topmost = true; main.Topmost = false;
    }

    bool trayHintShown;
    void OnHiddenToTray()
    {
        log?.LogInformation("Janela fechada; continua na bandeja");
        if (trayHintShown) return;
        trayHintShown = true;
        tray?.Balloon("GameSir Macros continua ativo", "As macros seguem funcionando. Clique no ícone da bandeja para abrir.");
    }

    public void TrayBalloon(string title, string text) => tray?.Balloon(title, text);

    /// <summary>Never leave the physical controller hidden once the app is gone.</summary>
    void ReleaseCloak(string reason)
    {
        try { host?.Services.GetService<CloakController>()?.ReleaseNow(reason); } catch { }
    }

    public void ExitApp()
    {
        if (exiting) return;
        exiting = true;
        log?.LogInformation("Saindo");
        ReleaseCloak("saída do app");
        if (main is not null) { main.AllowClose = true; main.Close(); }
        tray?.Dispose();
        try { host?.Services.GetService<MacroRuntime>()?.Dispose(); } catch (Exception ex) { log?.LogError(ex, "Erro ao encerrar"); }
        host?.Dispose();
        log?.LogInformation("==== Encerrado ====");
        Log.CloseAndFlush();
        showSignal?.Set();
        mutex?.ReleaseMutex();
        Shutdown();
    }
}
