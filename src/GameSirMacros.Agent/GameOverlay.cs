using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using GameSirMacros.Core.Domain;
using GameSirMacros.Core.Engine;

namespace GameSirMacros.Agent;

/// <summary>
/// Small panel over the game. Normally a translucent pill with one short line, in a corner of the monitor the game is
/// on, that fades in for a moment when something that matters changes (profile, pause, recording, Xbox mode).
/// Ctrl+Shift+G pins the full panel on or off. Click-through and never takes focus, so the game keeps the input. Works
/// over windowed and borderless games; exclusive full screen draws over it (a Windows limit for any overlay that is not
/// injected). Drawn with per-pixel transparency (UpdateLayeredWindow) and only when its content changes; no timer runs
/// while it is hidden.
/// </summary>
public sealed class GameOverlay : Form
{
    const int WS_EX_LAYERED = 0x80000, WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x8000000, WS_EX_TOPMOST = 0x8;
    const int HotkeyId = 0x4753, MOD_CONTROL = 0x2, MOD_SHIFT = 0x4, MOD_NOREPEAT = 0x4000, WM_HOTKEY = 0x312;
    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hWnd, int id, int mods, int vk);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hWnd, out RECT r);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(POINT p, uint flags);
    [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hWnd, IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("user32.dll", SetLastError = true)] static extern bool UpdateLayeredWindow(IntPtr hWnd, IntPtr dst, ref POINT pos, ref SIZE size, IntPtr src, ref POINT srcPos, int key, ref BLENDFUNCTION blend, int flags);
    [DllImport("user32.dll", EntryPoint = "UpdateLayeredWindow", SetLastError = true)] static extern bool UpdateLayeredAlpha(IntPtr hWnd, IntPtr dst, IntPtr pos, IntPtr size, IntPtr src, IntPtr srcPos, int key, ref BLENDFUNCTION blend, int flags);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct SIZE { public int W, H; }
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] struct BLENDFUNCTION { public byte Op, Flags, Alpha, Format; }
    const int QUNS_RUNNING_D3D_FULL_SCREEN = 3, ULW_ALPHA = 2;
    const uint SWP_NOSIZE = 1, SWP_NOMOVE = 2, SWP_NOACTIVATE = 0x10;
    static readonly IntPtr HWND_TOPMOST = new(-1);

    /// <summary>A game in exclusive full screen: a topmost window over it can force a mode switch, so stay away.</summary>
    static bool ExclusiveFullScreen() => SHQueryUserNotificationState(out var s) == 0 && s == QUNS_RUNNING_D3D_FULL_SCREEN;

    const int RefreshMs = 200, FadeMs = 16, FadeInSteps = 7, FadeOutSteps = 14;
    readonly AgentRuntime runtime;
    readonly Timer tick = new() { Interval = RefreshMs };
    readonly Timer fade = new() { Interval = FadeMs };
    readonly Timer retry = new() { Interval = 5000 };
    bool pinned;
    long hideAt, previewUntil;
    double shown;        // 0 = invisible, 1 = at the chosen opacity
    bool leaving;
    OverlayView? drawn;
    Rectangle drawnAt;
    float drawnScale;
    byte drawnAlpha;
    (int Profile, bool Enabled) lastState;

    public bool HotkeyRegistered { get; private set; }
    /// <summary>Raised when the shortcut, busy at start, could be registered on a later try.</summary>
    public event Action? HotkeyRecovered;

    public GameOverlay(AgentRuntime runtime)
    {
        this.runtime = runtime;
        FormBorderStyle = FormBorderStyle.None;
        AutoScaleMode = AutoScaleMode.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        lastState = (runtime.Settings.ActiveProfile, runtime.Settings.MacrosEnabled);
        tick.Tick += (_, _) => RefreshNow();
        fade.Tick += (_, _) => FadeStep();
        _ = Handle; // create the window now so the hotkey can be registered
        if (!RegisterHotkey())
        {
            // At sign-in or right after an update the shortcut can still be held for a moment (often by the agent that is closing).
            int tries = 0;
            retry.Tick += (_, _) =>
            {
                if (RegisterHotkey() || ++tries >= 24) { retry.Stop(); if (HotkeyRegistered) HotkeyRecovered?.Invoke(); }
            };
            retry.Start();
        }
    }

    bool RegisterHotkey() => HotkeyRegistered = RegisterHotKey(Handle, HotkeyId, MOD_CONTROL | MOD_SHIFT | MOD_NOREPEAT, (int)Keys.G);

    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.ExStyle |= WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST; return cp; }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_HOTKEY && (int)m.WParam == HotkeyId)
        {
            pinned = !pinned;
            if (pinned) Appear(); else { hideAt = 0; previewUntil = 0; FadeAway(); }
            return;
        }
        base.WndProc(ref m);
    }

    // ---- when it shows up (all on the UI thread) ----

    /// <summary>Something that matters changed: show the panel for a few seconds.</summary>
    public void Pop(double seconds)
    {
        if (!runtime.Settings.OverlayEnabled && !pinned) return;
        hideAt = Math.Max(hideAt, Environment.TickCount64 + (long)(seconds * 1000));
        Appear();
    }

    /// <summary>Settings changed: only another profile or a pause is worth a pop-up, not every option.</summary>
    public void PopIfChanged(double seconds)
    {
        var now = (runtime.Settings.ActiveProfile, runtime.Settings.MacrosEnabled);
        if (now == lastState) { RefreshIfVisible(); return; }
        lastState = now;
        Pop(seconds);
    }

    /// <summary>Shift pressed or let go: it happens all the time in a game, so only the detailed panel shows it.</summary>
    public void PopShift(double seconds) { if (runtime.Settings.OverlayDetailed) Pop(seconds); else RefreshIfVisible(); }

    /// <summary>Position, opacity or detail just changed in the settings: show how it looks, even with no game open.</summary>
    public void Preview(double seconds)
    {
        if (!runtime.Settings.OverlayEnabled) { if (!pinned) FadeAway(); return; }
        previewUntil = Environment.TickCount64 + (long)(seconds * 1000);
        Appear();
    }

    /// <summary>Redraws with the latest state when already on screen (no pop-up otherwise).</summary>
    public void RefreshIfVisible() { if (Visible && !leaving) RefreshNow(); }

    bool Wanted => pinned || Environment.TickCount64 < Math.Max(hideAt, previewUntil) || (runtime.IsRecording && runtime.Settings.OverlayEnabled);

    void Appear()
    {
        if (ExclusiveFullScreen()) { HideAtOnce(); return; }
        leaving = false;
        if (!Visible)
        {
            shown = 0;
            drawn = null;
            Draw();
            Show();
        }
        else Draw();
        SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE); // above a borderless game that is topmost too
        tick.Start();
        if (!SystemInformation.UIEffectsEnabled) { shown = 1; ApplyAlpha(); }
        else if (shown < 1) fade.Start();
    }

    void FadeAway()
    {
        if (!Visible) return;
        tick.Stop();
        leaving = true;
        if (!SystemInformation.UIEffectsEnabled) HideAtOnce(); else fade.Start();
    }

    void HideAtOnce() { tick.Stop(); fade.Stop(); leaving = false; shown = 0; Hide(); }

    void FadeStep()
    {
        shown = leaving ? Math.Max(0, shown - 1.0 / FadeOutSteps) : Math.Min(1, shown + 1.0 / FadeInSteps);
        ApplyAlpha();
        if (leaving && shown <= 0) HideAtOnce();
        else if (!leaving && shown >= 1) fade.Stop();
    }

    void RefreshNow()
    {
        if (ExclusiveFullScreen()) HideAtOnce();
        else if (!Wanted) FadeAway();
        else Draw();
    }

    // ---- content ----

    OverlayView Content()
    {
        var s = runtime.Settings;
        var game = runtime.Games.Status;
        var input = new OverlayInput
        {
            Profile = s.Active.Name, MacrosEnabled = s.MacrosEnabled, GateOpen = runtime.GateOpen,
            Game = game.Active ? game.Name : null, Testing = game.Active && game.Testing, AutoProfileGame = runtime.AutoProfileGame,
            Alert = GameSirMacros.Infrastructure.Input.ControllerPath.Problem(runtime.Modes.Mode, runtime.Physical.IsConnected, game.Active && !game.Testing),
            Shift = s.Active.ShiftButton, ShiftHeld = runtime.Engine.ShiftHeld, Recording = runtime.IsRecording,
            Running = runtime.Engine.ActiveRuns().Take(3).Select(r => $"{r.Who}: {r.Macro}").ToList(),
        };
        return pinned || s.OverlayDetailed ? OverlayModel.Detailed(input) : OverlayModel.Compact(input);
    }

    /// <summary>Monitor of the window in front (the game), its usable area and its scale.</summary>
    static (Rectangle Area, float Scale) Target()
    {
        var front = GetForegroundWindow();
        var screen = front == IntPtr.Zero ? Screen.PrimaryScreen! : Screen.FromHandle(front);
        var area = screen.WorkingArea; // clear of the taskbar, unless the game covers it
        if (front != IntPtr.Zero && GetWindowRect(front, out var r) && r.Left <= screen.Bounds.Left && r.Top <= screen.Bounds.Top && r.Right >= screen.Bounds.Right && r.Bottom >= screen.Bounds.Bottom)
            area = screen.Bounds;
        var monitor = MonitorFromPoint(new POINT { X = screen.Bounds.Left + 1, Y = screen.Bounds.Top + 1 }, 2);
        float scale = GetDpiForMonitor(monitor, 0, out var dpi, out _) == 0 ? dpi / 96f : 1f;
        return (area, scale);
    }

    byte Alpha => (byte)Math.Round(255 * runtime.Settings.OverlayOpacity / 100.0 * shown);

    void ApplyAlpha()
    {
        if (drawn is null || drawnAlpha == Alpha) return;
        var blend = new BLENDFUNCTION { Alpha = drawnAlpha = Alpha, Format = 1 };
        UpdateLayeredAlpha(Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, ref blend, ULW_ALPHA);
    }

    void Draw()
    {
        var view = Content();
        var (area, scale) = Target();
        bool same = view.SameAs(drawn) && scale == drawnScale;
        var size = same ? drawnAt.Size : Measure(view, scale);
        var (x, y) = OverlayModel.Place(runtime.Settings.OverlayPosition, area.Left, area.Top, area.Width, area.Height, size.Width, size.Height, (int)(14 * scale));
        var at = new Rectangle(new Point(x, y), size);
        if (same && at == drawnAt) { ApplyAlpha(); return; }

        using var bmp = Render(view, scale, size);
        IntPtr screenDc = GetDC(IntPtr.Zero), dc = CreateCompatibleDC(screenDc), hbmp = bmp.GetHbitmap(Color.FromArgb(0)), old = SelectObject(dc, hbmp);
        try
        {
            var pos = new POINT { X = at.X, Y = at.Y };
            var sz = new SIZE { W = at.Width, H = at.Height };
            var origin = new POINT();
            var blend = new BLENDFUNCTION { Alpha = drawnAlpha = Alpha, Format = 1 };
            UpdateLayeredWindow(Handle, screenDc, ref pos, ref sz, dc, ref origin, 0, ref blend, ULW_ALPHA);
            drawn = view; drawnAt = at; drawnScale = scale;
        }
        finally { SelectObject(dc, old); DeleteObject(hbmp); DeleteDC(dc); ReleaseDC(IntPtr.Zero, screenDc); }
    }

    // ---- drawing (static, so it can be rendered to a file to check it) ----

    static Font TitleFont(float s) => new("Segoe UI Semibold", 12.5f * s, GraphicsUnit.Pixel);
    static Font LineFont(float s) => new("Segoe UI", 12f * s, GraphicsUnit.Pixel);
    const float PillHeight = 26, LineHeight = 18, TextLeft = 24, PadRight = 13, PanelTop = 8;

    public static Size Measure(OverlayView v, float s)
    {
        using var probe = new Bitmap(1, 1);
        using var g = Graphics.FromImage(probe);
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using var title = TitleFont(s);
        using var line = LineFont(s);
        float w = g.MeasureString(v.Title, title, 9999, StringFormat.GenericTypographic).Width;
        foreach (var t in v.Lines) w = Math.Max(w, g.MeasureString(t, line, 9999, StringFormat.GenericTypographic).Width);
        float h = v.Lines.Count == 0 ? PillHeight : PanelTop * 2 + LineHeight * (v.Lines.Count + 1);
        return new Size((int)Math.Ceiling(w + (TextLeft + PadRight) * s) + 1, (int)Math.Ceiling(h * s));
    }

    public static Bitmap Render(OverlayView v, float s, Size size)
    {
        var bmp = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit; // ClearType needs an opaque background
        bool pill = v.Lines.Count == 0;
        float radius = pill ? size.Height / 2f - 1 : 9 * s;
        using (var path = Rounded(new RectangleF(0.5f, 0.5f, size.Width - 1.5f, size.Height - 1.5f), radius))
        using (var bg = new SolidBrush(Color.FromArgb(225, 18, 18, 20)))
        using (var edge = new Pen(Color.FromArgb(38, 255, 255, 255)))
        {
            g.FillPath(bg, path);
            g.DrawPath(edge, path);
        }
        var tone = v.Tone switch { OverlayTone.Alert => Color.FromArgb(255, 84, 92), OverlayTone.Waiting => Color.FromArgb(245, 184, 61), _ => Color.FromArgb(43, 213, 118) };
        float row = pill ? size.Height : LineHeight * s, top = pill ? 0 : PanelTop * s, d = 7 * s;
        using (var dot = new SolidBrush(tone)) g.FillEllipse(dot, 10.5f * s, top + (row - d) / 2, d, d);
        using var title = TitleFont(s);
        using var line = LineFont(s);
        using var white = new SolidBrush(Color.FromArgb(245, 245, 245));
        using var dim = new SolidBrush(Color.FromArgb(205, 205, 205));
        using var fmt = new StringFormat(StringFormat.GenericTypographic) { LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
        g.DrawString(v.Title, title, white, new RectangleF(TextLeft * s, top, size.Width, row), fmt);
        for (int i = 0; i < v.Lines.Count; i++)
            g.DrawString(v.Lines[i], line, dim, new RectangleF(TextLeft * s, top + row * (i + 1), size.Width, row), fmt);
        return bmp;
    }

    static GraphicsPath Rounded(RectangleF r, float radius)
    {
        var p = new GraphicsPath(); float d = radius * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure(); return p;
    }

    /// <summary>--render-overlay FOLDER: the panel's states as PNG over a dark and a bright scene (visual check, no window, no controller).</summary>
    public static void RenderSamples(string dir)
    {
        System.IO.Directory.CreateDirectory(dir);
        var basic = new OverlayInput { Profile = "Perfil 1", Game = "Elden Ring" };
        var views = new[]
        {
            OverlayModel.Compact(basic), OverlayModel.Compact(basic with { MacrosEnabled = false }), OverlayModel.Compact(basic with { Recording = true }),
            OverlayModel.Compact(basic with { Alert = "Controle no modo Xbox: sem macros nem pás" }),
            OverlayModel.Detailed(basic with { Shift = BackButton.L4, Running = new[] { "R4: Turbo RT" }, AutoProfileGame = "eldenring.exe" }),
        };
        foreach (var scale in new[] { 1f, 1.5f })
        {
            using var sheet = new Bitmap((int)(700 * scale), (int)(270 * scale));
            using (var g = Graphics.FromImage(sheet))
            {
                g.FillRectangle(Brushes.DarkSlateGray, 0, 0, sheet.Width / 2, sheet.Height);
                g.FillRectangle(Brushes.LightSkyBlue, sheet.Width / 2, 0, sheet.Width, sheet.Height);
                using var fade = new ImageAttributes();
                fade.SetColorMatrix(new ColorMatrix { Matrix33 = 0.70f });
                for (int side = 0; side < 2; side++)
                {
                    int y = (int)(12 * scale);
                    foreach (var v in views)
                    {
                        var sz = Measure(v, scale);
                        using var b = Render(v, scale, sz);
                        g.DrawImage(b, new Rectangle((int)(side * sheet.Width / 2 + 12 * scale), y, sz.Width, sz.Height), 0, 0, sz.Width, sz.Height, GraphicsUnit.Pixel, fade);
                        y += sz.Height + (int)(12 * scale);
                    }
                }
            }
            sheet.Save(System.IO.Path.Combine(dir, $"painel-{scale * 100:0}.png"), ImageFormat.Png);
        }
    }

    /// <summary>The hotkey goes with the window. Not in Dispose: at exit Windows Forms may have disposed the panel already, and asking
    /// for Handle then throws (24/12: the agent crashed while closing for an update).</summary>
    protected override void OnHandleDestroyed(EventArgs e)
    {
        if (HotkeyRegistered) { UnregisterHotKey(Handle, HotkeyId); HotkeyRegistered = false; }
        base.OnHandleDestroyed(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { tick.Dispose(); fade.Dispose(); retry.Dispose(); }
        base.Dispose(disposing);
    }
}
