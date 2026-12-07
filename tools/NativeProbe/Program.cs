using System.Diagnostics;
using System.Text;
using Windows.Gaming.Input;

// GameSir Macros - sonda nativa (somente leitura).
// Mostra como o Windows enxerga o controle pelas APIs nativas (Windows.Gaming.Input) e quais
// entradas mudam quando você aperta L4/L5/R4/R5. Nada é enviado ao controle.

var window = NativeProbe.ProbeWindow.Start();
int seconds = args.Length > 0 && int.TryParse(args[0], out var s) ? Math.Clamp(s, 5, 300) : 25;
var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GameSirMacros", "logs");
Directory.CreateDirectory(dir);
var logPath = Path.Combine(dir, $"native-probe-{DateTime.Now:yyyyMMdd-HHmmss}.log");
using var file = new StreamWriter(logPath, false, new UTF8Encoding(false)) { AutoFlush = true };
var sw = Stopwatch.StartNew();
void Log(string m) { var line = $"{sw.Elapsed.TotalSeconds,7:0.000}s  {m}"; window.Append(line); lock (file) file.WriteLine(line); }

Log($"GameSir Macros - sonda nativa · Windows {Environment.OSVersion.Version} · {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
Log("Somente leitura: nada é enviado ao controle.");

// Controllers show up asynchronously after the first access.
_ = RawGameController.RawGameControllers; _ = Gamepad.Gamepads; _ = UINavigationController.UINavigationControllers;
Thread.Sleep(1500);

if (args.Contains("--gi-diag")) { NativeProbe.GameInputDiagnostics.Run(Log, TimeSpan.FromSeconds(seconds)); return; }
var raws = RawGameController.RawGameControllers.ToList();
var pads = Gamepad.Gamepads.ToList();
var navs = UINavigationController.UINavigationControllers.ToList();
Log($"RawGameController: {raws.Count} · Gamepad: {pads.Count} · UINavigationController: {navs.Count}");

foreach (var r in raws)
{
    Log($"RAW [{raws.IndexOf(r)}] \"{r.DisplayName}\" VID {r.HardwareVendorId:X4} PID {r.HardwareProductId:X4} · botões {r.ButtonCount} · eixos {r.AxisCount} · chaves {r.SwitchCount} · sem fio {r.IsWireless} · id {r.NonRoamableId}");
    try
    {
        var labels = Enumerable.Range(0, r.ButtonCount).Select(i => $"{i}:{r.GetButtonLabel(i)}").Where(x => !x.EndsWith(":None"));
        Log("    rótulos dos botões: " + (labels.Any() ? string.Join(" ", labels) : "(nenhum informado)"));
    }
    catch (Exception ex) { Log("    rótulos dos botões: erro " + ex.Message); }
    try { Log($"    bateria: {r.TryGetBatteryReport()?.Status}"); } catch { }
    var asPad = Gamepad.FromGameController(r);
    Log($"    também é Gamepad: {(asPad is not null ? "sim" : "não")}");
}
var gsPids = raws.Where(r => r.HardwareVendorId == 0x3537).Select(r => r.HardwareProductId).ToList();
Log(gsPids.Count == 0 ? "MODO: nenhum GameSir visto pelo Windows.Gaming.Input (no modo Xbox sem driver ele some daqui)."
    : "MODO: " + string.Join(", ", gsPids.Select(p => p switch { 0x6700 => "6700 = cabo, modo PC (HID)", 0x6701 => "6701 = receptor, modo PC (HID)", 0x109B => "109B = cabo, modo XBOX (GIP)", 0x109C => "109C = receptor, modo XBOX (GIP)", _ => $"{p:X4} = desconhecido" })));
foreach (var p in pads)
{
    var raw = RawGameController.FromGameController(p);
    Log($"GAMEPAD [{pads.IndexOf(p)}] → {(raw is null ? "?" : $"\"{raw.DisplayName}\" VID {raw.HardwareVendorId:X4} PID {raw.HardwareProductId:X4}")}");
}

Log("");
Log($">>> Clique nesta janela para ela ficar em foco. Agora aperte e solte L4, L5, R4 e R5, um de cada vez (devagar). A sonda escuta por {seconds} s.");
Log(">>> Depois aperte A e B uma vez, para comparar.");

var hid = new NativeProbe.HidProbe();
try { hid.StartAsync(Log).Wait(5000); } catch (Exception ex) { Log("HID: " + ex.Message); }
var rawState = raws.Select(r => (Buttons: new bool[r.ButtonCount], Switches: new GameControllerSwitchPosition[r.SwitchCount], Axes: new double[r.AxisCount])).ToList();
var rawFirst = raws.Select(_ => true).ToList();
var padLast = pads.Select(_ => (GamepadButtons)0).ToList();
var navLast = navs.Select(_ => (RequiredUINavigationButtons.None, OptionalUINavigationButtons.None)).ToList();
var seenRawButtons = raws.Select(_ => new SortedSet<int>()).ToList();
var seenPadButtons = new HashSet<GamepadButtons>();

