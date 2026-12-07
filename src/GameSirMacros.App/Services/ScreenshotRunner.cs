using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using GameSirMacros.App.ViewModels;
using GameSirMacros.App.Views;
using GameSirMacros.Core.Domain;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace GameSirMacros.App.Services;

/// <summary>QA helper (--screenshots DIR): renders every screen to PNG. Never changes settings on disk.</summary>
public static class ScreenshotRunner
{
    public static async Task RunAsync(IServiceProvider sp, string dir)
    {
        Directory.CreateDirectory(dir);
        var log = sp.GetRequiredService<ILoggerFactory>().CreateLogger("Screenshots");
        var runtime = sp.GetRequiredService<MacroRuntime>();

        var main = sp.GetRequiredService<MainWindow>();
        main.Width = 1360; main.Height = 860;
        main.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        main.Show();
        var vm = main.ViewModel;

        // Demo macros in memory only (read-only mode: nothing is written to the user's settings).
        var demo = AppSettings.CreateDefault();
        for (int i = 0; i < demo.Profiles.Count && i < runtime.Settings.Profiles.Count; i++) runtime.Settings.Profiles[i] = demo.Profiles[i];
        vm.ReloadAfterSetup();

        await Settle();
        vm.SelectCommand.Execute(vm.L4);
        await Shot(main, dir, "01-principal.png", log);

        vm.SelectCommand.Execute(vm.R4);
        if (vm.Selected?.Steps.Count > 0) vm.SelectedStep = vm.Selected.Steps[0];
        await Shot(main, dir, "02-editor-turbo.png", log);
        if (vm.SelectedStep is { IsTriggerAxis: true } trig)
        {
            trig.IsFullTrigger = false;
            trig.ValuePercent = 40;
            await Shot(main, dir, "02b-gatilho-parcial.png", log);
        }

        vm.SelectCommand.Execute(vm.L4);
        if (vm.Selected?.Steps.Count > 1) vm.SelectedStep = vm.Selected.Steps[1];
        vm.IsPaletteOpen = true;
        await Shot(main, dir, "03-adicionar-passo.png", log);
        vm.IsPaletteOpen = false;
        vm.SelectedStep = null;

        vm.L4.IsPressed = true; vm.L4.IsRunning = true;
        var phys = new PadState(PadButtons.A | PadButtons.LeftShoulder | PadButtons.DPadUp, 150, 0, 21000, 19000, 0, 0);
        var output = phys with { Buttons = phys.Buttons | PadButtons.X, RightTrigger = 255, RightX = -26000 };
        vm.Monitor.Preview(phys, PadButtons.X, output, PadAxis.RightTrigger, PadAxis.RightX);
        await Shot(main, dir, "04-entradas-ao-vivo.png", log);
        vm.L4.IsPressed = false; vm.L4.IsRunning = false;

        var status = sp.GetRequiredService<StatusWindow>();
        status.Show();
        await Task.Delay(1200);
        await Shot(status, dir, "12-status.png", log);
        status.Close();
        vm.Monitor.EndPreview();

        vm.IsSettingsOpen = true;
        await Shot(main, dir, "05-configuracoes.png", log);
        vm.IsSettingsOpen = false;

        var logs = sp.GetRequiredService<LogWindow>();
        logs.Show();
        await Shot(logs, dir, "06-logs.png", log);
        logs.Close();

        var setup = sp.GetRequiredService<SetupWindow>();
        setup.Show();
        for (int i = 0; i <= SetupViewModel.LastStep; i++)
        {
            setup.ViewModel.CurrentStep = i;
            if (i == 2)
            {
                // show the live-capture state without waiting for real presses
                await Task.Delay(300);
                var items = setup.ViewModel.MapItems;
                items[0].State = MapState.Done; items[0].Key = Names.Key(runtime.Settings.Triggers[BackButton.L4]);
                items[1].State = MapState.Listening;
            }
            await Shot(setup, dir, $"{7 + i:00}-setup-{i + 1}.png", log);
        }
        setup.Close();
    }

    static async Task Settle()
    {
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await Task.Delay(700);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    }

    static async Task Shot(Window w, string dir, string name, ILogger log)
    {
        await Settle();
        var root = (FrameworkElement)w.Content;
        double scale = 2;
        var rtb = new RenderTargetBitmap((int)(root.ActualWidth * scale), (int)(root.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x12, 0x12, 0x12)), null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
            dc.DrawRectangle(new VisualBrush(root), null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
        }
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        var path = Path.Combine(dir, name);
        using (var f = File.Create(path)) enc.Save(f);
        log.LogInformation("Captura salva: {Path}", path);
    }
}
