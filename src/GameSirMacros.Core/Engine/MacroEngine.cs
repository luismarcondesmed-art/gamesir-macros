using System.Diagnostics;
using GameSirMacros.Core.Abstractions;
using GameSirMacros.Core.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace GameSirMacros.Core.Engine;

public sealed class MacroStateEventArgs(BackButton? button, string macro, bool running) : EventArgs
{
    /// <summary>null for test runs started from the editor.</summary>
    public BackButton? Button { get; } = button;
    public string Macro { get; } = macro;
    public bool Running { get; } = running;
}

/// <summary>Snapshot of a running macro for the status panel.</summary>
public sealed record MacroRunInfo(string Who, string Macro, MacroMode Mode, int Step, int StepCount, int Loops, long ElapsedMs);

/// <summary>
/// Runs macros in response to back-button presses. Thread-safe; each running macro owns a
/// dedicated high-priority thread so timing never depends on the UI.
/// </summary>
public sealed class MacroEngine : IDisposable
{
    readonly IMacroOutput output;
    readonly IPrecisionDelay delay;
    readonly ILogger log;
    readonly object gate = new();
    readonly Dictionary<BackButton, MacroRun> runs = new();
    readonly HashSet<BackButton> held = new();
    readonly Dictionary<BackButton, List<RemapTarget>> remapped = new();
    /// <summary>Layer each held button was pressed in, so its release goes to the same macro even if the shift button changed meanwhile.</summary>
    readonly Dictionary<BackButton, bool> pressedInShift = new();
    bool shiftHeld;
    /// <summary>Shift tap: pressed and let go quickly without being combined with another button.</summary>
    long shiftDownAt;
    bool shiftCombined;
    public const int ShiftTapMs = 300;
    MacroRun? testRun;
    Profile? profile;
    bool enabled = true;
    long triggerCount, runsStarted;
    string? lastRun;

    public long TriggerCount => Interlocked.Read(ref triggerCount);
    public long RunsStarted => Interlocked.Read(ref runsStarted);
    /// <summary>One-line summary of the last finished run.</summary>
    public string? LastRun => lastRun;

    public IReadOnlyList<MacroRunInfo> ActiveRuns()
    {
        List<MacroRun> all;
        lock (gate) { all = runs.Values.ToList(); if (testRun is not null) all.Add(testRun); }
        return all.Where(r => r.Alive).Select(r => r.Info()).ToList();
    }

    public MacroEngine(IMacroOutput output, IPrecisionDelay delay, ILogger<MacroEngine>? log = null)
    {
        this.output = output;
        this.delay = delay;
        this.log = (ILogger?)log ?? NullLogger.Instance;
    }

    public event EventHandler<MacroStateEventArgs>? MacroStateChanged;
    public event EventHandler<(BackButton Button, bool Down)>? TriggerChanged;
    /// <summary>The shift button of the active profile was pressed (true) or released.</summary>
    public event EventHandler<bool>? ShiftChanged;
    public bool ShiftHeld { get { lock (gate) return shiftHeld; } }

    public bool Enabled
    {
        get { lock (gate) return enabled; }
        set
        {
            lock (gate) enabled = value;
            log.LogInformation("Macros {State}", value ? "ativadas" : "desativadas");
            if (!value) StopAll();
        }
    }

