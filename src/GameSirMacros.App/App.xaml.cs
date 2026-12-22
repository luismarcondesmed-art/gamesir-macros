using System;
using System.Diagnostics;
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
using GameSirMacros.Core.Domain;
using Microsoft.Win32;
using GameSirMacros.Infrastructure.Drivers;
using GameSirMacros.Infrastructure.Ipc;
using GameSirMacros.Infrastructure.Logging;
using GameSirMacros.Infrastructure.Nexus;
using GameSirMacros.Infrastructure.Persistence;
using GameSirMacros.Infrastructure.Platform;
using GameSirMacros.Infrastructure.Update;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Extensions.Logging;

namespace GameSirMacros.App;

/// <summary>
/// The window process (GameSirMacros.exe). Started on demand; the controller, macros and tray live
/// in the background agent, which this process starts if needed and talks to over a pipe.
/// Closing the window ends this process.
/// </summary>
public partial class App : Application
{
    ServiceProvider? services;
    Mutex? mutex;
    EventWaitHandle? showSignal;
    MainWindow? main;
    Microsoft.Extensions.Logging.ILogger? log;
    bool exiting;

    public IServiceProvider Services => services!;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var args = e.Args;
        string? shotDir = ArgValue(args, "--screenshots");
        string? page = ArgValue(args, "--page");

        if (shotDir is null && !AcquireSingleInstance(page)) { Shutdown(); return; }

        // ---- logging first, so everything after this is recorded ----
        var memory = new InMemoryLogSink();
        var serilog = LogSetup.Create(memory, "janela");
        Log.Logger = serilog;
        // Closed when the process really ends: background threads (pipe, timers) may still log during shutdown.
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Log.CloseAndFlush();
        var sc = new ServiceCollection();
        sc.AddLogging(b => b.ClearProviders().SetMinimumLevel(LogLevel.Debug).AddProvider(new SerilogLoggerProvider(serilog)));
        ConfigureServices(sc, memory);
        services = sc.BuildServiceProvider();

