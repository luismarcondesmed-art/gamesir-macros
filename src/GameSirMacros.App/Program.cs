using System;

namespace GameSirMacros.App;

/// <summary>Entry point of the window process (GameSirMacros.exe).</summary>
public static class Program
{
    [STAThread]
    public static int Main()
    {
        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }
}
