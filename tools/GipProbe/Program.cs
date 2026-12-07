// Read-only GIP probe. Registers a custom controller factory (Windows.Gaming.Input.Custom), the same path
// GameSir Nexus uses, and logs every GIP message the controller sends. It never calls SendMessage, so it
// cannot change anything on the controller. Output: gip_leitura.txt next to the exe.
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;
using Windows.Gaming.Input;
using Windows.Gaming.Input.Custom;

namespace GipProbe;

public sealed class Sink : IGipGameControllerInputSink, IGameController, IGameControllerBatteryInfo
{
    public event Windows.Foundation.TypedEventHandler<IGameController, Headset> HeadsetConnected { add { } remove { } }
    public event Windows.Foundation.TypedEventHandler<IGameController, Headset> HeadsetDisconnected { add { } remove { } }
    public event Windows.Foundation.TypedEventHandler<IGameController, Windows.System.UserChangedEventArgs> UserChanged { add { } remove { } }
    public Headset Headset => null;
    public bool IsWireless => Program.Pid == 0x109C;
    public Windows.System.User User => null;
    public Windows.Devices.Power.BatteryReport TryGetBatteryReport() => null;

    public static int Total, Input, Resumed, Changes;
    public static readonly ConcurrentDictionary<string, int> Kinds = new();
    static byte[] last;
    static readonly int[] changeCount = new int[256];

    public void OnInputResumed(ulong t) { Interlocked.Increment(ref Resumed); Program.Log("InputResumed"); }
    public void OnInputSuspended(ulong t) => Program.Log("InputSuspended");
    public void OnKeyReceived(ulong t, byte keyCode, bool isPressed) => Program.Log($"KEY 0x{keyCode:X2} {(isPressed ? "down" : "up")}");

    public void OnMessageReceived(ulong t, GipMessageClass cls, byte id, byte seq, byte[] buf)
    {
        buf ??= Array.Empty<byte>();
        Interlocked.Increment(ref Total);
        string k = $"{cls}/0x{id:X2}";
        int n = Kinds.AddOrUpdate(k, 1, (_, v) => v + 1);
        if (id != 0x20)
        {
            if (n <= 30) Program.Log($"MSG {k} len={buf.Length}: {Hex(buf)}");
            return;
        }
        Interlocked.Increment(ref Input);
        lock (changeCount)
        {
            if (last == null || last.Length != buf.Length) { Program.Log($"INPUT len={buf.Length}: {Hex(buf)}"); last = (byte[])buf.Clone(); return; }
            var diff = new StringBuilder();
            for (int i = 0; i < buf.Length; i++)
            {
                if (buf[i] == last[i]) continue;
                changeCount[i]++;
                // bytes 2..13 are triggers and sticks in the standard GIP report: noisy, only shown in the full dump.
                if (i >= 2 && i <= 13) continue;
                diff.Append($" [{i}] {last[i]:X2}->{buf[i]:X2}");
            }
            if (diff.Length > 0)
            {
                Interlocked.Increment(ref Changes);
                Program.Log($"MUDOU{diff} | {Hex(buf)}");
                Program.Status($"Mudança vista: {diff}");
            }
            last = (byte[])buf.Clone();
        }
    }

    public static string Summary()
    {
        lock (changeCount)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < changeCount.Length; i++) if (changeCount[i] > 0) sb.Append($" [{i}]x{changeCount[i]}");
            return sb.ToString();
        }
    }

    static string Hex(byte[] b) => BitConverter.ToString(b).Replace("-", " ");
}

public sealed class Factory : ICustomGameControllerFactory
{
    public static int Creates, Added;
    public object CreateGameController(IGameControllerProvider provider)
    {
        Interlocked.Increment(ref Creates);
        try
        {
            Program.Log($"CreateGameController {provider.GetType().Name} VID=0x{provider.HardwareVendorId:X4} PID=0x{provider.HardwareProductId:X4} conectado={provider.IsConnected}");
            if (provider.HardwareVendorId == 0x3537) Program.Pid = provider.HardwareProductId;
        }
        catch (Exception e) { Program.Log("provider: " + e.Message); }
        return new Sink();
    }
    public void OnGameControllerAdded(IGameController value) { Interlocked.Increment(ref Added); Program.Log("OnGameControllerAdded"); }
    public void OnGameControllerRemoved(IGameController value) => Program.Log("OnGameControllerRemoved");
}

