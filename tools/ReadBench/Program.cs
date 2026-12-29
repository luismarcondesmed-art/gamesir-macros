using System.Diagnostics;
using GameSirMacros.Core.Domain;
using GameSirMacros.Infrastructure.Input;
using GameSirMacros.Infrastructure.Output;
using GameSirMacros.Infrastructure.Timing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

// ReadBench [seconds per round]: a virtual Xbox 360 pad moves its right trigger a little (1 to 20 of 255, too light for any
// program to react) and the production read loop reports when it saw each move. Close games first.
if (args is ["queda"]) return Drops();
int seconds = args.Length > 0 ? int.Parse(args[0]) : 5;
GameSirMacros.Infrastructure.Platform.ProcessTuning.ForInput();
foreach (var (onArrival, fast) in new[] { (false, false), (false, true), (true, false), (true, true) })
{
    using var pad = new ViGEmVirtualPad(NullLogger<ViGEmVirtualPad>.Instance);
    if (!pad.Connect()) { Console.WriteLine("Sem controle virtual: " + pad.LastError); return 1; }
    Thread.Sleep(700);
    var sent = new long[256];
    var waits = new List<double>(20_000);
    using var reader = new XInputPhysicalPad(new ConsoleLog())
    {
        ReportSource = p => p.Contains("VID_045E&PID_028E", StringComparison.OrdinalIgnoreCase) && p.Contains("&IG_", StringComparison.OrdinalIgnoreCase),
        ListenToReports = onArrival, FastPolling = fast, Responsive = true,
    };
    reader.StateChanged += (_, s) =>
    {
        long at = Interlocked.Exchange(ref sent[s.RightTrigger], 0), now = Stopwatch.GetTimestamp();
        if (at != 0) lock (waits) waits.Add((now - at) * 1000.0 / Stopwatch.Frequency);
    };
    reader.Start();
    Thread.Sleep(500);
    lock (waits) waits.Clear();
    var cpu = Process.GetCurrentProcess().TotalProcessorTime;
    var clock = Stopwatch.StartNew();
    var delay = new HighResolutionDelay();
    var random = new Random(1);
    int value = 0, moves = 0;
    while (clock.Elapsed.TotalSeconds < seconds)
    {
        value = value % 20 + 1;
        moves++;
        Interlocked.Exchange(ref sent[value], Stopwatch.GetTimestamp());
        pad.Submit(new PadState(PadButtons.None, 0, (byte)value, 0, 0, 0, 0));
        delay.WaitTicks(20_000 + random.Next(10_000), CancellationToken.None); // 2 to 3 ms: any phase against the timer
    }
    Thread.Sleep(20);
    double used = (Process.GetCurrentProcess().TotalProcessorTime - cpu).TotalMilliseconds / clock.Elapsed.TotalMilliseconds * 100;
    double[] w; lock (waits) w = waits.Order().ToArray();
    var st = reader.Stats;
    Console.WriteLine($"{(onArrival ? "na chegada" : "relógio   ")} {(fast ? "1 ms" : "4 ms")} | {moves} mudanças, {w.Length} vistas | espera média {w.Average():0.000} ms, p50 {w[w.Length / 2]:0.000}, p99 {w[w.Length * 99 / 100]:0.000}, máx {w[^1]:0.000} | na chegada {st.OnArrivalPercent:0}% de {st.ReportsPerSecond:0} relatórios/s | CPU {used:0.0}% de um núcleo");
}
return 0;

// ReadBench queda: the pad vanishes and returns 10 times while it is being read; handles must not pile up.
static int Drops()
{
    using var reader = new XInputPhysicalPad(new ConsoleLog())
    { ReportSource = p => p.Contains("VID_045E&PID_028E", StringComparison.OrdinalIgnoreCase) && p.Contains("&IG_", StringComparison.OrdinalIgnoreCase), FastPolling = true, Responsive = true };
    int seen = 0;
    reader.StateChanged += (_, _) => Interlocked.Increment(ref seen);
    reader.Start();
    int first = 0;
    for (int i = 0; i < 10; i++)
    {
        using var pad = new ViGEmVirtualPad(NullLogger<ViGEmVirtualPad>.Instance);
        if (!pad.Connect()) return 1;
        for (int w = 0; w < 200 && !(reader.IsConnected && reader.Stats.ReportsPerSecond > 0); w++) { pad.Submit(new PadState(PadButtons.None, 0, (byte)(w % 20 + 1), 0, 0, 0, 0)); Thread.Sleep(20); }
        using var me = Process.GetCurrentProcess();
        if (i == 1) first = me.HandleCount;
        Console.WriteLine($"{i + 1}: conectado {reader.IsConnected}, {reader.Stats.ReportsPerSecond:0} relatórios/s, {reader.Stats.OnArrivalPercent:0}% na chegada, {seen} mudanças, {me.HandleCount} handles");
        pad.Disconnect();
        Thread.Sleep(300);
    }
    using var end = Process.GetCurrentProcess();
    return end.HandleCount - first > 40 ? 2 : 0;
}

sealed class ConsoleLog : ILogger<XInputPhysicalPad>
{
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel level) => level >= LogLevel.Information;
    public void Log<TState>(LogLevel level, EventId id, TState state, Exception? ex, Func<TState, Exception?, string> f)
    { if (level >= LogLevel.Warning || f(state, ex).StartsWith("Leitura na chegada")) Console.WriteLine("  " + f(state, ex) + ex); }
}
