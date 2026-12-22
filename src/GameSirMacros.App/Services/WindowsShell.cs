using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using GameSirMacros.App.ViewModels;

namespace GameSirMacros.App.Services;

/// <summary>Taskbar: right-click list (profiles and pages), preview buttons, and update progress on the icon.</summary>
public static class TaskbarIntegration
{
    /// <summary>Pages the taskbar list, the tray and a second start of the app can ask the open window for.</summary>
    public static readonly string[] Pages = { "settings", "status", "logs", "update", "setup", "profile-0", "profile-1", "profile-2", "profile-3", "profile-4", "profile-5" };

    public static void Attach(Window w, MainViewModel vm)
    {
        var item = new TaskbarItemInfo();
        w.TaskbarItemInfo = item;

        var macros = new ThumbButtonInfo { Command = vm.ToggleMacrosCommand };
        var settings = new ThumbButtonInfo { Description = "Configurações", ImageSource = Glyph("\uE713") };
        settings.Click += (_, _) => { w.WindowState = w.WindowState == WindowState.Minimized ? WindowState.Normal : w.WindowState; w.Activate(); vm.IsSettingsOpen = true; };
        item.ThumbButtonInfos = new ThumbButtonInfoCollection { macros, settings };

        void Refresh()
        {
            macros.Description = vm.MacrosEnabled ? "Pausar macros" : "Ligar macros";
            macros.ImageSource = Glyph(vm.MacrosEnabled ? "\uE769" : "\uE768");
            item.ProgressState = !vm.IsUpdating ? TaskbarItemProgressState.None : vm.UpdateProgress > 0 ? TaskbarItemProgressState.Normal : TaskbarItemProgressState.Indeterminate;
            item.ProgressValue = vm.UpdateProgress;
        }
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(vm.MacrosEnabled) or nameof(vm.IsUpdating) or nameof(vm.UpdateProgress)) w.Dispatcher.BeginInvoke(Refresh);
        };
        Refresh();
        w.Dispatcher.BeginInvoke(() => BuildJumpList(vm), DispatcherPriority.ApplicationIdle);
    }

    static void BuildJumpList(MainViewModel vm)
    {
        var exe = Environment.ProcessPath;
        if (exe is null) return;
        var list = new JumpList { ShowFrequentCategory = false, ShowRecentCategory = false };
        void Add(string title, string page, string about, string? category = null)
            => list.JumpItems.Add(new JumpTask { Title = title, Description = about, Arguments = "--page " + page, ApplicationPath = exe, IconResourcePath = exe, CustomCategory = category });
        foreach (var p in vm.Profiles) Add(p.Name, "profile-" + p.Index, "Usar este perfil", "Perfis");
        Add("Configurações", "settings", "Abrir as configurações");
        Add("Status detalhado", "status", "Controle, drivers e latência");
        Add("Logs", "logs", "O que o app fez");
        JumpList.SetJumpList(Application.Current, list);
        list.Apply();
    }

    static ImageSource Glyph(string code)
    {
        // Windows paints the preview strip dark or light on its own; white reads on the dark one, which is the default.
        var text = new FormattedText(code, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), 16, Brushes.White, 1);
        var g = new DrawingGroup();
        using (var dc = g.Open()) { dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, 20, 20)); dc.DrawText(text, new Point(2, 2)); }
        g.Freeze();
        var img = new DrawingImage(g);
        img.Freeze();
        return img;
    }
}

/// <summary>
/// Snap layouts for a custom maximize button: Windows 11 shows them only when the window answers HTMAXBUTTON for the
/// point under the mouse. Doing so takes the mouse from WPF there, so hover and click are handled here too.
/// </summary>
public sealed class SnapLayoutButton
{
    const int WmNcHitTest = 0x84, WmNcMouseMove = 0xA0, WmNcLButtonDown = 0xA1, WmNcLButtonUp = 0xA2, WmNcMouseLeave = 0x2A2, HtMaxButton = 9;
    readonly Button button;
    readonly Action click;
    bool down;

    SnapLayoutButton(Button button, Action click) { this.button = button; this.click = click; }

    public static void Attach(Window w, Button button, Action click)
    {
        if (Environment.OSVersion.Version.Build < 22000) return; // Windows 10 has no Snap layouts: the plain button works
        var s = new SnapLayoutButton(button, click);
        (PresentationSource.FromVisual(w) as HwndSource)?.AddHook(s.Hook);
    }

    nint Hook(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        switch (msg)
        {
            case WmNcHitTest:
                bool over = IsOver(lParam);
                if (!over) { Hover(false); return 0; }
                handled = true;
                return HtMaxButton;
            case WmNcMouseMove:
                Hover(wParam == HtMaxButton);
                break;
            case WmNcMouseLeave:
                Hover(false); down = false;
                break;
            case WmNcLButtonDown when wParam == HtMaxButton:
                down = true; handled = true;
                break;
            case WmNcLButtonUp when wParam == HtMaxButton:
                handled = true;
                if (down) click();
                down = false;
                break;
        }
        return 0;
    }

    void Hover(bool on) { var tag = on ? "hover" : null; if (!Equals(button.Tag, tag)) button.Tag = tag; }

    bool IsOver(nint lParam)
    {
        if (!button.IsVisible) return false;
        int v = unchecked((int)(long)lParam);
        var p = button.PointFromScreen(new Point((short)(v & 0xFFFF), (short)(v >> 16)));
        // the top pixels stay a resize edge
        return p.X >= 0 && p.X < button.ActualWidth && p.Y >= 4 && p.Y < button.ActualHeight;
    }
}
