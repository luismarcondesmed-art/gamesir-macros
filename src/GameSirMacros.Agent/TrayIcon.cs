using System;
using System.Drawing;
using System.Windows.Forms;
using GameSirMacros.Core.Domain;

namespace GameSirMacros.Agent;

/// <summary>Notification-area icon with a dark context menu.</summary>
public sealed class TrayIcon : IDisposable
{
    readonly NotifyIcon icon;
    readonly Icon normalIcon, pausedIcon, alertIcon;
    readonly ToolStripMenuItem enabledItem;
    readonly ToolStripMenuItem profilesItem;
    readonly ToolStripMenuItem updateItem, undoItem;
    static readonly (OverlayPosition, string)[] Positions =
    {
        (OverlayPosition.TopRight, "Canto superior direito"), (OverlayPosition.TopLeft, "Canto superior esquerdo"),
        (OverlayPosition.BottomRight, "Canto inferior direito"), (OverlayPosition.BottomLeft, "Canto inferior esquerdo"), (OverlayPosition.TopCenter, "Centro, no topo"),
    };
    readonly ToolStripMenuItem overlayPlaceItem;
    readonly ToolStripMenuItem overlayItem, autoProfileItem, notifyItem, gameItem, onlyGamesItem;
    readonly ToolStripMenuItem ruleItem, ruleAlways, ruleNever, ruleAuto;
    readonly AgentRuntime runtime;
    string? ruleTarget;

    void SetRule(bool? isGame) { if (ruleTarget is not null) runtime.SetGameRule(ruleTarget, isGame); }

    public event Action? OpenRequested;
    public event Action? LogsRequested;
    public event Action? StatusRequested;
    public event Action? UpdateRequested;
    public event Action? BalloonClicked;
    public event Action? ExitRequested;
    public event Action<int>? ProfileRequested;
    public event Action<bool>? EnabledRequested;
    public event Action? SetupRequested;

    public TrayIcon(AgentRuntime runtime)
    {
        this.runtime = runtime;
        var menu = new ContextMenuStrip { Renderer = new DarkRenderer(), ShowImageMargin = false, ShowCheckMargin = true, Font = new Font("Segoe UI", 9.5f) };
        menu.Items.Add(new ToolStripMenuItem("Abrir GameSir Macros", null, (_, _) => OpenRequested?.Invoke()) { Font = new Font("Segoe UI", 9.5f, FontStyle.Bold) });
        menu.Items.Add(new ToolStripSeparator());
        enabledItem = new ToolStripMenuItem("Macros ativas", null, (_, _) => EnabledRequested?.Invoke(!runtime.Settings.MacrosEnabled));
        menu.Items.Add(enabledItem);
        profilesItem = new ToolStripMenuItem("Perfil");
        menu.Items.Add(profilesItem);
        undoItem = new ToolStripMenuItem("", null, (_, _) => runtime.UndoRecording()) { Visible = false };
        menu.Items.Add(undoItem);
        // the game in front right now (or "no game"), and a one-click rule for the last app used
        gameItem = new ToolStripMenuItem("") { Enabled = false };
        menu.Items.Add(gameItem);
        ruleItem = new ToolStripMenuItem("App atual");
        ruleAlways = new ToolStripMenuItem("Sempre tratar como jogo", null, (_, _) => SetRule(true));
        ruleNever = new ToolStripMenuItem("Nunca tratar como jogo", null, (_, _) => SetRule(false));
        ruleAuto = new ToolStripMenuItem("Detectar automaticamente", null, (_, _) => SetRule(null));
        foreach (var i in new[] { ruleAlways, ruleNever, ruleAuto }) { i.ForeColor = Color.FromArgb(235, 235, 235); ruleItem.DropDownItems.Add(i); }
        ruleItem.DropDown.BackColor = Color.FromArgb(32, 32, 32);
        menu.Items.Add(ruleItem);
        menu.Items.Add(new ToolStripSeparator());
        onlyGamesItem = new ToolStripMenuItem("Macros só em jogos", null, (_, _) => runtime.SetOptions(onlyInGames: !runtime.Settings.GameDetection.OnlyInGames));
        menu.Items.Add(onlyGamesItem);
        overlayItem = new ToolStripMenuItem("Painel sobre o jogo", null, (_, _) => runtime.SetOptions(overlay: !runtime.Settings.OverlayEnabled));
        overlayPlaceItem = new ToolStripMenuItem("Posição do painel");
        overlayPlaceItem.DropDown.BackColor = Color.FromArgb(32, 32, 32);
        foreach (var (where, name) in Positions)
            overlayPlaceItem.DropDownItems.Add(new ToolStripMenuItem(name, null, (_, _) => runtime.SetOptions(overlayPosition: where)) { Tag = where, ForeColor = Color.FromArgb(235, 235, 235) });
        autoProfileItem = new ToolStripMenuItem("Perfil automático por jogo", null, (_, _) => runtime.SetOptions(autoProfile: !runtime.Settings.AutoProfile));
        notifyItem = new ToolStripMenuItem("Notificações", null, (_, _) => runtime.SetOptions(notifications: !runtime.Settings.Notifications));
        menu.Items.Add(overlayItem);
        menu.Items.Add(overlayPlaceItem);
        menu.Items.Add(autoProfileItem);
        menu.Items.Add(notifyItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Status", null, (_, _) => StatusRequested?.Invoke()));
        menu.Items.Add(new ToolStripMenuItem("Logs", null, (_, _) => LogsRequested?.Invoke()));
        menu.Items.Add(new ToolStripMenuItem("Verificação rápida…", null, (_, _) => SetupRequested?.Invoke()));
        updateItem = new ToolStripMenuItem("Atualização disponível", null, (_, _) => UpdateRequested?.Invoke()) { Visible = false };
        menu.Items.Add(updateItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Sair", null, (_, _) => ExitRequested?.Invoke()));
        menu.Opening += (_, _) => Refresh();
        foreach (ToolStripItem i in menu.Items) i.ForeColor = Color.FromArgb(235, 235, 235);

        normalIcon = LoadIcon();
        pausedIcon = WithBadge(normalIcon, alert: false);
        alertIcon = WithBadge(normalIcon, alert: true);
        icon = new NotifyIcon
        {
            Icon = normalIcon,
            Text = "GameSir Macros",
            ContextMenuStrip = menu,
            Visible = true,
        };
        icon.BalloonTipClicked += (_, _) => BalloonClicked?.Invoke();
        icon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) OpenRequested?.Invoke(); };
        Refresh();
    }

