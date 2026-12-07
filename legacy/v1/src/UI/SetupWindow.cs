// Assistente de primeira configuração: controle, driver do controle virtual, mapeamento no Nexus, HidHide (opcional).
using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

public class SetupWindow : Window
{
    readonly Config cfg; int page;
    readonly ContentControl body = new ContentControl();
    readonly StackPanel dots = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
    Border next, back; TextBlock nextText;
    readonly System.Windows.Threading.DispatcherTimer timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
    Action tick;
    const int Pages = 5;

    public SetupWindow(Config c)
    {
        cfg = c; Title = "GameSir Macros — Configuração"; Width = 640; Height = 520; ResizeMode = ResizeMode.NoResize;
        Background = Theme.Bg; FontFamily = Theme.Font; WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var root = new DockPanel { Margin = new Thickness(36, 30, 36, 26) };
        var nav = new DockPanel { Margin = new Thickness(0, 18, 0, 0) }; DockPanel.SetDock(nav, Dock.Bottom);
        back = Theme.Btn("Voltar", () => Go(page - 1)); back.Margin = new Thickness(0); DockPanel.SetDock(back, Dock.Left); nav.Children.Add(back);
        next = Theme.Btn("Continuar", () => Go(page + 1), true, 140); next.Margin = new Thickness(0); DockPanel.SetDock(next, Dock.Right); nav.Children.Add(next);
        nextText = (TextBlock)next.Child;
        nav.Children.Add(dots);
        root.Children.Add(nav);
        root.Children.Add(body);
        Content = root;
        timer.Tick += (o, e) => { if (tick != null) tick(); };
        timer.Start();
        Closed += (o, e) => { timer.Stop(); Engine.CaptureKey = null; };
        Go(0);
    }

    void Go(int p)
    {
        if (p >= Pages) { Log.Info("Setup", "Configuração guiada concluída"); cfg.SetupDone = true; try { cfg.Save(); } catch { } DialogResult = true; return; }
        if (p < 0) return;
        page = p; tick = null; Engine.CaptureKey = null; Log.Info("Setup", "Página " + (p + 1) + "/" + Pages);
        back.Visibility = p == 0 ? Visibility.Hidden : Visibility.Visible;
        nextText.Text = p == Pages - 1 ? "Concluir" : "Continuar";
        dots.Children.Clear();
        for (int i = 0; i < Pages; i++) dots.Children.Add(new Border { Width = i == p ? 22 : 8, Height = 8, CornerRadius = new CornerRadius(4), Margin = new Thickness(3, 0, 3, 0), Background = i == p ? Theme.Accent : Theme.Off });
        switch (p)
        {
            case 0: PageController(); break;
            case 1: PageDriver(); break;
            case 2: PageMapping(); break;
            case 3: PageHide(); break;
            case 4: PageDone(); break;
        }
    }

    static StackPanel Page(string title, string sub)
    {
        var sp = new StackPanel();
        sp.Children.Add(Theme.T(title, 24, Theme.Text, FontWeights.SemiBold));
        var s = new TextBlock { Text = sub, TextWrapping = TextWrapping.Wrap, Foreground = Theme.Muted, FontSize = 14, FontFamily = Theme.Font, Margin = new Thickness(0, 8, 0, 24), LineHeight = 21 };
        sp.Children.Add(s);
        return sp;
    }
    static Border StatusRow(out TextBlock icon, out TextBlock text)
    {
        var b = new Border { Background = Theme.Card, CornerRadius = new CornerRadius(12), Padding = new Thickness(18, 14, 18, 14), Margin = new Thickness(0, 0, 0, 12) };
        var d = new DockPanel();
        icon = Theme.T("…", 18, Theme.Muted, FontWeights.Bold); icon.Width = 32; d.Children.Add(icon);
        text = Theme.T("", 14); text.TextWrapping = TextWrapping.Wrap; d.Children.Add(text);
        b.Child = d; return b;
    }
    static void SetOk(TextBlock icon, bool ok, bool warn = false) { icon.Text = ok ? "✓" : (warn ? "!" : "✕"); icon.Foreground = ok ? Theme.Green : (warn ? Theme.Hex("#E8A33C") : Theme.Accent); }

    void PageController()
    {
        var sp = Page("Bem-vindo", "Vamos deixar tudo pronto em poucos passos. Nada é gravado no seu controle.");
        TextBlock i1, t1; sp.Children.Add(StatusRow(out i1, out t1));
        body.Content = sp;
        tick = () =>
        {
            bool ok = Pad.PhysSlot >= 0;
            SetOk(i1, ok, !ok);
            t1.Text = ok ? "Controle detectado (jogador " + (Pad.PhysSlot + 1) + ")." : "Conecte o controle (cabo ou receptor) e ligue-o.";
        };
        tick();
    }

