using System;
using System.ServiceProcess;
using GameSirMacros.App.Services;
using GameSirMacros.Infrastructure.Helper;

namespace GameSirMacros.App;

/// <summary>
/// Entry point. The same exe is the app, its installer and the "GameSir Macros Helper" service;
/// the non-UI modes run before WPF loads anything.
/// </summary>
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length > 0)
        {
            switch (args[0])
            {
                case HelperService.ServiceArg:
                    ServiceBase.Run(new HelperService());
                    return 0;
                case "--helper-test":
                    new HelperService().RunInProcess();
                    return 0;
                case Installer.InstallSystemArg:
                    return Installer.InstallSystem(args.Length > 1 && int.TryParse(args[1], out var ip) ? ip : 0);
                case Installer.UninstallSystemArg:
                    return Installer.UninstallSystem(args.Length > 1 && int.TryParse(args[1], out var up) ? up : 0);
            }
        }
        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }
}