    public void Refresh()
    {
        var s = runtime.Settings;
        enabledItem.Checked = s.MacrosEnabled;
        undoItem.Visible = runtime.CanUndoRecording is not null;
        undoItem.Text = $"Desfazer gravação em {runtime.CanUndoRecording}";
        // the items are kept and updated: they used to be rebuilt on every change and the old ones were never freed
        while (profilesItem.DropDownItems.Count < s.Profiles.Count)
        {
            int idx = profilesItem.DropDownItems.Count;
            profilesItem.DropDownItems.Add(new ToolStripMenuItem("", null, (_, _) => ProfileRequested?.Invoke(idx)) { ForeColor = Color.FromArgb(235, 235, 235) });
            profilesItem.DropDown.BackColor = Color.FromArgb(32, 32, 32);
        }
        for (int i = 0; i < s.Profiles.Count; i++)
        {
            var item = (ToolStripMenuItem)profilesItem.DropDownItems[i];
            item.Text = $"{i + 1}  {s.Profiles[i].Name}";
            item.Checked = i == s.ActiveProfile;
        }
        profilesItem.Text = $"Perfil: {s.Active.Name}";
        overlayItem.Checked = s.OverlayEnabled;
        overlayPlaceItem.Enabled = s.OverlayEnabled;
        foreach (ToolStripMenuItem i in overlayPlaceItem.DropDownItems) i.Checked = i.Tag is OverlayPosition p && p == s.OverlayPosition;
        autoProfileItem.Checked = s.AutoProfile;
        notifyItem.Checked = s.Notifications;
        onlyGamesItem.Checked = s.GameDetection.OnlyInGames;
        var game = runtime.Games.Status;
        gameItem.Text = game.Active ? (game.Testing ? "Modo de teste: janela do app" : $"Jogo detectado: {game.Name}")
            : s.GameDetection.OnlyInGames ? "Nenhum jogo · macros em espera" : "Nenhum jogo (macros sempre ativas)";
        if (game.Active && runtime.AutoProfileGame is not null) gameItem.Text += " · perfil automático";
        ruleTarget = runtime.Games.CandidateExe;
        ruleItem.Visible = ruleTarget is not null;
        if (ruleTarget is not null)
        {
            var rule = s.GameDetection.RuleFor(ruleTarget);
            ruleItem.Text = $"App atual: {ruleTarget}";
            ruleItem.ToolTipText = runtime.Games.CandidateVerdict;
            ruleAlways.Checked = rule == true; ruleNever.Checked = rule == false; ruleAuto.Checked = rule is null;
        }
        string where = game.Active ? (game.Testing ? "teste" : game.Name ?? "") : s.GameDetection.OnlyInGames ? "sem jogo" : "";
        icon.Text = Trim($"GameSir Macros · {s.Active.Name}" + (where.Length > 0 ? " · " + where : "") + (runtime.SteppedAside && runtime.XboxMode ? " · CONTROLE NO MODO XBOX" : runtime.SteppedAside ? " · controle desligado" : "") + (s.MacrosEnabled ? "" : " · MACROS PAUSADAS"));
        var want = runtime.SteppedAside && runtime.XboxMode ? alertIcon : s.MacrosEnabled ? normalIcon : pausedIcon;
        if (icon.Icon != want) icon.Icon = want;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr icon);