        log = Services.GetRequiredService<ILoggerFactory>().CreateLogger("App");
        log.LogInformation("==== GameSir Macros {Version} (janela) iniciando ==== args: [{Args}]", typeof(App).Assembly.GetName().Version, string.Join(" ", args));
        HookUnhandledExceptions();
        var startSettings = Services.GetRequiredService<MacroRuntime>().Settings;
        ThemeService.Apply(startSettings.Theme, startSettings.UseSystemAccent);
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category == UserPreferenceCategory.General && (startSettings.Theme == AppTheme.System || startSettings.UseSystemAccent))
                Dispatcher.BeginInvoke(() => { var s = Services.GetRequiredService<MacroRuntime>().Settings; ThemeService.Apply(s.Theme, s.UseSystemAccent); });
        };

        var runtime = Services.GetRequiredService<MacroRuntime>();
        if (shotDir is not null) runtime.ReadOnly = true;
        runtime.ShowRequested += p => Dispatcher.BeginInvoke(() => ShowMain(p));
        runtime.ExitRequested += () => Dispatcher.BeginInvoke(() => ExitWindow("agente encerrado"));
        runtime.Start();

        if (shotDir is not null)
        {
            try { await ScreenshotRunner.RunAsync(Services, shotDir); }
            catch (Exception ex) { log.LogError(ex, "Falha nas capturas de tela"); }
            ExitWindow("capturas concluídas");
            return;
        }

        main = Services.GetRequiredService<MainWindow>();
        main.ClosedToBackground += (_, _) => ExitWindow("janela fechada; macros seguem no agente");
        MainWindow = main;
        main.ContentRendered += (_, _) =>
        {
            log.LogInformation("Primeiro quadro {Ms:0} ms após o início do processo", (DateTime.Now - Process.GetCurrentProcess().StartTime).TotalMilliseconds);
        };
        main.Show();

        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        log.LogInformation("Janela interativa {Ms:0} ms após o início do processo", (DateTime.Now - Process.GetCurrentProcess().StartTime).TotalMilliseconds);

        if (!runtime.Settings.SetupCompleted)
            Services.GetRequiredService<AppServices>().ShowSetup();
        else if (page is not null)
            ShowMain(page);
    }

    static string? ArgValue(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    /// <summary>One event per page, so a second start (taskbar list, tray) can also tell the open window what to show.</summary>
    bool AcquireSingleInstance(string? page)
    {
        static string EventName(string? p) => p is null ? AgentPipe.UiShowEvent : AgentPipe.UiShowEvent + "." + p;
        mutex = new Mutex(true, AgentPipe.UiMutex, out bool created);
        if (!created)
        {
            try { using var ev = EventWaitHandle.OpenExisting(EventName(Array.IndexOf(TaskbarIntegration.Pages, page) >= 0 ? page : null)); ev.Set(); } catch { /* first instance is starting */ }
            return false;
        }
        showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, AgentPipe.UiShowEvent);
        var waits = new WaitHandle[] { showSignal }.Concat(TaskbarIntegration.Pages.Select(p => new EventWaitHandle(false, EventResetMode.AutoReset, EventName(p)))).ToArray();
        new Thread(() =>
        {
            while (true)
            {
                int i = WaitHandle.WaitAny(waits);
                if (exiting) return;
                Dispatcher.BeginInvoke(() => ShowMain(i == 0 ? null : TaskbarIntegration.Pages[i - 1]));
            }
        }) { IsBackground = true, Name = "SingleInstance" }.Start();
        return true;
    }

    static void ConfigureServices(IServiceCollection s, InMemoryLogSink memory)
    {
        s.AddSingleton(memory);
        s.AddSingleton<ISettingsStore, JsonSettingsStore>();
        s.AddSingleton<MacroRuntime>();
        s.AddSingleton<DriverManager>();
        s.AddSingleton<HidHideService>();
        s.AddSingleton<ShellService>();
        s.AddSingleton<NexusAssets>();
        s.AddSingleton<UpdateService>();
        s.AddSingleton<Uninstaller>();
        s.AddTransient<StatusViewModel>();
        s.AddTransient<StatusWindow>();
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
            Log.CloseAndFlush();
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            log?.LogError(e.Exception, "Exceção de tarefa não observada");
            e.SetObserved();
        };
    }

    void ShowMain(string? page)
    {
        if (main is null) return;
        main.Show();
        if (main.WindowState == WindowState.Minimized) main.WindowState = WindowState.Normal;
        main.Activate();
        main.Topmost = true; main.Topmost = false;
        var app = Services.GetRequiredService<AppServices>();
        switch (page)
        {
            case "settings": main.ViewModel.IsSettingsOpen = true; break;
            case "status": app.ShowStatus(); break;
            case "logs": app.ShowLogs(); break;
            case "update": main.ViewModel.OpenUpdate(); break;
            case "setup": main.Dispatcher.BeginInvoke(() => app.ShowSetup()); break;
            case { } p when p.StartsWith("profile-") && int.TryParse(p[8..], out var n) && n >= 0 && n < main.ViewModel.Profiles.Count: main.ViewModel.ActiveProfile = n; break;
        }
    }

    public void TrayBalloon(string title, string text) => main?.ShowToast(title, text);

    /// <summary>Closes the window process. The agent keeps the macros running unless told otherwise.</summary>
    public void ExitWindow(string why)
    {
        if (exiting) return;
        exiting = true;
        log?.LogInformation("Fechando a janela ({Why})", why);
        try { services?.GetService<MacroRuntime>()?.Dispose(); } catch (Exception ex) { log?.LogError(ex, "Erro ao encerrar"); }
        services?.Dispose();
        log?.LogInformation("==== Janela encerrada ====");
        showSignal?.Set();
        try { mutex?.ReleaseMutex(); } catch { }
        Shutdown();
    }
}
