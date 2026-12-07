using Windows.Devices.Enumeration;
using Windows.Devices.HumanInterfaceDevice;
using Windows.Storage;
using Windows.Storage.Streams;

namespace NativeProbe;

/// <summary>Reads the controller's raw HID input reports (read-only access; output/feature reports are never sent).</summary>
sealed class HidProbe : IDisposable
{
    readonly List<HidDevice> open = new();
    readonly Dictionary<HidDevice, byte[]> last = new();
    readonly Dictionary<HidDevice, SortedSet<int>> changedBytes = new();
    readonly Dictionary<HidDevice, string> names = new();
    readonly Dictionary<HidDevice, int[]> changeCount = new();
    Action<string> log = _ => { };
    readonly HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);

    public async Task StartAsync(Action<string> logger)
    {
        log = logger;
        foreach (var (page, usage) in new (ushort, ushort)[] { (0x01, 0x05), (0x01, 0x04), (0x01, 0x08), (0xFFF0, 0x0040) })
        {
            var infos = await DeviceInformation.FindAllAsync(HidDevice.GetDeviceSelector(page, usage));
            foreach (var info in infos)
            {
                if (!info.Id.Contains("VID_3537", StringComparison.OrdinalIgnoreCase)) continue;
                if (!seen.Add(info.Id)) continue;
                HidDevice? d = null;
                try { d = await HidDevice.FromIdAsync(info.Id, FileAccessMode.Read); }
                catch (Exception ex) { log($"HID: não abriu {info.Name}: {ex.Message}"); }
                if (d is null) { log($"HID: sem acesso a \"{info.Name}\" (uso {page:X2}/{usage:X2}) {Short(info.Id)}"); continue; }
                names[d] = $"HID {d.VendorId:X4}:{d.ProductId:X4} uso {page:X2}/{usage:X2}";
                changedBytes[d] = new();
                d.InputReportReceived += OnReport;
                open.Add(d);
                log($"HID: lendo \"{info.Name}\" ({names[d]}) {Short(info.Id)}");
            }
        }
        if (open.Count == 0) log("HID: nenhuma coleção de controle do GameSir pôde ser aberta para leitura.");
    }

    static string Short(string id) => id.Length > 90 ? id[..90] + "…" : id;

    void OnReport(HidDevice d, HidInputReportReceivedEventArgs e)
    {
        var buf = e.Report.Data;
        var bytes = new byte[buf.Length];
        using (var r = DataReader.FromBuffer(buf)) r.ReadBytes(bytes);
        lock (last)
        {
            if (!last.TryGetValue(d, out var prev) || prev.Length != bytes.Length) { last[d] = bytes; log($"{names[d]}: relatório {e.Report.Id}, {bytes.Length} bytes: {Convert.ToHexString(bytes)}"); return; }
            // Bytes that keep changing (sticks, triggers, drift) are analog: count them but stop logging them.
            if (!changeCount.TryGetValue(d, out var counts) || counts.Length != bytes.Length) changeCount[d] = counts = new int[bytes.Length];
            var diffs = new List<string>();
            for (int i = 0; i < bytes.Length; i++)
            {
                if (bytes[i] == prev[i]) continue;
                changedBytes[d].Add(i);
                if (++counts[i] <= 6 || i >= 11 || names[d].Contains("uso FFF0")) diffs.Add($"byte {i}: {prev[i]:X2}→{bytes[i]:X2}");
                else if (counts[i] == 7) log($"{names[d]}: byte {i} muda o tempo todo (analógico), parando de mostrar");
            }
            if (diffs.Count > 0) log($"{names[d]}: {string.Join(", ", diffs)}");
            last[d] = bytes;
        }
    }

    public void Summary()
    {
        lock (last) foreach (var d in open) log($"{names[d]}: bytes que mudaram = {(changedBytes[d].Count > 0 ? string.Join(", ", changedBytes[d].Select(i => changeCount.TryGetValue(d, out var c) && c[i] > 6 ? $"{i}(analógico)" : $"{i}")) : "nenhum")}");
    }

    public void Dispose()
    {
        foreach (var d in open) { d.InputReportReceived -= OnReport; d.Dispose(); }
        open.Clear();
    }
}
