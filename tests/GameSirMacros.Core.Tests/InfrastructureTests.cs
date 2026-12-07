using System.Diagnostics;
using System.Xml.Linq;
using GameSirMacros.Core.Domain;
using GameSirMacros.Infrastructure.Drivers;
using GameSirMacros.Infrastructure.Timing;

namespace GameSirMacros.Core.Tests;

public class CloakTaskTests
{
    static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
    const string Sid = "S-1-5-21-111-222-333-1001";

    [Fact]
    public void Task_runs_hidhide_headless_for_the_given_user_only()
    {
        var cli = @"C:\Program Files\Nefarius Software Solutions\HidHide\x64\HidHideCLI.exe";
        var doc = XDocument.Parse(HidHideAdmin.TaskXml(cli, "--cloak-off", Sid, "Teste & <descrição>"));
        var root = doc.Root!;
        Assert.Equal(Sid, root.Element(Ns + "Principals")!.Element(Ns + "Principal")!.Element(Ns + "UserId")!.Value);
        Assert.Equal("HighestAvailable", root.Descendants(Ns + "RunLevel").Single().Value);
        // The user can read/run the task but never modify it.
        var sddl = root.Descendants(Ns + "SecurityDescriptor").Single().Value;
        Assert.Contains($"(A;;GRGX;;;{Sid})", sddl);
        Assert.DoesNotContain($"(A;;FA;;;{Sid})", sddl);
        var exec = root.Descendants(Ns + "Exec").Single();
        Assert.EndsWith(@"\conhost.exe", exec.Element(Ns + "Command")!.Value, StringComparison.OrdinalIgnoreCase);
        Assert.Equal($"--headless \"{cli}\" --cloak-off", exec.Element(Ns + "Arguments")!.Value);
        Assert.Equal("Teste & <descrição>", root.Descendants(Ns + "Description").Single().Value);
        Assert.Empty(root.Descendants(Ns + "Triggers")); // on demand only
    }

    [Theory]
    [InlineData(0, "ok")]
    [InlineData(1223, "permissão recusada")]
    [InlineData(12, "não foi possível registrar as tarefas de ocultação automática")]
    public void Admin_codes_are_described(int code, string text) => Assert.Equal(text, HidHideAdmin.Describe(code));

    [Fact]
    public void Admin_rejects_missing_operation() => Assert.Equal(HidHideAdmin.BadArgs, HidHideAdmin.Run(Array.Empty<string>()));

    [Fact]
    public void Hiding_is_off_by_default() => Assert.False(AppSettings.CreateDefault().HidePhysicalWhileActive || AppSettings.CreateDefault().CloakOnByApp);
}

public class PrecisionDelayTests
{
    [Fact]
    public void Waits_about_the_requested_time()
    {
        var d = new HighResolutionDelay();
        d.Wait(1, CancellationToken.None); // warm-up
        var sw = Stopwatch.StartNew();
        Assert.True(d.Wait(20, CancellationToken.None));
        Assert.InRange(sw.ElapsedMilliseconds, 18, 200);
    }

    [Fact]
    public void Cancellation_interrupts_the_wait()
    {
        var d = new HighResolutionDelay();
        using var cts = new CancellationTokenSource(30);
        var sw = Stopwatch.StartNew();
        Assert.False(d.Wait(5000, cts.Token));
        Assert.True(sw.ElapsedMilliseconds < 1000);
    }

    [Fact]
    public void Steady_state_waits_do_not_allocate()
    {
        var d = new HighResolutionDelay();
        var tok = CancellationToken.None;
        for (int i = 0; i < 5; i++) d.Wait(1, tok);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 50; i++) d.Wait(1, tok);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }
}