var end = sw.Elapsed + TimeSpan.FromSeconds(gsPids.Count == 0 ? 3 : seconds);
while (sw.Elapsed < end)
{
    for (int i = 0; i < raws.Count; i++)
    {
        var r = raws[i]; var st = rawState[i];
        var b = new bool[st.Buttons.Length]; var sws = new GameControllerSwitchPosition[st.Switches.Length]; var ax = new double[st.Axes.Length];
        try { r.GetCurrentReading(b, sws, ax); } catch (Exception ex) { Log($"RAW [{i}] erro de leitura: {ex.Message}"); continue; }
        if (rawFirst[i])
        {
            rawFirst[i] = false;
            Log($"RAW [{i}] estado inicial: eixos [{string.Join(" ", ax.Select(a => a.ToString("0.00")))}]");
        }
        else
        {
            for (int k = 0; k < b.Length; k++)
                if (b[k] != st.Buttons[k]) { Log($"RAW [{i}] botão {k} {(b[k] ? "APERTADO" : "solto")}"); if (b[k]) seenRawButtons[i].Add(k); }
            for (int k = 0; k < sws.Length; k++)
                if (sws[k] != st.Switches[k]) Log($"RAW [{i}] chave {k} → {sws[k]}");
            for (int k = 0; k < ax.Length; k++)
                if (Math.Abs(ax[k] - st.Axes[k]) > 0.25) Log($"RAW [{i}] eixo {k} {st.Axes[k]:0.00} → {ax[k]:0.00}");
        }
        Array.Copy(b, st.Buttons, b.Length); Array.Copy(sws, st.Switches, sws.Length);
        for (int k = 0; k < ax.Length; k++) if (Math.Abs(ax[k] - st.Axes[k]) > 0.25) st.Axes[k] = ax[k];
    }
    for (int i = 0; i < pads.Count; i++)
    {
        var rd = pads[i].GetCurrentReading();
        if (rd.Buttons != padLast[i])
        {
            var down = rd.Buttons & ~padLast[i];
            Log($"GAMEPAD [{i}] botões: {rd.Buttons}{(down != 0 ? $"  (novo: {down})" : "")}");
            foreach (var f in Enum.GetValues<GamepadButtons>()) if (f != 0 && down.HasFlag(f)) seenPadButtons.Add(f);
            padLast[i] = rd.Buttons;
        }
    }
    for (int i = 0; i < navs.Count; i++)
    {
        var rd = navs[i].GetCurrentReading();
        var cur = (rd.RequiredButtons, rd.OptionalButtons);
        if (cur != navLast[i]) { Log($"NAV [{i}] {rd.RequiredButtons} | {rd.OptionalButtons}"); navLast[i] = cur; }
    }
    Thread.Sleep(5);
}

Log("");
Log($">>> Agora pelo GameInput da Microsoft ({seconds} s).");
if (!Task.Run(() => NativeProbe.GameInputProbe.Run(Log, TimeSpan.FromSeconds(seconds))).Wait(TimeSpan.FromSeconds(seconds + 10)))
    Log("GameInput não respondeu a tempo (leitura travou); o resto do resultado continua válido.");
Log("");
Log("==== Resumo ====");
hid.Summary();
hid.Dispose();
for (int i = 0; i < raws.Count; i++)
    Log($"RAW [{i}] \"{raws[i].DisplayName}\" PID {raws[i].HardwareProductId:X4}: botões que mudaram = {(seenRawButtons[i].Count > 0 ? string.Join(", ", seenRawButtons[i]) : "nenhum")} (de {raws[i].ButtonCount})");
Log($"GAMEPAD: botões vistos = {(seenPadButtons.Count > 0 ? string.Join(", ", seenPadButtons) : "nenhum")}");
bool paddles = seenPadButtons.Any(b => b is GamepadButtons.Paddle1 or GamepadButtons.Paddle2 or GamepadButtons.Paddle3 or GamepadButtons.Paddle4);
Log(paddles ? "→ O Windows entrega as pás nativamente (Paddle1–4): dá para dispensar as teclas do Nexus."
            : "→ Nenhuma pá chegou como Paddle1–4 pelo Windows neste modo.");
Log($"Registro salvo em: {logPath}");
Log("");
Log("PRONTO. Pode fechar esta janela.");
if (args.Contains("--auto")) return;
window.WaitClosed();
