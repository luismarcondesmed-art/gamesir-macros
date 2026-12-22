using GameSirMacros.Infrastructure.Helper;
using GameSirMacros.Infrastructure.Input;
using GameSirMacros.Infrastructure.Native;
using GameSirMacros.Infrastructure.Update;
using Microsoft.Extensions.Logging.Abstractions;

namespace GameSirMacros.Core.Tests;

public class ControllerModeTests
{
    const string Pc = @"USB\VID_3537&PID_6701\1", Xbox = @"USB\VID_3537&PID_109C\1", Mouse = @"USB\VID_046D&PID_C547\1";

    static (ControllerModeWatcher, List<string>, List<ControllerMode>) Make(int confirmMs)
    {
        var ids = new List<string> { Mouse };
        var seen = new List<ControllerMode>();
        var w = new ControllerModeWatcher(NullLogger<ControllerModeWatcher>.Instance, () => ids) { ConfirmMs = confirmMs };
        w.Changed += seen.Add;
        return (w, ids, seen);
    }

    [Theory]
    [InlineData(Pc, ControllerMode.Pc)]
    [InlineData(Xbox, ControllerMode.Xbox)]
    [InlineData(@"usb\vid_3537&pid_109b\x", ControllerMode.Xbox)]
    [InlineData(Mouse, ControllerMode.None)]
    public void ModeComesFromTheUsbId(string id, ControllerMode expected) => Assert.Equal(expected, ControllerModeWatcher.ModeFrom(new[] { Mouse, id }));

    [Fact]
    public void XboxModeAtStartCountsAtOnce()
    {
        var (w, ids, seen) = Make(60_000);
        ids.Add(Xbox);
        w.Check();
        Assert.Equal(new[] { ControllerMode.Xbox }, seen);
    }

    [Fact]
    public void PassingThroughXboxModeWhileConnectingIsIgnored()
    {
        var (w, ids, seen) = Make(60_000);
        w.Check();
        ids.Add(Xbox); w.Check(); w.Check();
        ids.Remove(Xbox); ids.Add(Pc); w.Check();
        Assert.Equal(new[] { ControllerMode.Pc }, seen);
    }

    [Fact]
    public void XboxModeThatStaysIsReported()
    {
        var (w, ids, seen) = Make(50);
        w.Check();
        ids.Add(Xbox); w.Check();
        Assert.Empty(seen);
        Thread.Sleep(120);
        w.Check();
        Assert.Equal(new[] { ControllerMode.Xbox }, seen);
    }

    [Fact]
    public void WindowsAcceptsTheUsbNotification()
    {
        using var n = UsbArrivalNotifier.TryStart("VID_3537", () => { }, out int error);
        Assert.Equal(0, error);
        Assert.NotNull(n);
    }

    [Fact]
    public void TheAlertSaysWhatIsWrong()
    {
        Assert.Null(ControllerPath.Problem(ControllerMode.Pc, true, true));
        Assert.Null(ControllerPath.Problem(ControllerMode.None, false, inGame: false));
        Assert.Contains("não detectado", ControllerPath.Problem(ControllerMode.None, false, inGame: true));
        Assert.Contains("modo Xbox", ControllerPath.Problem(ControllerMode.Xbox, false, inGame: false));
    }
}

public class HelperUpdateRulesTests
{
    static readonly string Hash = new('A', 64);
    static readonly Version Current = new(4, 4, 0);
    static UpdateManifest M(string version) => new(version, null, null, null, new UpdateAsset("https://x/a.msi", Hash, 100), new UpdateAsset("https://x/a.exe", Hash, 200));

    [Fact]
    public void TheOfficialNewerFileIsAccepted()
    {
        Assert.Null(HelperUpdater.Refusal(M("4.5.0"), bundle: true, Current, 200, Hash.ToLowerInvariant()));
        Assert.Null(HelperUpdater.Refusal(M("4.5.0"), bundle: false, Current, 100, Hash));
    }

    [Theory]
    [InlineData("4.4.0")] // same version
    [InlineData("4.3.9")] // downgrade
    [InlineData("")]
    [InlineData("nova")]
    public void SameOlderOrInvalidVersionIsRefused(string version) => Assert.NotNull(HelperUpdater.Refusal(M(version), true, Current, 200, Hash));

    [Fact]
    public void AFileThatDoesNotMatchTheManifestIsRefused()
    {
        Assert.NotNull(HelperUpdater.Refusal(M("4.5.0"), true, Current, 200, new string('B', 64)));
        Assert.NotNull(HelperUpdater.Refusal(M("4.5.0"), true, Current, 201, Hash));
        Assert.NotNull(HelperUpdater.Refusal(M("4.5.0") with { Bundle = null }, true, Current, 200, Hash));
        Assert.NotNull(HelperUpdater.Refusal(M("4.5.0") with { Bundle = new("https://x", "curto", 200) }, true, Current, 200, "curto"));
    }

    [Fact]
    public void OnlyAFreshMarkerReopensTheApp()
    {
        Assert.Equal(2u, HelperUpdater.SessionToReopen("2\r\n", TimeSpan.FromMinutes(1)));
        Assert.Null(HelperUpdater.SessionToReopen("2", TimeSpan.FromHours(1)));
        Assert.Null(HelperUpdater.SessionToReopen("lixo", TimeSpan.Zero));
    }
}
