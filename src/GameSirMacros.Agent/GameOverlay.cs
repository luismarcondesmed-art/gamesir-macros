using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using GameSirMacros.Core.Domain;

namespace GameSirMacros.Agent;

/// <summary>
/// Small panel over the game (top centre): active profile, automatic game, Shift layer, running macros and
/// recording. Click-through and never takes focus, so the game keeps the input. Ctrl+Shift+G pins it on or off;
/// it also pops up for a few seconds when something changes (profile, recording, pause). Works over windowed and
/// borderless games; exclusive full screen draws over it (a Windows limit for any overlay that is not injected).
/// No timer runs while it is hidden.
/// </summary>
public sealed class GameOverlay : Form
{
    const int WS_EX_LAYERED = 0x80000, WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x8000000, WS_EX_TOPMOST = 0x8;
    const int HotkeyId = 0x4753, MOD_CONTROL = 0x2, MOD_SHIFT = 0x4, MOD_NOREPEAT = 0x4000, WM_HOTKEY = 0x312;
    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hWnd, int id, int mods, int vk);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);
    const int QUNS_RUNNING_D3D_FULL_SCREEN = 3;

    /// <summary>A game in exclusive full screen: a topmost window over it can force a mode switch, so stay away.</summary>
    static bool ExclusiveFullScreen() => SHQueryUserNotificationState(out var s) == 0 && s == QUNS_RUNNING_D3D_FULL_SCREEN;

    readonly AgentRuntime runtime;
    readonly Timer tick = new() { Interval = 200 };
    bool pinned;
    DateTime hideAt = DateTime.MinValue;
    string[] lines = Array.Empty<string>();
    string? alert; // 5.0-a: first line, in red, when the app is out of the controller's path
    string title = "";
    Color dot = Color.Gray;

    public bool HotkeyRegistered { get; private set; }

    public GameOverlay(AgentRuntime runtime)
    {
        this.runtime = runtime;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        BackColor = Color.FromArgb(18, 18, 18);
        Opacity = 0.92;
        DoubleBuffered = true;
        Font = new Font("Segoe UI", 10f);
        tick.Tick += (_, _) => Refresh2();
        _ = Handle; // create the window now so the hotkey can be registered
        HotkeyRegistered = RegisterHotKey(Handle, HotkeyId, MOD_CONTROL | MOD_SHIFT | MOD_NOREPEAT, (int)Keys.G);
        if (!HotkeyRegistered)
        {
            // At sign-in or right after an update the shortcut can still be held for a moment (often by the agent that is closing).
            int tries = 0;
            retry.Tick += (_, _) =>
            {
                HotkeyRegistered = RegisterHotKey(Handle, HotkeyId, MOD_CONTROL | MOD_SHIFT | MOD_NOREPEAT, (int)Keys.G);
                if (HotkeyRegistered || ++tries >= 24) { retry.Stop(); if (HotkeyRegistered) HotkeyRecovered?.Invoke(); }
            };
            retry.Start();
        }
    }

    readonly Timer retry = new() { Interval = 5000 };
    /// <summary>Raised when the shortcut, busy at start, could be registered on a later try.</summary>
    public event Action? HotkeyRecovered;

    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.ExStyle |= WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST; return cp; }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_HOTKEY && (int)m.WParam == HotkeyId) { pinned = !pinned; if (pinned) Pop(0); else HideNow(); return; }
        base.WndProc(ref m);
    }

    /// <summary>Shows the panel for <paramref name="seconds"/> (0 = until unpinned). Call on the UI thread.</summary>
    public void Pop(double seconds)
    {
        if (!runtime.Settings.OverlayEnabled && !pinned) return;
        if (ExclusiveFullScreen()) { HideNow(); return; }
        if (!pinned && seconds > 0) hideAt = DateTime.Now.AddSeconds(seconds);
        Refresh2();
        if (!Visible) { Show(); tick.Start(); }
    }

    void HideNow() { tick.Stop(); Hide(); }

    /// <summary>Redraws with the latest state when already on screen (no pop-up otherwise).</summary>
    public void Refresh2IfVisible() { if (Visible) Refresh2(); }

    void Refresh2()
    {
        if ((!pinned && DateTime.Now >= hideAt && !runtime.IsRecording) || ExclusiveFullScreen()) { HideNow(); return; }
        var s = runtime.Settings;
        title = s.Active.Name;
        var l = new System.Collections.Generic.List<string>();
        var game = runtime.Games.Status;
        alert = GameSirMacros.Infrastructure.Input.ControllerPath.Problem(runtime.Modes.Mode, runtime.Physical.IsConnected, game.Active && !game.Testing);
        if (alert is not null) l.Add(alert);
        if (game.Active) l.Add(game.Testing ? "Modo de teste (janela do app)" : "Jogo: " + game.Name);
        else if (s.GameDetection.OnlyInGames) l.Add("Nenhum jogo · macros em espera");
        if (runtime.AutoProfileGame is { } g) l.Add("Automático · " + g);
        if (!s.MacrosEnabled) l.Add("Macros pausadas");
        if (s.Active.ShiftButton is BackButton sb) l.Add(runtime.Engine.ShiftHeld ? $"Camada Shift ATIVA ({sb})" : $"Shift: segure {sb}");
        if (runtime.IsRecording) l.Add("● Gravando — aperte o botão traseiro de novo para terminar");
        foreach (var r in runtime.Engine.ActiveRuns().Take(3)) l.Add($"▶ {r.Who}: {r.Macro}");
        if (l.Count == 0) l.Add("Pronto");
        lines = l.ToArray();
        dot = runtime.IsRecording || alert is not null ? Color.FromArgb(229, 50, 59) : !s.MacrosEnabled || !runtime.GateOpen ? Color.FromArgb(245, 184, 61) : Color.FromArgb(43, 213, 118);

        using var gr = CreateGraphics();
        int w = 260;
        foreach (var t in lines.Prepend(title)) w = Math.Max(w, (int)gr.MeasureString(t, Font).Width + 44);
        int h = 40 + lines.Length * 20;
        var area = Screen.PrimaryScreen!.Bounds;
        var target = new Rectangle(area.Left + (area.Width - w) / 2, area.Top + 18, w, h);
        if (target != Bounds)
        {
            Bounds = target;
            Region?.Dispose();
            using (var path = Rounded(new Rectangle(0, 0, w, h), 12)) Region = new Region(path);
        }
        Invalidate();
    }

    static GraphicsPath Rounded(Rectangle r, int radius)
    {
        var p = new GraphicsPath(); int d = radius * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure(); return p;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        using (var b = new SolidBrush(dot)) g.FillEllipse(b, 14, 15, 9, 9);
        using (var bold = new Font(Font, FontStyle.Bold)) g.DrawString(title, bold, Brushes.White, 30, 9);
        using var dim = new SolidBrush(Color.FromArgb(190, 190, 190));
        using var red = new SolidBrush(Color.FromArgb(255, 110, 110));
        for (int i = 0; i < lines.Length; i++) g.DrawString(lines[i], Font, i == 0 && alert is not null ? red : dim, 30, 32 + i * 20);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { if (HotkeyRegistered) UnregisterHotKey(Handle, HotkeyId); tick.Dispose(); retry.Dispose(); }
        base.Dispose(disposing);
    }
}
