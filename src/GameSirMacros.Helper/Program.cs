using System;
using System.ServiceProcess;
using GameSirMacros.Infrastructure.Helper;

namespace GameSirMacros.Helper;

/// <summary>"GameSir Macros Helper" Windows service (registered by the MSI).</summary>
static class Program
{
    static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == HelperService.CleanupArg) return HelperService.Cleanup();
        if (args.Length > 0 && args[0] == "--console") { new HelperService().RunInProcess(); return 0; }
        ServiceBase.Run(new HelperService());
        return 0;
    }
}