    /// <summary>Replaces the active profile. Macros are cloned so editing in the UI never races a run.</summary>
    public void Load(Profile p)
    {
        var copy = new Profile
        {
            Name = p.Name,
            Bindings = p.Bindings.Select(b => new ButtonBinding { Button = b.Button, Enabled = b.Enabled, Macro = b.Macro.Clone() }).ToList(),
            ShiftButton = p.ShiftButton,
            ShiftBindings = p.ShiftBindings.Select(b => new ButtonBinding { Button = b.Button, Enabled = b.Enabled, Macro = b.Macro.Clone() }).ToList(),
        };
        StopAll();
        lock (gate)
        {
            profile = copy;
            // buttons physically held keep their state across a profile switch or a pause: a Shift still held stays Shift
            shiftHeld = copy.ShiftButton is BackButton sb && held.Contains(sb);
            shiftCombined = true; // no tap action for a Shift that was already down
        }
        log.LogInformation("Perfil carregado no motor: {Profile} ({Summary})", p.Name,
            string.Join(", ", copy.Bindings.Select(b => $"{b.Button}={(b.Enabled ? $"\"{b.Macro.Name}\"/{b.Macro.Mode}/{b.Macro.Steps.Count} passos" : "off")}")));
    }

    /// <summary>True while Shift is held and <paramref name="b"/> has an enabled macro in the Shift layer (macros on).</summary>
    public bool ShiftBound(BackButton b)
    {
        lock (gate) return enabled && shiftHeld && profile?.ShiftButton is not null
            && profile.ShiftBindings.FirstOrDefault(x => x.Button == b) is { Enabled: true };
    }

    public bool IsRunning(BackButton b) { lock (gate) return runs.TryGetValue(b, out var r) && r.Alive; }

    /// <summary>Called by the trigger source for every back-button edge.</summary>
    public void OnTrigger(BackButton button, bool down)
    {
        TriggerChanged?.Invoke(this, (button, down));
        if (down) Interlocked.Increment(ref triggerCount);
        ButtonBinding? binding;
        List<RemapTarget>? released = null;
        bool wasRemapped = false;
        lock (gate)
        {
            if (down) { if (!held.Add(button)) return; } // auto-repeat
            else { held.Remove(button); wasRemapped = remapped.Remove(button, out released); }
        }
        if (wasRemapped) { SetRemap(button, released!, false); return; }
        bool layer;
        lock (gate)
        {
            if (profile?.ShiftButton == button)
            {
                // The shift button selects the layer of the others. A quick tap on its own (not combined with
                // another button) runs its normal-layer macro once, so the button is not lost to the layer.
                shiftHeld = down;
                bool tap = false;
                if (down) { shiftDownAt = Environment.TickCount64; shiftCombined = false; }
                else tap = !shiftCombined && Environment.TickCount64 - shiftDownAt <= ShiftTapMs;
                log.LogDebug("Camada {Layer} ({Button} {Edge})", down ? "alternativa" : "normal", button, down ? "segurado" : tap ? "solto, toque rápido" : "solto");
                binding = tap && enabled ? profile.Bindings.FirstOrDefault(b => b.Button == button && b.Enabled) : null;
                ShiftChanged?.Invoke(this, down);
                if (binding is null) return;
            }
            else binding = null;
        }
        if (binding is not null) { TapShift(button, binding.Macro); return; }
        lock (gate)
        {
            if (down && shiftHeld) shiftCombined = true;
            if (down) { layer = shiftHeld; pressedInShift[button] = layer; }
            else layer = pressedInShift.Remove(button, out var l) && l;
            binding = profile?.ShiftButton is null ? profile?.Bindings.FirstOrDefault(b => b.Button == button)
                : (layer ? profile.ShiftBindings : profile.Bindings).FirstOrDefault(b => b.Button == button);
            if (!enabled || binding is null || !binding.Enabled) { log.LogDebug("{Button} {Edge} ignorado (macros {E}, botão {B})", button, down ? "down" : "up", enabled ? "on" : "off", binding?.Enabled == true ? "on" : "off"); return; }
        }
        var m = binding.Macro;
        log.LogDebug("{Button} {Edge} → \"{Macro}\" ({Mode})", button, down ? "pressionado" : "solto", m.Name, m.Mode);
        if (m.Mode == MacroMode.Remap)
        {
            if (!down) return;
            var combo = m.RemapTo.ToList();
            lock (gate) remapped[button] = combo;
            SetRemap(button, combo, true);
            return;
        }
        if (down) OnDown(button, m); else OnUp(button, m);
    }

    /// <summary>Runs the Shift button's own macro for a tap: once (a remap is pressed for a short moment).</summary>
    void TapShift(BackButton button, Macro m)
    {
        log.LogDebug("{Button}: toque rápido → \"{Macro}\" ({Mode})", button, m.Name, m.Mode);
        if (m.Mode == MacroMode.Remap)
        {
            var combo = m.RemapTo.ToList();
            SetRemap(button, combo, true);
            ThreadPool.QueueUserWorkItem(_ => { delay.Wait(80, CancellationToken.None); SetRemap(button, combo, false); });
            return;
        }
        MacroRun? old;
        var run = new MacroRun(this, button, m, forceOnce: true);
        lock (gate) { runs.TryGetValue(button, out old); runs[button] = run; }
        old?.Cancel();
        run.Start();
    }

    /// <summary>Remapear: the back button drives one or more controls of the virtual pad together, 1:1 with no thread or delay.</summary>
    void SetRemap(BackButton button, List<RemapTarget> combo, bool down)
    {
        // Pressed in order, released in reverse (RT + B: RT goes down first and comes up last).
        foreach (var target in down ? combo : Enumerable.Reverse(combo))
        {
            var (b, axis, value) = Remap.Resolve(target);
            if (b != PadButtons.None) { if (down) output.Press(b); else output.Release(b); }
            else if (down) output.SetAxis(axis, value);
            else output.ResetAxis(axis);
        }
        log.LogDebug("{Button} → {Combo} {Edge}", button, combo.Describe(), down ? "pressionado" : "solto");
        MacroStateChanged?.Invoke(this, new MacroStateEventArgs(button, "= " + combo.Describe(), down));
    }

    void OnDown(BackButton button, Macro m)
    {
        MacroRun? stop = null;
        lock (gate)
        {
            if (runs.TryGetValue(button, out var current) && current.Alive)
            {
                // a Liga/desliga started in either layer stops on the next press of that button, whatever layer it is now
                if (m.Mode == MacroMode.Toggle || current.Macro.Mode == MacroMode.Toggle) { stop = current; runs.Remove(button); }
                else { log.LogDebug("{Button}: macro já em execução", button); return; }
            }
            else
            {
                var run = new MacroRun(this, button, m);
                runs[button] = run;
                run.Start();
                return;
            }
        }
        log.LogInformation("{Button}: liga/desliga → parando \"{Macro}\"", button, m.Name);
        stop.Cancel();
    }

    void OnUp(BackButton button, Macro m)
    {
        if (!m.StopsOnRelease) return;
        MacroRun? r;
        lock (gate) { if (!runs.Remove(button, out r)) return; }
        r.Cancel();
    }

    /// <summary>Runs a macro once (editor "Testar"). Returns immediately.</summary>
    public void Test(Macro macro)
    {
        MacroRun? old;
        var run = new MacroRun(this, null, macro.Clone(), forceOnce: true);
        lock (gate) { old = testRun; testRun = run; }
        old?.Cancel();
        run.Start();
    }

    public void StopAll()
    {
        List<MacroRun> all;
        List<KeyValuePair<BackButton, List<RemapTarget>>> mapped;
        lock (gate)
        {
            all = runs.Values.ToList();
            if (testRun is not null) all.Add(testRun);
            mapped = remapped.ToList();
            // held / pressedInShift / shiftHeld describe the physical buttons, not the macros: they survive a stop
            runs.Clear(); remapped.Clear(); testRun = null;
        }
        foreach (var (b, t) in mapped) SetRemap(b, t, false);
        foreach (var r in all) r.Cancel();
        foreach (var r in all) r.Join(500);
    }

    public void Dispose() => StopAll();

    void Raise(MacroRun r, bool running)
    {
        if (!running) lock (gate) { if (r.Button is BackButton b && runs.TryGetValue(b, out var cur) && cur == r) runs.Remove(b); }
        MacroStateChanged?.Invoke(this, new MacroStateEventArgs(r.Button, r.Macro.Name, running));
    }

    sealed class MacroRun
    {
        readonly MacroEngine e;
        readonly CancellationTokenSource cts = new();
        readonly Thread thread;
        readonly HashSet<PadButtons> pressed = new();
        readonly HashSet<PadAxis> moved = new();
        readonly bool once;
        /// <summary>Manter: taps and timed axis moves stay applied until the back button is released.</summary>
        readonly bool hold;
        readonly Stopwatch sw = new();
        volatile int step, loops;
        public BackButton? Button { get; }
        public Macro Macro { get; }

        public MacroRun(MacroEngine e, BackButton? button, Macro macro, bool forceOnce = false)
        {
            this.e = e; Button = button; Macro = macro; once = forceOnce || !macro.Repeats;
            hold = !forceOnce && macro.Mode == MacroMode.Hold;
            thread = new Thread(Run) { IsBackground = true, Priority = ThreadPriority.AboveNormal, Name = "Macro " + (button?.ToString() ?? "teste") };
        }

        public bool Alive => thread.IsAlive && !cts.IsCancellationRequested;
        public MacroRunInfo Info() => new(Button?.ToString() ?? "Teste", Macro.Name, Macro.Mode, step + 1, Macro.Steps.Count, loops, sw.ElapsedMilliseconds);
        public void Start() => thread.Start();
        public void Cancel() { try { cts.Cancel(); } catch (ObjectDisposedException) { } }
        public void Join(int ms) { if (thread.IsAlive && Thread.CurrentThread != thread) thread.Join(ms); }

        void Run()
        {
            sw.Start();
            Interlocked.Increment(ref e.runsStarted);
            var tok = cts.Token;
            e.Raise(this, true);
            try
            {
                if (Macro.Steps.Count == 0) { e.log.LogDebug("Macro \"{Macro}\" não tem passos", Macro.Name); return; }
                e.log.LogInformation("▶ \"{Macro}\" ({Who}) iniciada: {Steps} passos, modo {Mode}, ciclo {Cycle} ms + intervalo {Gap} ms",
                    Macro.Name, Button?.ToString() ?? "teste", Macro.Steps.Count, once ? "única" : Macro.Mode.ToString(), Macro.TotalDurationMs, once ? 0 : Macro.LoopGapMs);
                do
                {
                    for (int i = 0; i < Macro.Steps.Count; i++)
                    {
                        var s = Macro.Steps[i];
                        step = i;
                        if (tok.IsCancellationRequested) break;
                        if (!Execute(s, tok)) break;
                    }
                    loops++;
                    if (hold) { while (!tok.IsCancellationRequested && e.delay.Wait(1000, tok)) { } break; }
                    if (once || tok.IsCancellationRequested) break;
                    ReleaseAll();
                    if (!e.delay.Wait(Macro.LoopGapMs, tok)) break;
                } while (!tok.IsCancellationRequested);
            }
            catch (Exception ex)
            {
                e.log.LogError(ex, "Falha executando \"{Macro}\"", Macro.Name);
            }
            finally
            {
                ReleaseAll();
                e.log.LogInformation("■ \"{Macro}\" ({Who}) terminou: {Ms} ms, {Loops} ciclo(s){Why}",
                    Macro.Name, Button?.ToString() ?? "teste", sw.ElapsedMilliseconds, loops, tok.IsCancellationRequested ? ", interrompida" : "");
                e.lastRun = $"\"{Macro.Name}\" ({Button?.ToString() ?? "teste"}) · {sw.ElapsedMilliseconds} ms · {loops} ciclo(s) · {DateTime.Now:HH:mm:ss}";
                cts.Cancel();
                e.Raise(this, false);
            }
        }

        bool Execute(MacroStep s, CancellationToken tok)
        {
            var o = e.output;
            switch (s.Kind)
            {
                case StepKind.Tap:
                    if (s.Button == PadButtons.None) return true;
                    o.Press(s.Button); pressed.Add(s.Button);
                    var ok = e.delay.Wait(Math.Max(1, s.DurationMs), tok);
                    if (hold) return ok; // stays pressed; released with the back button
                    o.Release(s.Button); pressed.Remove(s.Button);
                    return ok;
                case StepKind.Press:
                    if (s.Button == PadButtons.None || !pressed.Add(s.Button)) return true;
                    o.Press(s.Button);
                    return true;
                case StepKind.Release:
                    if (pressed.Remove(s.Button)) o.Release(s.Button);
                    return true;
                case StepKind.Wait:
                    return e.delay.Wait(Math.Max(0, s.DurationMs), tok);
                case StepKind.Axis:
                    o.SetAxis(s.Axis, s.Value); moved.Add(s.Axis);
                    if (s.DurationMs <= 0) return true;
                    var ok2 = e.delay.Wait(s.DurationMs, tok);
                    if (hold) return ok2;
                    o.ResetAxis(s.Axis); moved.Remove(s.Axis);
                    return ok2;
                default:
                    return true;
            }
        }

        void ReleaseAll()
        {
            foreach (var b in pressed) e.output.Release(b);
            foreach (var a in moved) e.output.ResetAxis(a);
            pressed.Clear(); moved.Clear();
        }
    }
}
