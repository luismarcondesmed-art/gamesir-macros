// GameSir Macros — Interface
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using WF = System.Windows.Forms;
public static class Theme
{
    public static readonly Brush Bg = Hex("#141414"), Header = Hex("#1F1F1F"), Card = Hex("#232323"), Card2 = Hex("#2C2C2C"),
        Line = Hex("#333333"), Text = Hex("#EDEDED"), Muted = Hex("#9A9A9A"), Accent = Hex("#E8363C"), AccentDark = Hex("#B8262B"),
        Green = Hex("#3DDC84"), Off = Hex("#4A4A4A");
    public static Brush Hex(string h) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(h)); b.Freeze(); return b; }
    public static readonly FontFamily Font = new FontFamily("Segoe UI Variable Text, Segoe UI");
    public static TextBlock T(string s, double size = 14, Brush fg = null, FontWeight? w = null)
    { return new TextBlock { Text = s, FontSize = size, Foreground = fg ?? Text, FontFamily = Font, FontWeight = w ?? FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center }; }
    public static Border CardBox(UIElement child, string title = null)
    {
        var sp = new DockPanel { LastChildFill = true };
        if (title != null) { var h = T(title, 16, Text, FontWeights.SemiBold); h.Margin = new Thickness(0, 0, 0, 14); DockPanel.SetDock(h, Dock.Top); sp.Children.Add(h); }
        sp.Children.Add(child);
        return new Border { Background = Card, CornerRadius = new CornerRadius(14), Padding = new Thickness(22), Margin = new Thickness(8), Child = sp };
    }
    public static Border Btn(string s, Action click, bool primary = false, double w = double.NaN)
    {
        var bg = primary ? Accent : Card2;
        var b = new Border { Background = bg, CornerRadius = new CornerRadius(8), Padding = new Thickness(14, 7, 14, 7), Margin = new Thickness(0, 0, 8, 8), Cursor = Cursors.Hand, Width = w };
        var t = T(s, 13, Text, primary ? FontWeights.SemiBold : FontWeights.Normal); t.HorizontalAlignment = HorizontalAlignment.Center; b.Child = t;
        b.MouseEnter += (o, e) => b.Background = primary ? AccentDark : Line;
        b.MouseLeave += (o, e) => b.Background = (b.Tag as Brush) ?? bg;
        b.MouseLeftButtonUp += (o, e) => { if (click != null) click(); };
        return b;
    }
}

public class Toggle : Border
{
    readonly Ellipse knob = new Ellipse { Width = 16, Height = 16, Fill = Brushes.White };
    bool on; public event Action<bool> Changed;
    public bool IsOn { get { return on; } set { on = value; Background = on ? Theme.Accent : Theme.Off; knob.HorizontalAlignment = on ? HorizontalAlignment.Right : HorizontalAlignment.Left; } }
    public Toggle(bool v)
    {
        Width = 46; Height = 24; CornerRadius = new CornerRadius(12); Padding = new Thickness(4); Cursor = Cursors.Hand; Child = knob;
        IsOn = v; MouseLeftButtonUp += (o, e) => { IsOn = !IsOn; if (Changed != null) Changed(IsOn); };
    }
}

public class MainWindow : Window
{
    Config cfg; int sel; int selStep = -1; bool recording; int lastTick;
    readonly Dictionary<int, int> recDown = new Dictionary<int, int>();
    StackPanel buttonsPanel, stepsPanel; TextBlock editorTitle, triggerText, status, recLabel, flash;
    TextBox nameBox, msBox; Slider interval; TextBlock intervalText; Toggle btnEnabled, globalToggle, autostartToggle; TextBlock padStatus; StackPanel profilesBar;
    Border[] modeBtns = new Border[4]; Border recBtn;
    WF.NotifyIcon tray; bool reallyClose; public bool Dirty;

    public MainWindow(Config c)
    {
        cfg = c; Engine.Cfg = c;
        Title = "GameSir Macros"; Width = 1180; Height = 780; MinWidth = 1000; MinHeight = 620;
        Background = Theme.Bg; FontFamily = Theme.Font; WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Icon = MakeIconImage();
        Content = Build();
        SelectButton(0); RefreshProfiles();
        SourceInitialized += (o, e) => Engine.OurWindow = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        Engine.TriggerSeen = name => Dispatcher.BeginInvoke((Action)(() => { flash.Text = "● " + name + " acionado"; flash.Foreground = Theme.Green; }));
        SetupTray();
        Closing += (o, e) => { if (!reallyClose) { e.Cancel = true; Hide(); } };
    }

