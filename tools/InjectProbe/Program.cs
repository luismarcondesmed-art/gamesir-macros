using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Windows.Gaming.Input;
using Windows.UI.Input.Preview.Injection;

// Read-only toward the physical controller: this only creates Windows' own injected gamepad
// (if allowed), presses A on it briefly, and checks whether XInput and Windows.Gaming.Input see it.
var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GameSirMacros", "logs");
Directory.CreateDirectory(dir);
var path = Path.Combine(dir, $"inject-probe-{DateTime.Now:yyyyMMdd-HHmmss}.log");
using var log = new StreamWriter(path, false, new UTF8Encoding(false)) { AutoFlush = true };
var sw = Stopwatch.StartNew();
void Log(string m) => log.WriteLine($"{sw.Elapsed.TotalSeconds,7:0.000}s  {m}");

string XInputSlots()
{
    var sb = new StringBuilder();
    for (uint i = 0; i < 4; i++) sb.Append(XInputGetState(i, out var st) == 0 ? $"[{i}: pacote {st.Packet} botões 0x{st.Buttons:X4}] " : $"[{i}: vazio] ");
    return sb.ToString();
}

try
{
    Log($"Identidade de pacote: {(HasPackageIdentity() ? "sim" : "NÃO (abra pelo pacote registrado)")}");
    _ = Gamepad.Gamepads; Thread.Sleep(1000);
    Log($"Antes · WGI Gamepads: {Gamepad.Gamepads.Count} · XInput: {XInputSlots()}");

    var inj = InputInjector.TryCreate();
    if (inj is null) { Log("InputInjector.TryCreate() devolveu null (sem permissão inputInjectionBrokered)."); return; }
    Log("InputInjector criado.");
    inj.InitializeGamepadInjection();
    Log("InitializeGamepadInjection() OK.");
    Thread.Sleep(1500);
    Log($"Depois de iniciar · WGI Gamepads: {Gamepad.Gamepads.Count} · XInput: {XInputSlots()}");
    foreach (var g in Gamepad.Gamepads)
    {
        var raw = RawGameController.FromGameController(g);
        Log($"   WGI: \"{raw?.DisplayName}\" VID {raw?.HardwareVendorId:X4} PID {raw?.HardwareProductId:X4}");
    }

    int hold = 240; // "long": 12 s so another process can look
    for (int i = 0; i < hold; i++)
    {
        inj.InjectGamepadInput(new InjectedInputGamepadInfo { Buttons = GamepadButtons.A, RightTrigger = 1.0 });
        Thread.Sleep(50);
    }
    Log($"Com A + RT injetados · XInput: {XInputSlots()}");
    foreach (var g in Gamepad.Gamepads) Log($"   WGI leitura: {g.GetCurrentReading().Buttons} RT {g.GetCurrentReading().RightTrigger:0.00}");
    inj.InjectGamepadInput(new InjectedInputGamepadInfo());
    Thread.Sleep(200);
    inj.UninitializeGamepadInjection();
    Log("UninitializeGamepadInjection() OK.");
    Thread.Sleep(1000);
    Log($"Depois de encerrar · WGI Gamepads: {Gamepad.Gamepads.Count} · XInput: {XInputSlots()}");
}
catch (Exception ex) { Log("ERRO: " + ex); }
finally { Log("Fim. Registro: " + path); }

static bool HasPackageIdentity()
{
    uint len = 0;
    return GetCurrentPackageFullName(ref len, null) != 15700; // APPMODEL_ERROR_NO_PACKAGE
}

[DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern int GetCurrentPackageFullName(ref uint length, StringBuilder? name);
[DllImport("xinput1_4.dll")] static extern int XInputGetState(uint index, out XState state);

[StructLayout(LayoutKind.Sequential)] struct XState { public uint Packet; public ushort Buttons; public byte LT, RT; public short LX, LY, RX, RY; }
