using System.Text.RegularExpressions;
using GameSirMacros.Infrastructure.Native;

namespace GameSirMacros.Infrastructure.Input;

/// <summary>What Windows currently sees of the GameSir controller (PnP, read-only).</summary>
public sealed record ControllerLink(string Connection, string Mode, IReadOnlyList<string> ProductIds, int DeviceNodes)
{
    public static readonly ControllerLink None = new("Não detectado", "—", Array.Empty<string>(), 0);
}

public static class ControllerProbe
{
    public const string Vid = "3537";

    /// <summary>
    /// G7 Pro PIDs: 6700 cable / 6701 2.4 GHz dongle (XInput HID), 109B cable / 109C dongle (GIP, Xbox protocol).
    /// </summary>
    public static ControllerLink Read()
    {
        var ids = Win32.PresentDeviceIds(null)
            .Where(i => i.Contains("VID_" + Vid, StringComparison.OrdinalIgnoreCase) || i.Contains("VID&0002" + Vid, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (ids.Count == 0) return ControllerLink.None;
        var pids = ids.Select(i => Regex.Match(i, @"PID_([0-9A-F]{4})", RegexOptions.IgnoreCase))
            .Where(m => m.Success).Select(m => m.Groups[1].Value.ToUpperInvariant()).Distinct().OrderBy(p => p).ToList();
        bool dongle = pids.Any(p => p is "6701" or "109C");
        bool cable = pids.Any(p => p is "6700" or "109B");
        bool gip = pids.Any(p => p is "109B" or "109C");
        bool hid = pids.Any(p => p is "6700" or "6701");
        string conn = dongle && cable ? "Cabo + receptor 2.4 GHz" : dongle ? "Receptor 2.4 GHz" : cable ? "Cabo USB" : "USB";
        bool off = gip && ControllerModeWatcher.ModeFrom(Win32.PresentDeviceIds("USB")) == ControllerMode.Off;
        string mode = off ? "Controle desligado (só o receptor)" : gip && hid ? "Xbox (GIP) + XInput HID" : gip ? "Xbox (GIP)" : hid ? "XInput HID" : "Desconhecido";
        return new ControllerLink(conn, mode, pids, ids.Count);
    }
}