    UIElement Build()
    {
        var root = new DockPanel { Background = Theme.Bg };
        // Cabeçalho
        var head = new Border { Background = Theme.Header, Padding = new Thickness(24, 14, 24, 14) };
        var hp = new DockPanel();
        var logo = new StackPanel { Orientation = Orientation.Horizontal };
        logo.Children.Add(new Border { Width = 34, Height = 34, CornerRadius = new CornerRadius(9), Background = Theme.Accent, Child = new TextBlock { Text = "G", FontSize = 20, FontWeight = FontWeights.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } });
        var lt = new StackPanel { Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        lt.Children.Add(Theme.T("GAMESIR", 15, Theme.Text, FontWeights.Bold)); lt.Children.Add(Theme.T("MACROS", 10, Theme.Accent, FontWeights.Bold));
        logo.Children.Add(lt); hp.Children.Add(logo);
        flash = Theme.T("", 13, Theme.Muted); flash.HorizontalAlignment = HorizontalAlignment.Right; DockPanel.SetDock(flash, Dock.Right); hp.Children.Add(flash);
        profilesBar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center }; hp.Children.Add(profilesBar);
        head.Child = hp; DockPanel.SetDock(head, Dock.Top); root.Children.Add(head);

        // Rodapé
        var foot = new Border { Background = Theme.Header, Padding = new Thickness(24, 10, 24, 10) };
        status = Theme.T("Pronto.", 12, Theme.Muted); foot.Child = status; DockPanel.SetDock(foot, Dock.Bottom); root.Children.Add(foot);

        var grid = new Grid { Margin = new Thickness(12) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(330) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300) });

        // Coluna 1: botões
        var left = new StackPanel();
        left.Children.Add(DrawController());
        buttonsPanel = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
        left.Children.Add(buttonsPanel);
        var c1 = Theme.CardBox(left, "Botões traseiros"); Grid.SetColumn(c1, 0); grid.Children.Add(c1);

        // Coluna 2: editor
        var ed = new DockPanel();
        var top = new StackPanel(); DockPanel.SetDock(top, Dock.Top);
        var r1 = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        var nl = Theme.T("Nome", 13, Theme.Muted); nl.Width = 70; r1.Children.Add(nl);
        btnEnabled = new Toggle(true); DockPanel.SetDock(btnEnabled, Dock.Right); r1.Children.Add(btnEnabled);
        var el = Theme.T("Ativado", 13, Theme.Muted); el.Margin = new Thickness(14, 0, 8, 0); DockPanel.SetDock(el, Dock.Right); r1.Children.Add(el);
        nameBox = Box(); r1.Children.Add(nameBox);
        top.Children.Add(r1);
        var r2 = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        var tl = Theme.T("Gatilho", 13, Theme.Muted); tl.Width = 70; r2.Children.Add(tl);
        var det = Theme.Btn("Detectar", DetectTrigger); det.Margin = new Thickness(10, 0, 0, 0); DockPanel.SetDock(det, Dock.Right); r2.Children.Add(det);
        triggerText = Theme.T("", 14); r2.Children.Add(triggerText);
        top.Children.Add(r2);
        var r3 = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
        var ml = Theme.T("Modo", 13, Theme.Muted); ml.Width = 70; r3.Children.Add(ml);
        string[] modes = { "Uma vez", "Enquanto segura", "Liga / desliga", "Turbo" };
        var seg = new StackPanel { Orientation = Orientation.Horizontal };
        for (int i = 0; i < 4; i++) { int m = i; modeBtns[i] = Theme.Btn(modes[i], () => SetMode(m)); modeBtns[i].Margin = new Thickness(0, 0, 5, 0); modeBtns[i].Padding = new Thickness(10, 7, 10, 7); seg.Children.Add(modeBtns[i]); }
        r3.Children.Add(seg); top.Children.Add(r3);
        var r4 = new DockPanel { Margin = new Thickness(0, 0, 0, 16) };
        var il = Theme.T("Intervalo", 13, Theme.Muted); il.Width = 70; r4.Children.Add(il);
        intervalText = Theme.T("", 13); intervalText.Width = 150; intervalText.Margin = new Thickness(12, 0, 0, 0); DockPanel.SetDock(intervalText, Dock.Right); r4.Children.Add(intervalText);
        interval = new Slider { Minimum = 1, Maximum = 1000, VerticalAlignment = VerticalAlignment.Center, IsSnapToTickEnabled = false };
        interval.ValueChanged += (o, e) => { var b = Cur; b.IntervalMs = (int)interval.Value; UpdateInterval(); MarkDirty(); };
        r4.Children.Add(interval); top.Children.Add(r4);
        var stl = Theme.T("Passos da macro", 14, Theme.Text, FontWeights.SemiBold); stl.Margin = new Thickness(0, 0, 0, 8); top.Children.Add(stl);
        ed.Children.Add(top);

        var tools = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) }; DockPanel.SetDock(tools, Dock.Bottom);
        recBtn = Theme.Btn("● Gravar", ToggleRecord); tools.Children.Add(recBtn);
        tools.Children.Add(Theme.Btn("+ Botão do controle", AddPadButton, true));
        tools.Children.Add(Theme.Btn("+ Tecla", AddKey));
        tools.Children.Add(Theme.Btn("+ Clique", () => AddTap(0x1001)));
        tools.Children.Add(Theme.Btn("+ Espera", () => Insert(new Step(2, 0, 50))));
        tools.Children.Add(Theme.Btn("↑", () => Move(-1)));
        tools.Children.Add(Theme.Btn("↓", () => Move(1)));
        tools.Children.Add(Theme.Btn("✕", Remove));
        tools.Children.Add(Theme.Btn("Limpar", () => { if (Cur.Steps.Count == 0 || MessageBox.Show(this, "Apagar todos os passos desta macro?", "GameSir Macros", MessageBoxButton.YesNo) == MessageBoxResult.Yes) { Cur.Steps.Clear(); selStep = -1; RefreshSteps(); MarkDirty(); } }));
        var msRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 0, 0, 8) };
        msRow.Children.Add(Theme.T("ms", 13, Theme.Muted)); msBox = Box(); msBox.Width = 70; msBox.Margin = new Thickness(8, 0, 0, 0);
        msBox.TextChanged += (o, e) => { int v; if (selStep >= 0 && selStep < Cur.Steps.Count && Cur.Steps[selStep].Kind == 2 && int.TryParse(msBox.Text, out v)) { Cur.Steps[selStep].Ms = Math.Max(0, Math.Min(60000, v)); RefreshSteps(false); MarkDirty(); } };
        msRow.Children.Add(msBox); tools.Children.Add(msRow);
        ed.Children.Add(tools);

        var bottom = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, 0, 0) }; DockPanel.SetDock(bottom, Dock.Bottom);
        bottom.Children.Add(Theme.Btn("Testar (em 2 s)", TestMacro));
        bottom.Children.Add(Theme.Btn("Salvar", SaveAll, true, 120));
        ed.Children.Insert(1, bottom);
        recLabel = Theme.T("", 12, Theme.Accent); DockPanel.SetDock(recLabel, Dock.Bottom); ed.Children.Insert(2, recLabel);

        stepsPanel = new StackPanel();
        var sv = new ScrollViewer { Content = stepsPanel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        ed.Children.Add(new Border { Background = Theme.Hex("#1B1B1B"), CornerRadius = new CornerRadius(10), Padding = new Thickness(6), Child = sv });
        nameBox.TextChanged += (o, e) => { Cur.MacroName = nameBox.Text; RefreshButtons(); MarkDirty(); };
        btnEnabled.Changed += v => { Cur.Enabled = v; RefreshButtons(); MarkDirty(); };
        var editor = Theme.CardBox(ed); editorTitle = Theme.T("", 16, Theme.Text, FontWeights.SemiBold);
        ((DockPanel)editor.Child).Children.Insert(0, editorTitle); editorTitle.Margin = new Thickness(0, 0, 0, 14); DockPanel.SetDock(editorTitle, Dock.Top);
        Grid.SetColumn(editor, 1); grid.Children.Add(editor);

        // Coluna 3: configurações
        var right = new StackPanel();
        right.Children.Add(Row("Macros ativas", globalToggle = new Toggle(cfg.Enabled)));
        globalToggle.Changed += v => { Log.Info("Config", "Macros ativas: " + v); cfg.Enabled = v; if (!v) Engine.StopAll(); MarkDirty(); UpdateTrayCheck(); };
        Toggle vt;
        right.Children.Add(Row("Controle virtual (ViGEmBus)", vt = new Toggle(cfg.VirtualPad)));
        padStatus = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Theme.Muted, FontSize = 12, FontFamily = Theme.Font, Margin = new Thickness(0, -6, 0, 14) };
        right.Children.Add(padStatus);
        vt.Changed += v => { Log.Info("Config", "Controle virtual: " + v); cfg.VirtualPad = v; Pad.VirtualWanted = v; MarkDirty(); };
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        timer.Tick += (o, e) => { padStatus.Text = (Pad.DriverInstalled() ? "" : "Driver ViGEmBus não instalado. ") + Pad.Status + (Pad.PhysSlot >= 0 ? "" : " · controle físico não detectado"); if (!Pad.VirtualWanted && vt.IsOn) vt.IsOn = false; };
        timer.Start();
        right.Children.Add(Row("Iniciar com o Windows", autostartToggle = new Toggle(Autostart.Get())));
        autostartToggle.Changed += v => { Log.Info("Config", "Iniciar com o Windows: " + v); Autostart.Set(v); status.Text = v ? "Vai iniciar com o Windows (minimizado)." : "Não vai mais iniciar com o Windows."; };
        var help = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Theme.Muted, FontSize = 12.5, FontFamily = Theme.Font, Margin = new Thickness(0, 18, 0, 0), LineHeight = 19 };
        help.Text = "Botões traseiros chegam como teclas mapeadas no Nexus. Refaça a configuração para conferir.";
        right.Children.Add(help);
        var links = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        links.Children.Add(Theme.Btn("Configuração guiada", RunSetup));
        links.Children.Add(Theme.Btn("Logs", () => { Log.Info("UI", "Abrindo visualizador de logs"); new LogWindow { Owner = this }.Show(); }));
        right.Children.Add(links);
        var c3 = Theme.CardBox(right, "Configurações"); Grid.SetColumn(c3, 2); grid.Children.Add(c3);

        root.Children.Add(grid);
        return root;
    }

    static TextBox Box()
    { return new TextBox { Background = Theme.Card2, Foreground = Theme.Text, BorderBrush = Theme.Line, CaretBrush = Theme.Text, FontSize = 14, Padding = new Thickness(8, 5, 8, 5), FontFamily = Theme.Font, VerticalContentAlignment = VerticalAlignment.Center }; }
    static UIElement Row(string label, UIElement ctl)
    { var d = new DockPanel { Margin = new Thickness(0, 0, 0, 14) }; DockPanel.SetDock(ctl, Dock.Right); d.Children.Add(ctl); d.Children.Add(Theme.T(label, 14)); return d; }

    UIElement DrawController()
    {
        // Silhueta simples do controle com os 4 botões traseiros marcados
        var cv = new Canvas { Width = 286, Height = 150 };
        var body = new System.Windows.Shapes.Path { Fill = Theme.Hex("#2E2E2E"), Stroke = Theme.Line, StrokeThickness = 1.5,
            Data = Geometry.Parse("M60,20 C90,8 196,8 226,20 C262,32 280,80 282,120 C284,146 262,152 246,140 L214,108 C196,98 90,98 72,108 L40,140 C24,152 2,146 4,120 C6,80 24,32 60,20 Z") };
        cv.Children.Add(body);
        foreach (var p in new[] { new Point(80, 52), new Point(186, 52) }) { var e = new Ellipse { Width = 26, Height = 26, Fill = Theme.Hex("#1E1E1E") }; Canvas.SetLeft(e, p.X); Canvas.SetTop(e, p.Y); cv.Children.Add(e); }
        var xb = new Ellipse { Width = 18, Height = 18, Fill = Theme.Accent }; Canvas.SetLeft(xb, 134); Canvas.SetTop(xb, 26); cv.Children.Add(xb);
        string[] n = { "L4", "L5", "R4", "R5" }; double[] x = { 78, 98, 176, 156 }; double[] y = { 104, 120, 104, 120 };
        for (int i = 0; i < 4; i++) { var t = Theme.T(n[i], 11, Theme.Accent, FontWeights.Bold); Canvas.SetLeft(t, x[i] + (i < 2 ? -40 : 46)); Canvas.SetTop(t, y[i]); cv.Children.Add(t); }
        return new Viewbox { Child = cv, Height = 140 };
    }

    void RefreshProfiles()
    {
        profilesBar.Children.Clear();
        for (int i = 0; i < cfg.Profiles.Count; i++)
        {
            int idx = i; bool on = i == cfg.ActiveProfile;
            var b = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(16, 6, 16, 6), Margin = new Thickness(4, 0, 4, 0), Cursor = Cursors.Hand,
                BorderThickness = new Thickness(1.5), BorderBrush = on ? Theme.Accent : Brushes.Transparent, Background = on ? Theme.Hex("#2A1A1B") : Brushes.Transparent };
            var t = Theme.T(cfg.Profiles[i].Name, 14, on ? Theme.Text : Theme.Muted, on ? FontWeights.SemiBold : FontWeights.Normal); b.Child = t;
            b.MouseLeftButtonUp += (o, e) => { Log.Info("Perfil", "Perfil ativo: " + cfg.Profiles[idx].Name); cfg.ActiveProfile = idx; Engine.StopAll(); RefreshProfiles(); SelectButton(sel); MarkDirty(); };
            profilesBar.Children.Add(b);
        }
    }
    public void RunSetup()
    {
        var w = new SetupWindow(cfg) { Owner = IsVisible ? this : null };
        w.ShowDialog(); SelectButton(sel); RefreshProfiles();
    }
    ButtonCfg Cur { get { return cfg.Buttons[sel]; } }

    void RefreshButtons()
    {
        buttonsPanel.Children.Clear();
        for (int i = 0; i < 4; i++)
        {
            int idx = i; var b = cfg.Buttons[i];
            var row = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(10), Margin = new Thickness(0, 0, 0, 8), Cursor = Cursors.Hand,
                Background = i == sel ? Theme.Hex("#3A1F20") : Theme.Card2, BorderBrush = i == sel ? Theme.Accent : Brushes.Transparent, BorderThickness = new Thickness(1.5) };
            var d = new DockPanel();
            var circ = new Border { Width = 38, Height = 38, CornerRadius = new CornerRadius(19), BorderBrush = Theme.Text, BorderThickness = new Thickness(1.5), Child = Theme.T(b.Name, 13, Theme.Text, FontWeights.SemiBold) };
            ((TextBlock)circ.Child).HorizontalAlignment = HorizontalAlignment.Center;
            d.Children.Add(circ);
            d.Children.Add(new TextBlock { Text = "▸", Foreground = Theme.Muted, Margin = new Thickness(10, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center, FontSize = 14 });
            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            string nm = string.IsNullOrWhiteSpace(b.MacroName) ? (b.Steps.Count > 0 ? "Macro sem nome" : "Sem macro") : b.MacroName;
            info.Children.Add(Theme.T(nm, 14, b.Steps.Count > 0 ? Theme.Text : Theme.Muted, FontWeights.SemiBold));
            info.Children.Add(Theme.T(Engine.CodeName(b.TriggerVk) + " · " + b.Steps.Count + " passos" + (b.Enabled ? "" : " · desativado"), 11.5, Theme.Muted));
            d.Children.Add(info);
            row.Child = d; row.MouseLeftButtonUp += (o, e) => SelectButton(idx);
            buttonsPanel.Children.Add(row);
        }
    }

    bool loading;
    void SelectButton(int i)
    {
        StopRecording(); sel = i; selStep = -1; loading = true;
        var b = Cur;
        editorTitle.Text = "Macro do " + b.Name;
        nameBox.Text = b.MacroName; btnEnabled.IsOn = b.Enabled;
        triggerText.Text = Engine.CodeName(b.TriggerVk) + "   (tecla que o Nexus envia)";
        interval.Value = Math.Max(1, b.IntervalMs); UpdateInterval(); SetMode(b.Mode, false);
        loading = false; RefreshButtons(); RefreshSteps();
    }
    void MarkDirty() { if (loading) return; Dirty = true; status.Text = "Alterações não salvas."; }
    void SetMode(int m) { SetMode(m, true); }
    void SetMode(int m, bool dirty)
    {
        Cur.Mode = m;
        for (int i = 0; i < 4; i++) { modeBtns[i].Background = i == m ? Theme.Accent : Theme.Card2; modeBtns[i].Tag = modeBtns[i].Background; }
        interval.IsEnabled = m != 0;
        if (m == 3 && Cur.Steps.Count == 0) status.Text = "Turbo: use + Botão do controle para escolher o botão que vai repetir."; UpdateInterval(); if (dirty) MarkDirty();
    }
    void UpdateInterval()
    {
        int v = Math.Max(1, Cur.IntervalMs);
        intervalText.Text = Cur.Mode == 0 ? "não se aplica" : v + " ms entre repetições";
    }

    void RefreshSteps(bool rebuildMs = true)
    {
        stepsPanel.Children.Clear();
        var steps = Cur.Steps;
        if (steps.Count == 0) { var e = Theme.T("Nenhum passo. Use ● Gravar ou os botões abaixo.", 13, Theme.Muted); e.Margin = new Thickness(10); stepsPanel.Children.Add(e); }
        for (int i = 0; i < steps.Count; i++)
        {
            int idx = i; var s = steps[i];
            var row = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 0, 0, 2), Cursor = Cursors.Hand,
                Background = i == selStep ? Theme.Hex("#3A1F20") : Brushes.Transparent };
            var d = new StackPanel { Orientation = Orientation.Horizontal };
            var num = Theme.T((i + 1).ToString(), 12, Theme.Muted); num.Width = 32; d.Children.Add(num);
            string icon, txt; Brush col;
            if (s.Kind == 0) { icon = "▼"; txt = "Pressiona  " + Engine.CodeName(s.Code); col = Theme.Text; }
            else if (s.Kind == 1) { icon = "▲"; txt = "Solta  " + Engine.CodeName(s.Code); col = Theme.Text; }
            else { icon = "⏱"; txt = "Espera  " + s.Ms + " ms"; col = Theme.Muted; }
            var ic = Theme.T(icon, 12, s.Kind == 2 ? Theme.Muted : Theme.Accent); ic.Width = 22; d.Children.Add(ic);
            d.Children.Add(Theme.T(txt, 13.5, col));
            row.Child = d;
            row.MouseLeftButtonUp += (o, e) => { selStep = idx; RefreshSteps(); };
            stepsPanel.Children.Add(row);
        }
        if (rebuildMs)
        {
            bool w = selStep >= 0 && selStep < steps.Count && steps[selStep].Kind == 2;
            msBox.IsEnabled = w; msBox.Text = w ? steps[selStep].Ms.ToString() : "";
        }
        RefreshButtons();
    }

    void Insert(Step s) { int at = selStep >= 0 ? selStep + 1 : Cur.Steps.Count; Cur.Steps.Insert(at, s); selStep = at; RefreshSteps(); MarkDirty(); }
    void AddTap(int code) { int at = selStep >= 0 ? selStep + 1 : Cur.Steps.Count; Cur.Steps.InsertRange(at, new[] { new Step(0, code, 0), new Step(2, 0, 30), new Step(1, code, 0) }); selStep = at + 2; RefreshSteps(); MarkDirty(); }
    void AddKey()
    {
        status.Text = "Pressione a tecla que a macro deve apertar...";
        Engine.CaptureKey = (vk, up) => Dispatcher.BeginInvoke((Action)(() => { AddTap(vk); status.Text = "Adicionado: " + Engine.CodeName(vk); }));
    }
    void AddPadButton()
    {
        status.Text = "Aperte no controle o botão que a macro deve apertar (A, B, gatilho, direção do analógico...)";
        Pad.CapturePad = code => Dispatcher.BeginInvoke((Action)(() => { AddTap(code); status.Text = "Adicionado: " + Engine.CodeName(code); }));
    }
    void DetectTrigger()
    {
        status.Text = "Aperte agora o botão " + Cur.Name + " no controle (ou a tecla desejada)...";
        var b = Cur;
        Engine.CaptureKey = (vk, up) => Dispatcher.BeginInvoke((Action)(() =>
        {
            foreach (var o in cfg.Buttons) if (o != b && o.TriggerVk == vk) { status.Text = "Essa tecla já é o gatilho do " + o.Name + "."; return; }
            b.TriggerVk = vk; SelectButton(sel); MarkDirty(); status.Text = "Gatilho do " + b.Name + ": " + Engine.CodeName(vk);
        }));
    }
    void Move(int d) { int i = selStep, j = i + d; var s = Cur.Steps; if (i < 0 || j < 0 || j >= s.Count) return; var t = s[i]; s[i] = s[j]; s[j] = t; selStep = j; RefreshSteps(); MarkDirty(); }
    void Remove() { if (selStep < 0 || selStep >= Cur.Steps.Count) return; Cur.Steps.RemoveAt(selStep); selStep = Math.Min(selStep, Cur.Steps.Count - 1); RefreshSteps(); MarkDirty(); }

    void ToggleRecord() { if (recording) StopRecording(); else StartRecording(); }
    void StartRecording()
    {
        Log.Info("Gravação", "Iniciada para " + Cur.Name);
        recording = true; recDown.Clear(); lastTick = 0;
        ((TextBlock)recBtn.Child).Text = "■ Parar"; recBtn.Background = Theme.Accent; recBtn.Tag = Theme.Accent;
        recLabel.Text = "Gravando… faça a sequência (os passos entram no fim da lista).";
        var target = Cur;
        Engine.Recorder = (code, up, tick) => Dispatcher.BeginInvoke((Action)(() =>
        {
            if (!recording) return;
            if (!up) { if (recDown.ContainsKey(code)) return; recDown[code] = tick; } else { if (!recDown.ContainsKey(code)) return; recDown.Remove(code); }
            if (lastTick != 0) { int dt = Math.Max(10, tick - lastTick); target.Steps.Add(new Step(2, 0, dt)); }
            target.Steps.Add(new Step(up ? 1 : 0, code, 0)); lastTick = tick; selStep = -1; RefreshSteps(); MarkDirty();
        }));
    }
    void StopRecording()
    {
        if (!recording) return;
        recording = false; Engine.Recorder = null; Log.Info("Gravação", "Parada; " + Cur.Steps.Count + " passos");
        foreach (var c in recDown.Keys.ToList()) Cur.Steps.Add(new Step(1, c, 0)); // fecha teclas que ficaram pressionadas
        recDown.Clear();
        ((TextBlock)recBtn.Child).Text = "● Gravar"; recBtn.Background = Theme.Card2; recBtn.Tag = null;
        recLabel.Text = ""; RefreshSteps();
    }
    void TestMacro()
    {
        var b = Cur; status.Text = "Executando em 2 s — clique na janela onde quer testar (ex.: Bloco de Notas).";
        var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        t.Tick += (o, e) => { t.Stop(); Log.Info("Teste", "Executando macro de teste do " + b.Name); Engine.TestRun(b); status.Text = "Macro de teste executada."; };
        t.Start();
    }
    void SaveAll()
    {
        StopRecording();
        try { cfg.Save(); Dirty = false; status.Text = "Salvo."; Log.Info("Config", "Configuração salva em " + Config.FilePath + " (perfil ativo " + (cfg.ActiveProfile + 1) + ")"); }
        catch (Exception ex) { status.Text = "Erro ao salvar: " + ex.Message; Log.Error("Config", ex); }
    }

    // Bandeja
    WF.ToolStripMenuItem trayActive;
    void SetupTray()
    {
        tray = new WF.NotifyIcon { Icon = MakeTrayIcon(), Text = "GameSir Macros", Visible = true };
        var menu = new WF.ContextMenuStrip();
        menu.Items.Add("Abrir", null, (o, e) => ShowMain());
        trayActive = new WF.ToolStripMenuItem("Macros ativas") { Checked = cfg.Enabled, CheckOnClick = true };
        trayActive.CheckedChanged += (o, e) => { cfg.Enabled = trayActive.Checked; globalToggle.IsOn = cfg.Enabled; if (!cfg.Enabled) Engine.StopAll(); };
        menu.Items.Add(trayActive);
        menu.Items.Add("Sair", null, (o, e) => Quit());
        tray.ContextMenuStrip = menu;
        tray.DoubleClick += (o, e) => ShowMain();
    }
    void UpdateTrayCheck() { if (trayActive != null) trayActive.Checked = cfg.Enabled; }
    public void ShowMain() { Show(); if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal; Activate(); }
    void Quit()
    {
        if (Dirty && MessageBox.Show(this, "Salvar as alterações antes de sair?", "GameSir Macros", MessageBoxButton.YesNo) == MessageBoxResult.Yes) SaveAll();
        Log.Info("App", "Saindo"); reallyClose = true; tray.Visible = false; tray.Dispose(); Engine.Stop(); Application.Current.Shutdown();
    }

    static System.Drawing.Icon MakeTrayIcon()
    {
        var bmp = new System.Drawing.Bitmap(32, 32);
        using (var g = System.Drawing.Graphics.FromImage(bmp))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.FillEllipse(new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(232, 54, 60)), 1, 1, 30, 30);
            using (var f = new System.Drawing.Font("Segoe UI", 15, System.Drawing.FontStyle.Bold))
            { var sf = new System.Drawing.StringFormat { Alignment = System.Drawing.StringAlignment.Center, LineAlignment = System.Drawing.StringAlignment.Center }; g.DrawString("G", f, System.Drawing.Brushes.White, new System.Drawing.RectangleF(0, 1, 32, 32), sf); }
        }
        return System.Drawing.Icon.FromHandle(bmp.GetHicon());
    }
    static ImageSource MakeIconImage()
    {
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawEllipse(Theme.Accent, null, new Point(32, 32), 31, 31);
            var ft = new FormattedText("G", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(Theme.Font, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal), 38, Brushes.White);
            dc.DrawText(ft, new Point(32 - ft.Width / 2, 32 - ft.Height / 2));
        }
        var rt = new RenderTargetBitmap(64, 64, 96, 96, PixelFormats.Pbgra32); rt.Render(dv); return rt;
    }
}

