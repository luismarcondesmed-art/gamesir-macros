using Microsoft.Extensions.Logging;
using Windows.Devices.Enumeration;
using Windows.Devices.HumanInterfaceDevice;
using Windows.Storage;
using Windows.Storage.Streams;

namespace GameSirMacros.Infrastructure.Input;

/// <summary>
/// Raw input reports of the GameSir gamepad HID collection (usage 01/05, VID 3537), event driven (no polling, no CPU
/// while the pad is still). Read-only: no output or feature report is ever sent. Used for buttons XInput does not
/// report (Share). Our processes are allowed by HidHide, so the hidden controller can still be opened.
/// </summary>
public sealed class HidGamepadReports(ILogger<HidGamepadReports> log) : IDisposable
{
    readonly object gate = new();
    HidDevice? device;
    string? name;
    byte[] buffer = Array.Empty<byte>();

    /// <summary>Raw report (report id first) and nothing else; called on a system thread.</summary>
    public event Action<byte[]>? Report;
    public bool IsOpen { get { lock (gate) return device is not null; } }
    public string Status { get; private set; } = "não iniciado";

    /// <summary>Opens the first GameSir gamepad collection, if none is open. Safe to call again (e.g. after a reconnect).</summary>
    public async Task OpenAsync()
    {
        lock (gate) if (device is not null) return;
        try
        {
            var infos = await DeviceInformation.FindAllAsync(HidDevice.GetDeviceSelector(0x01, 0x05));
            foreach (var info in infos)
            {
                if (!info.Id.Contains("VID_3537", StringComparison.OrdinalIgnoreCase)) continue;
                HidDevice? d = null;
                try { d = await HidDevice.FromIdAsync(info.Id, FileAccessMode.Read); }
                catch (Exception ex) { log.LogDebug(ex, "HID: não abriu {Name}", info.Name); }
                if (d is null) continue;
                lock (gate)
                {
                    if (device is not null) { d.Dispose(); return; }
                    device = d; name = $"{d.VendorId:X4}:{d.ProductId:X4}";
                }
                d.InputReportReceived += OnReport;
                Status = $"lendo o HID {name}";
                log.LogInformation("Relatórios HID do controle abertos ({Name}, {Dev}): botão Share disponível", name, info.Name);
                return;
            }
            Status = "coleção HID do controle não encontrada ou sem acesso";
            log.LogInformation("HID do controle: {Status}", Status);
        }
        catch (Exception ex) { Status = "erro: " + ex.Message; log.LogWarning(ex, "Falha abrindo o HID do controle"); }
    }

    void OnReport(HidDevice d, HidInputReportReceivedEventArgs e)
    {
        try
        {
            var data = e.Report.Data;
            if (buffer.Length != data.Length) buffer = new byte[data.Length];
            using (var r = DataReader.FromBuffer(data)) r.ReadBytes(buffer);
            Report?.Invoke(buffer);
        }
        catch (Exception ex) { log.LogDebug(ex, "Relatório HID ignorado"); }
    }

    /// <summary>The controller went away: drop the handle so the next <see cref="OpenAsync"/> finds the new one.</summary>
    public void Close()
    {
        HidDevice? d;
        lock (gate) { d = device; device = null; }
        if (d is null) return;
        d.InputReportReceived -= OnReport;
        d.Dispose();
        Status = "fechado";
    }

    public void Dispose() => Close();
}