    void PageDriver()
    {
        var sp = Page("Controle virtual", "Para a macro apertar botões do controle, o app cria um controle Xbox virtual. Isso usa o driver gratuito ViGEmBus.");
        TextBlock i1, t1; sp.Children.Add(StatusRow(out i1, out t1));
        var bar = new ProgressBar { Height = 6, Margin = new Thickness(0, 4, 0, 12), Foreground = Theme.Accent, Background = Theme.Card2, BorderThickness = new Thickness(0), Visibility = Visibility.Collapsed };
        sp.Children.Add(bar);
        var install = Theme.Btn("Instalar ViGEmBus", null, true, 200); sp.Children.Add(install);
        bool busy = false;
        install.MouseLeftButtonUp += (o, e) =>
        {
            if (busy) return;
            if (MessageBox.Show(this, "Vou baixar o instalador oficial do ViGEmBus (github.com/nefarius/ViGEmBus), conferir a assinatura digital e abrir a instalação. O Windows vai pedir permissão de administrador.\n\nContinuar?", "Instalar driver", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            busy = true; bar.Visibility = Visibility.Visible;
            InstallAsync(Drivers.ViGEmRepo, "Nefarius", bar, t1, () => { busy = false; if (Drivers.ViGEmInstalled()) { cfg.VirtualPad = true; Pad.VirtualWanted = true; } });
        };
        body.Content = sp;
        tick = () =>
        {
            if (busy) return;
            bool ok = Drivers.ViGEmInstalled();
            SetOk(i1, ok, !ok); t1.Text = ok ? "ViGEmBus instalado." : "ViGEmBus não está instalado.";
            install.Visibility = ok ? Visibility.Collapsed : Visibility.Visible;
            if (ok && !Pad.VirtualWanted && cfg.VirtualPad) Pad.VirtualWanted = true;
        };
        tick();
    }

    void InstallAsync(string repo, string publisher, ProgressBar bar, TextBlock status, Action done)
    {
        Action<string> say = m => Dispatcher.BeginInvoke((Action)(() => status.Text = m));
        new Thread(() =>
        {
            try
            {
                say("Procurando a versão mais recente…");
                var url = Drivers.LatestInstallerUrl(repo);
                say("Baixando " + System.IO.Path.GetFileName(url) + "…");
                var file = Drivers.Download(url, pct => Dispatcher.BeginInvoke((Action)(() => bar.Value = pct)));
                say("Conferindo assinatura digital…");
                var signer = Drivers.VerifySignature(file, publisher);
                say("Assinado por " + signer + ". Abrindo o instalador…");
                Drivers.RunElevated(file);
                say("Instalação finalizada.");
            }
            catch (Exception ex) { Log.Error("Setup", ex); say("Não foi possível instalar: " + (ex.InnerException ?? ex).Message); }
            finally { Dispatcher.BeginInvoke((Action)(() => { bar.Visibility = Visibility.Collapsed; done(); })); }
        }) { IsBackground = true }.Start();
    }

    void PageMapping()
    {
        var sp = Page("Botões traseiros", "No GameSir Nexus, em Buttons, mapeie L4, L5, R4 e R5 para teclas do teclado numérico (Num /  Num *  Num -  Num +). Salve, feche o Nexus e aperte cada botão abaixo.");
        var open = Theme.Btn("Abrir GameSir Nexus", Drivers.OpenNexus); open.HorizontalAlignment = HorizontalAlignment.Left; sp.Children.Add(open);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 18, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
        var circles = new Border[4]; var labels = new TextBlock[4];
        for (int i = 0; i < 4; i++)
        {
            var st = new StackPanel { Margin = new Thickness(14, 0, 14, 0) };
            circles[i] = new Border { Width = 64, Height = 64, CornerRadius = new CornerRadius(32), BorderThickness = new Thickness(2), BorderBrush = Theme.Off, Background = Theme.Card,
                Child = new TextBlock { Text = cfg.Buttons[i].Name, FontSize = 17, FontWeight = FontWeights.SemiBold, Foreground = Theme.Text, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
            labels[i] = Theme.T("", 12, Theme.Muted); labels[i].HorizontalAlignment = HorizontalAlignment.Center; labels[i].Margin = new Thickness(0, 8, 0, 0);
            st.Children.Add(circles[i]); st.Children.Add(labels[i]); row.Children.Add(st);
        }
        sp.Children.Add(row);
        var hint = Theme.T("", 14, Theme.Text); hint.HorizontalAlignment = HorizontalAlignment.Center; hint.Margin = new Thickness(0, 22, 0, 0); sp.Children.Add(hint);
        body.Content = sp;

        int cur = 0;
        Action ask = null;
        ask = () =>
        {
            for (int i = 0; i < 4; i++) circles[i].BorderBrush = i < cur ? Theme.Green : (i == cur ? Theme.Accent : Theme.Off);
            if (cur >= 4) { hint.Text = "Tudo certo! Os 4 botões estão funcionando."; return; }
            hint.Text = "Aperte o " + cfg.Buttons[cur].Name + " no controle…";
            Engine.CaptureKey = (vk, up) => Dispatcher.BeginInvoke((Action)(() =>
            {
                for (int j = 0; j < cur; j++) if (cfg.Buttons[j].TriggerVk == vk) { hint.Text = "Essa tecla já é do " + cfg.Buttons[j].Name + ". Confira o mapeamento no Nexus."; ask(); return; }
                foreach (var p in cfg.Profiles) p.Buttons[cur].TriggerVk = vk;
                Log.Info("Setup", "Mapeamento confirmado: " + cfg.Buttons[cur].Name + " = " + Engine.CodeName(vk));
                labels[cur].Text = Engine.CodeName(vk);
                cur++; ask();
            }));
        };
        var redo = Theme.Btn("Refazer", () => { cur = 0; foreach (var l in labels) l.Text = ""; ask(); }); redo.HorizontalAlignment = HorizontalAlignment.Center; redo.Margin = new Thickness(0, 14, 0, 0);
        sp.Children.Add(redo);
        ask();
    }

    void PageHide()
    {
        var sp = Page("Ocultar o controle físico (opcional)", "Alguns jogos leem só o primeiro controle e ignoram o virtual. O HidHide esconde o controle físico dos jogos. Pule se o jogo já funcionar.");
        TextBlock i1, t1; sp.Children.Add(StatusRow(out i1, out t1));
        var bar = new ProgressBar { Height = 6, Margin = new Thickness(0, 4, 0, 12), Foreground = Theme.Accent, Background = Theme.Card2, BorderThickness = new Thickness(0), Visibility = Visibility.Collapsed };
        sp.Children.Add(bar);
        var btns = new StackPanel { Orientation = Orientation.Horizontal };
        var install = Theme.Btn("Instalar HidHide", null, true, 180); btns.Children.Add(install);
        var conf = Theme.Btn("Abrir configuração do HidHide", () => { var c = Drivers.HidHideClient(); if (c != null) System.Diagnostics.Process.Start(c); });
        btns.Children.Add(conf); sp.Children.Add(btns);
        var tip = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Theme.Muted, FontSize = 12.5, FontFamily = Theme.Font, Margin = new Thickness(0, 12, 0, 0),
            Text = "Na configuração do HidHide: adicione o GameSirMacros.exe em Applications e marque o controle em Devices." };
        sp.Children.Add(tip);
        bool busy = false;
        install.MouseLeftButtonUp += (o, e) =>
        {
            if (busy) return;
            if (MessageBox.Show(this, "Vou baixar o instalador oficial do HidHide (github.com/nefarius/HidHide), conferir a assinatura digital e abrir a instalação. O Windows vai pedir permissão de administrador e pode pedir para reiniciar.\n\nContinuar?", "Instalar HidHide", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            busy = true; bar.Visibility = Visibility.Visible;
            InstallAsync(Drivers.HidHideRepo, "Nefarius", bar, t1, () => busy = false);
        };
        body.Content = sp;
        tick = () =>
        {
            if (busy) return;
            bool ok = Drivers.HidHideInstalled();
            SetOk(i1, ok, true); t1.Text = ok ? "HidHide instalado." : "HidHide não instalado (opcional).";
            install.Visibility = ok ? Visibility.Collapsed : Visibility.Visible;
            conf.Visibility = ok && Drivers.HidHideClient() != null ? Visibility.Visible : Visibility.Collapsed;
            tip.Visibility = conf.Visibility;
        };
        tick();
    }

    void PageDone()
    {
        var sp = Page("Pronto!", "Escolha um botão traseiro, monte ou grave a macro e salve. O app fica perto do relógio do Windows.");
        TextBlock a, at, b, bt, c, ct;
        sp.Children.Add(StatusRow(out a, out at)); sp.Children.Add(StatusRow(out b, out bt)); sp.Children.Add(StatusRow(out c, out ct));
        body.Content = sp;
        tick = () =>
        {
            SetOk(a, Pad.PhysSlot >= 0, true); at.Text = Pad.PhysSlot >= 0 ? "Controle conectado" : "Controle não detectado";
            bool v = Drivers.ViGEmInstalled(); SetOk(b, v, true); bt.Text = v ? "Controle virtual disponível" : "Sem controle virtual (macros só de teclado/mouse)";
            bool m = true; foreach (var x in cfg.Buttons) if (x.TriggerVk == 0) m = false;
            SetOk(c, m, true); ct.Text = "Botões traseiros: " + string.Join("  ", cfg.Buttons.ConvertAll(x => x.Name + " ▸ " + Engine.CodeName(x.TriggerVk)));
        };
        tick();
    }
}

