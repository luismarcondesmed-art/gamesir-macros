// Visualizador de log ao vivo, com filtro por nível, pasta de logs e exportação de diagnóstico.
using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

public class LogWindow : Window
{
    readonly TextBox box;
    string filter = "";
    readonly Border[] filters = new Border[4];
    readonly Action<string> onAdded;

    public LogWindow()
    {
        Title = "GameSir Macros — Logs"; Width = 980; Height = 600; Background = Theme.Bg; FontFamily = Theme.Font;
        var root = new DockPanel { Margin = new Thickness(18) };
        var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 12) }; DockPanel.SetDock(bar, Dock.Top);
        var right = new StackPanel { Orientation = Orientation.Horizontal }; DockPanel.SetDock(right, Dock.Right);
        right.Children.Add(Theme.Btn("Abrir pasta", Log.OpenFolder));
        right.Children.Add(Theme.Btn("Exportar diagnóstico", () =>
        {
            try { var z = Log.ExportDiagnostics(); MessageBox.Show(this, "Diagnóstico salvo na Área de Trabalho:\n" + System.IO.Path.GetFileName(z), "GameSir Macros"); }
            catch (Exception ex) { Log.Error("Log", ex); MessageBox.Show(this, "Falha ao exportar: " + ex.Message, "GameSir Macros"); }
        }, true));
        bar.Children.Add(right);
        var left = new StackPanel { Orientation = Orientation.Horizontal };
        string[] names = { "Tudo", "Info", "Avisos", "Erros" }; string[] keys = { "", "[INF]", "[WRN]", "[ERR]" };
        for (int i = 0; i < 4; i++) { int k = i; filters[i] = Theme.Btn(names[i], () => SetFilter(k, keys[k])); left.Children.Add(filters[i]); }
        bar.Children.Add(left);
        root.Children.Add(bar);
        box = new TextBox { IsReadOnly = true, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12, Background = Theme.Hex("#101010"), Foreground = Theme.Text,
            BorderThickness = new Thickness(0), Padding = new Thickness(10), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, TextWrapping = TextWrapping.NoWrap };
        root.Children.Add(new Border { CornerRadius = new CornerRadius(10), Background = Theme.Hex("#101010"), Padding = new Thickness(2), Child = box });
        Content = root;
        onAdded = line => Dispatcher.BeginInvoke((Action)(() => { if (Match(line)) { box.AppendText(line + "\n"); box.ScrollToEnd(); } }));
        Log.Added += onAdded;
        Closed += (o, e) => Log.Added -= onAdded;
        SetFilter(0, "");
    }

    bool Match(string l) { return filter == "" || l.Contains(filter) || (filter == "[INF]" && (l.Contains("[WRN]") || l.Contains("[ERR]"))); }

    void SetFilter(int i, string key)
    {
        filter = key;
        for (int j = 0; j < 4; j++) { filters[j].Background = j == i ? Theme.Accent : Theme.Card2; filters[j].Tag = filters[j].Background; }
        string[] lines; lock (Log.Recent) lines = Log.Recent.ToArray();
        box.Text = string.Join("\n", lines.Where(Match)) + "\n"; box.ScrollToEnd();
    }
}