public static class Program
{
    public static ushort Pid;
    static StreamWriter log;
    static Form win; static Label lbl;
    static readonly object logGate = new();

    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);

    public static void Log(string s)
    {
        lock (logGate) log?.WriteLine($"{DateTime.Now:HH:mm:ss.fff} {s}");
    }

    public static void Status(string s)
    {
        try { lbl?.BeginInvoke(() => lbl.Text = "Aperte L4, L5, R4 e R5, um de cada vez, devagar.\n\n" + s); } catch { }
    }

    [MTAThread]
    public static int Main()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "gip_leitura.txt");
        log = new StreamWriter(path, false, new UTF8Encoding(false)) { AutoFlush = true };
        Log($"GipProbe PID {Environment.ProcessId}");
        try { Log("Pacote: " + Windows.ApplicationModel.Package.Current.Id.FullName); } catch (Exception e) { Log("SEM identidade de pacote: " + e.Message); }

        var ready = new ManualResetEventSlim();
        var ui = new Thread(() =>
        {
            ApplicationConfiguration.Initialize();
            win = new Form { Text = "GameSir - leitura GIP (só leitura)", Width = 640, Height = 220, TopMost = true, StartPosition = FormStartPosition.CenterScreen };
            lbl = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Font = new Font("Segoe UI", 11),
                Text = "Aperte L4, L5, R4 e R5, um de cada vez, devagar.\nMantenha esta janela em foco. Ela fecha sozinha em 90 s." };
            win.Controls.Add(lbl);
            win.Shown += (_, _) => { win.Activate(); SetForegroundWindow(win.Handle); ready.Set(); };
            Application.Run(win);
        });
        ui.SetApartmentState(ApartmentState.STA); ui.IsBackground = true; ui.Start();
        ready.Wait(5000);

        var f = new Factory();
        foreach (var g in new[] { "B8F31FE7-7386-40E9-A9F8-2F21263ACFB7", "082E402C-07DF-45E1-A5AB-A3127AF197B5" })
            try { GameControllerFactoryManager.RegisterCustomFactoryForGipInterface(f, new Guid(g)); Log("registrado GIP " + g); } catch (Exception e) { Log($"GIP {g}: {e.Message}"); }
        foreach (ushort pid in new ushort[] { 0x109B, 0x109C })
            try { GameControllerFactoryManager.RegisterCustomFactoryForHardwareId(f, 0x3537, pid); Log($"registrado HWID 3537:{pid:X4}"); } catch (Exception e) { Log($"HWID {pid:X4}: {e.Message}"); }

        var sw = System.Diagnostics.Stopwatch.StartNew();
        int lastTick = -1;
        while (sw.Elapsed.TotalSeconds < 90 && ui.IsAlive)
        {
            Thread.Sleep(250);
            int s = (int)sw.Elapsed.TotalSeconds;
            if (s % 5 == 0 && s != lastTick)
            {
                lastTick = s;
                Log($"t={s}s creates={Factory.Creates} added={Factory.Added} resumed={Sink.Resumed} msgs={Sink.Total} input={Sink.Input} mudanças={Sink.Changes}");
                if (Sink.Total == 0) Status($"Nenhuma mensagem do controle ainda ({s}s). creates={Factory.Creates}");
            }
        }
        Log("RESUMO tipos: " + string.Join(", ", Sink.Kinds.Select(kv => $"{kv.Key} x{kv.Value}")));
        Log("RESUMO bytes que mudaram:" + Sink.Summary());
        Log("FIM");
        try { win?.BeginInvoke(() => win.Close()); } catch { }
        return 0;
    }
}