    /// <summary>The app icon at the exact size the notification area uses on this PC (16 px at 100 %, 24 px at 150 %…).</summary>
    static Icon LoadIcon()
    {
        try { using var s = typeof(TrayIcon).Assembly.GetManifestResourceStream("app.ico")!; return new Icon(s, SystemInformation.SmallIconSize); }
        catch { return Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? SystemIcons.Application; }
    }

    static string Trim(string t) => t.Length <= 127 ? t : t[..127];

    /// <summary>The app icon with a badge in the corner, visible at a glance: orange "pause" (macros off) or red "!" (controller in Xbox mode).</summary>
    static Icon WithBadge(Icon baseIcon, bool alert)
    {
        try
        {
            int size = SystemInformation.SmallIconSize.Width;
            using var bmp = new Bitmap(size, size);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (var src = new Icon(baseIcon, size, size)) g.DrawIcon(src, new Rectangle(0, 0, size, size));
                int d = size * 5 / 8, x = size - d, y = size - d;
                using var bg = new SolidBrush(alert ? Color.FromArgb(255, 229, 50, 59) : Color.FromArgb(255, 245, 158, 11));
                g.FillEllipse(bg, x, y, d - 1, d - 1);
                using var fg = new SolidBrush(alert ? Color.White : Color.FromArgb(255, 30, 20, 0));
                float bw = d / 6f, bh = d / 2f, cy = y + (d - bh) / 2f, cx = x + d / 2f;
                if (alert)
                {
                    g.FillRectangle(fg, cx - bw / 2f, cy - bw / 2f, bw, bh * 0.65f);
                    g.FillRectangle(fg, cx - bw / 2f, cy + bh * 0.8f, bw, bw);
                }
                else
                {
                    g.FillRectangle(fg, cx - bw * 1.5f, cy, bw, bh);
                    g.FillRectangle(fg, cx + bw * 0.5f, cy, bw, bh);
                }
            }
            // copy the icon and free the handle GetHicon made (Icon.FromHandle never frees it)
            var handle = bmp.GetHicon();
            try { using var tmp = Icon.FromHandle(handle); return (Icon)tmp.Clone(); }
            finally { DestroyIcon(handle); }
        }
        catch { return baseIcon; }
    }

    public void ShowUpdate(string version)
    {
        updateItem.Text = $"Atualizar para a versão {version}…";
        updateItem.Visible = true;
    }

    public void Balloon(string title, string text)
    {
        icon.BalloonTipTitle = title;
        icon.BalloonTipText = string.IsNullOrEmpty(text) ? " " : text;
        icon.ShowBalloonTip(3000);
    }

    public void Dispose()
    {
        icon.Visible = false;
        icon.ContextMenuStrip?.Dispose();
        icon.Dispose();
        foreach (var i in new[] { normalIcon, pausedIcon, alertIcon }) i.Dispose();
    }

    sealed class DarkRenderer : ToolStripProfessionalRenderer
    {
        public DarkRenderer() : base(new DarkColors()) { RoundedEdges = false; }
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Color.FromArgb(235, 235, 235) : Color.Gray;
            base.OnRenderItemText(e);
        }
        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            var r = new Rectangle(e.ImageRectangle.X + 2, e.ImageRectangle.Y + 4, 8, 8);
            using var b = new SolidBrush(Color.FromArgb(229, 50, 59));
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            e.Graphics.FillEllipse(b, r);
        }
    }

    sealed class DarkColors : ProfessionalColorTable
    {
        static readonly Color Bg = Color.FromArgb(32, 32, 32);
        static readonly Color Hover = Color.FromArgb(52, 52, 52);
        public override Color ToolStripDropDownBackground => Bg;
        public override Color MenuBorder => Color.FromArgb(60, 60, 60);
        public override Color MenuItemBorder => Hover;
        public override Color MenuItemSelected => Hover;
        public override Color MenuItemSelectedGradientBegin => Hover;
        public override Color MenuItemSelectedGradientEnd => Hover;
        public override Color MenuItemPressedGradientBegin => Hover;
        public override Color MenuItemPressedGradientEnd => Hover;
        public override Color ImageMarginGradientBegin => Bg;
        public override Color ImageMarginGradientMiddle => Bg;
        public override Color ImageMarginGradientEnd => Bg;
        public override Color SeparatorDark => Color.FromArgb(60, 60, 60);
        public override Color SeparatorLight => Bg;
        public override Color CheckBackground => Bg;
        public override Color CheckSelectedBackground => Hover;
        public override Color CheckPressedBackground => Hover;
    }
}
