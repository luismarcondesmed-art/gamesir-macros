using System.Drawing;
using System.Windows.Forms;

namespace NativeProbe;

/// <summary>
/// The probe's own window. Windows.Gaming.Input (and GameInput by default) only deliver controller
/// input to the process that owns the foreground window, so the readings need this window in focus.
/// </summary>
sealed class ProbeWindow
{
    Form? form;
    TextBox? box;
    readonly ManualResetEventSlim ready = new(), closed = new();

    public static ProbeWindow Start()
    {
        var w = new ProbeWindow();
        var t = new Thread(w.Run) { IsBackground = true, Name = "ProbeWindow" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        w.ready.Wait();
        return w;
    }

    void Run()
    {
        Application.EnableVisualStyles();
        form = new Form
        {
            Text = "GameSir Macros - sonda nativa (deixe esta janela em foco)",
            Width = 980, Height = 640, StartPosition = FormStartPosition.CenterScreen,
            BackColor = Color.FromArgb(18, 18, 18), TopMost = true,
        };
        box = new TextBox
        {
            Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(18, 18, 18), ForeColor = Color.Gainsboro, BorderStyle = BorderStyle.None,
            Font = new Font("Consolas", 10.5f),
        };
        form.Controls.Add(box);
        form.Shown += (_, _) => { form.Activate(); ready.Set(); };
        form.FormClosed += (_, _) => closed.Set();
        Application.Run(form);
        closed.Set();
    }

    public void Append(string line)
    {
        var b = box;
        if (b is null || b.IsDisposed) return;
        try { b.BeginInvoke(() => { b.AppendText(line + Environment.NewLine); }); } catch { }
    }

    public void WaitClosed() => closed.Wait();
}