public static class Autostart
{
    const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run", Name = "GameSirMacros";
    public static bool Get() { using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Key)) return k != null && k.GetValue(Name) != null; }
    public static void Set(bool on)
    {
        using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(Key))
        { if (on) k.SetValue(Name, "\"" + System.Reflection.Assembly.GetExecutingAssembly().Location + "\" --minimizado"); else k.DeleteValue(Name, false); }
    }
}

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        Log.Start();
        Log.Info("App", "Iniciando, argumentos: [" + string.Join(" ", args) + "]");
        if (args.Length > 0 && args[0] == "--vigemtest") return Pad.VirtualSelfTest(args[1]);
        if (args.Length > 0 && args[0] == "--selftest") return SelfTest(args.Length > 1 ? args[1] : "selftest.txt");
        if (args.Length > 0 && args[0] == "--shot") return Shot(args[1]);
        if (args.Length > 0 && args[0] == "--shotsetup") return ShotSetup(args[1], int.Parse(args[2]));
        bool created;
        using (var mtx = new Mutex(true, "GameSirMacros_single", out created))
        {
            if (!created) { Log.Warn("App", "Já existe uma instância aberta"); MessageBox.Show("O GameSir Macros já está aberto (veja o ícone perto do relógio).", "GameSir Macros"); return 0; }
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.DispatcherUnhandledException += (o, e) => { Log.Error("UI", e.Exception); e.Handled = true; MessageBox.Show("Ocorreu um erro e foi registrado no log:\n" + e.Exception.Message, "GameSir Macros"); };
            foreach (var l in Log.EnvironmentReport().Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries)) Log.Info("Ambiente", l);
            var cfgLoaded = Config.Load();
            Log.Info("Config", (System.IO.File.Exists(Config.FilePath) ? "Carregada de " + Config.FilePath : "Padrão (sem arquivo)") + "; perfis " + cfgLoaded.Profiles.Count + ", setup concluído: " + cfgLoaded.SetupDone);
            var w = new MainWindow(cfgLoaded);
            Engine.Start();
            Pad.VirtualWanted = Engine.Cfg.VirtualPad && Pad.DriverInstalled();
            Pad.Start();
            if (!(args.Length > 0 && args[0] == "--minimizado")) { w.Show(); if (!Engine.Cfg.SetupDone) w.RunSetup(); }
            app.Run();
        }
        return 0;
    }

    static int ShotSetup(string path, int page)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var w = new SetupWindow(Config.Default()) { Left = -3000, Top = 0, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual };
        w.Show();
        var go = typeof(SetupWindow).GetMethod("Go", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        go.Invoke(w, new object[] { page });
        w.Dispatcher.BeginInvoke((Action)(() =>
        {
            var el = (FrameworkElement)w.Content; var g = new Border { Background = Theme.Bg, Child = null };
            var rt = new RenderTargetBitmap((int)w.ActualWidth, (int)w.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            var dv = new DrawingVisual(); using (var dc = dv.RenderOpen()) { dc.DrawRectangle(Theme.Bg, null, new Rect(0, 0, w.ActualWidth, w.ActualHeight)); dc.DrawRectangle(new VisualBrush(el), null, new Rect(36, 30, el.ActualWidth, el.ActualHeight)); }
            rt.Render(dv);
            var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(rt));
            using (var f = File.Create(path)) enc.Save(f);
            Environment.Exit(0);
        }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        app.Run(); return 0;
    }
    // Captura de tela da interface (para conferência)
    static int Shot(string path)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var c = Config.Default();
        c.Buttons[0].MacroName = "Pulo + agachar"; c.Buttons[0].Mode = 0;
        c.Buttons[0].Steps.AddRange(new[] { new Step(0, 0x2001, 0), new Step(2, 0, 40), new Step(1, 0x2001, 0), new Step(2, 0, 120), new Step(0, 0x2002, 0), new Step(2, 0, 30), new Step(1, 0x2002, 0) });
        c.Buttons[2].MacroName = "Turbo tiro"; c.Buttons[2].Mode = 3; c.Buttons[2].IntervalMs = 40;
        c.Buttons[2].Steps.AddRange(new[] { new Step(0, 0x2011, 0), new Step(2, 0, 20), new Step(1, 0x2011, 0) });
        var w = new MainWindow(c) { Left = -3000, Top = 0, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual };
        w.Show();
        w.Dispatcher.BeginInvoke((Action)(() =>
        {
            var el = (FrameworkElement)w.Content;
            var rt = new RenderTargetBitmap((int)el.ActualWidth, (int)el.ActualHeight, 96, 96, PixelFormats.Pbgra32); rt.Render(el);
            var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(rt));
            using (var f = File.Create(path)) enc.Save(f);
            Environment.Exit(0);
        }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        app.Run();
        return 0;
    }

    // Autoteste do motor: gatilho simulado (Num /) -> macro envia F24 (tecla inofensiva) e o hook conta.
    static int SelfTest(string outPath)
    {
        var log = new List<string>();
        var c = Config.Default();
        var b = c.Buttons[0];
        b.Steps.AddRange(new[] { new Step(0, 0x87, 0), new Step(2, 0, 10), new Step(1, 0x87, 0) });
        Engine.Cfg = c; Engine.AllowTestTriggers = true;
        var trig = new KeyboardMouseOutput { ExtraInfo = Engine.TestMarker };
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        Engine.Start();
        var th = new Thread(() =>
        {
            Thread.Sleep(300);
            b.Mode = 0; Engine.OwnEventsSeen = 0;
            trig.Down(0x6F); Thread.Sleep(30); trig.Up(0x6F); Thread.Sleep(400);
            int once = Engine.OwnEventsSeen; log.Add("Modo 'uma vez': eventos da macro = " + once + " (esperado 2)");
            b.Mode = 1; b.IntervalMs = 20; Engine.OwnEventsSeen = 0;
            trig.Down(0x6F); Thread.Sleep(300); trig.Up(0x6F); Thread.Sleep(200);
            int hold = Engine.OwnEventsSeen; log.Add("Modo 'repetir enquanto segura' (300 ms): eventos = " + hold + " (esperado >= 8)");
            int after = Engine.OwnEventsSeen; Thread.Sleep(200);
            log.Add("Parou ao soltar: " + (Engine.OwnEventsSeen == after ? "sim" : "NÃO"));
            b.Mode = 2; Engine.OwnEventsSeen = 0;
            trig.Down(0x6F); trig.Up(0x6F); Thread.Sleep(250); trig.Down(0x6F); trig.Up(0x6F); Thread.Sleep(150);
            int tog = Engine.OwnEventsSeen; Thread.Sleep(200);
            log.Add("Modo 'liga/desliga': eventos = " + tog + ", parou no 2º toque: " + (Engine.OwnEventsSeen == tog ? "sim" : "NÃO"));
            bool ok = once == 2 && hold >= 8 && Engine.OwnEventsSeen == tog && tog >= 4;
            log.Add(ok ? "RESULTADO: OK" : "RESULTADO: FALHOU");
            File.WriteAllLines(outPath, log);
            Engine.Stop();
            Environment.Exit(ok ? 0 : 1);
        }) { IsBackground = true };
        th.Start();
        app.Run();
        return 0;
    }
}



