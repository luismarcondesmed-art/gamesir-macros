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
        bool had3D = vm.Use3D;
        vm.Use3D = false; // the 2D screens first
        vm.SelectCommand.Execute(vm.L4);
        await Shot(main, dir, "01-principal.png", log);
        bool wasOn = vm.MacrosEnabled;
        vm.MacrosEnabled = false;
        await Settle();
        await Shot(main, dir, "01b-pausado.png", log);
        vm.MacrosEnabled = wasOn;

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

        // Back view: R4 held, LT pulled half way by the controller, RT and RB sent by a macro.
        vm.ShowBack = true;
        vm.R4.IsPressed = true;
        var backPhys = new PadState(PadButtons.None, 128, 0, 0, 0, 0, 0);
        vm.Monitor.Preview(backPhys, PadButtons.RightShoulder, backPhys with { Buttons = PadButtons.RightShoulder, RightTrigger = 255 }, PadAxis.RightTrigger);
        await Shot(main, dir, "04b-traseira-ao-vivo.png", log);
        vm.R4.IsPressed = false;
        vm.Monitor.Preview(PadState.Neutral, PadButtons.None, PadState.Neutral);
        vm.ThemeIndex = 2;
        await Shot(main, dir, "04c-traseira-tema-claro.png", log);
        vm.ThemeIndex = 1;
        vm.ShowBack = false;

        // 3D: front, a three-quarter turn with live input, the back with R4 held
        if (vm.Can3D)
        {
            vm.Use3D = true;
            await Settle();
            var c3 = Find<Controller3D>(main);
            vm.Monitor.Preview(phys, PadButtons.X, output, PadAxis.RightTrigger, PadAxis.RightX);
            await Task.Delay(700);
            await Shot(main, dir, "15-3d-frente.png", log);
            c3?.Turn(-32, 18);
            await Task.Delay(900);
            await Shot(main, dir, "15b-3d-girado.png", log);
            vm.ShowBack = true;
            vm.R4.IsPressed = true;
            c3?.Turn(150, -12);
            await Task.Delay(900);
            await Shot(main, dir, "15c-3d-tras.png", log);
            vm.R4.IsPressed = false;
            vm.ShowBack = false;
            await Task.Delay(700);
        }
        vm.Use3D = false;
        vm.Monitor.Preview(phys, PadButtons.X, output, PadAxis.RightTrigger, PadAxis.RightX);

        // Manter: RT + ← → solta ← → B, with the "held now" chips under each step.
        vm.SelectCommand.Execute(vm.L5);
        vm.L5.Mode = MacroMode.Hold;
        vm.L5.Name = "RT + ← depois B";
        vm.L5.ReplaceSteps(new[]
        {
            MacroStep.Move(PadAxis.RightTrigger, 255, 0), MacroStep.Press(PadButtons.DPadLeft), MacroStep.Wait(120),
            MacroStep.Release(PadButtons.DPadLeft), MacroStep.Press(PadButtons.B),
        });
        await Shot(main, dir, "07-manter-sequencia.png", log);

        // Remapear: L5 = RT + B, pressed together while held.
        vm.L5.Mode = MacroMode.Remap;
        foreach (var c in vm.L5.RemapChoices) if (c.Value is RemapTarget.RT or RemapTarget.B) c.IsOn = true;
        foreach (var c in vm.L5.RemapChoices) if (c.Value is not (RemapTarget.RT or RemapTarget.B)) c.IsOn = false;
        await Shot(main, dir, "08-remapear-combinacao.png", log);

        var status = sp.GetRequiredService<StatusWindow>();
        status.Show();
        await Task.Delay(1200);
        await Shot(status, dir, "12-status.png", log);
        status.Close();
        vm.Monitor.EndPreview();

        vm.IsSettingsOpen = true;
        await Shot(main, dir, "05-configuracoes.png", log);
        vm.ThemeIndex = 2;
        await Shot(main, dir, "13b-tema-claro-config.png", log);
        vm.IsSettingsOpen = false;
        vm.ShiftChoice = "L4";
        vm.EditingShift = true;
        await Shot(main, dir, "13-tema-claro-shift.png", log);
        vm.ThemeIndex = 1;
        if (vm.FaceA is { } fa) { fa.Enabled = true; vm.SelectCommand.Execute(fa); }
        await Shot(main, dir, "14-shift-botao-A.png", log);
        vm.EditingShift = false;
        vm.ShiftChoice = "Nenhum";
        vm.Use3D = had3D;
        vm.ThemeIndex = 1;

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

        // Maximized: leaves 5 s for an outside screen capture of the window buttons (they must stay on screen).
        main.WindowState = WindowState.Maximized;
        main.Activate();
        await Task.Delay(5000);
    }

    static T? Find<T>(DependencyObject d) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
        {
            var c = VisualTreeHelper.GetChild(d, i);
            if (c is T t) return t;
            if (Find<T>(c) is T found) return found;
        }
        return null;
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
