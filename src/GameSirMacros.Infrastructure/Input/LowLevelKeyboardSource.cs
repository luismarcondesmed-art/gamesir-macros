using System.Runtime.InteropServices;
using GameSirMacros.Core.Abstractions;
using GameSirMacros.Infrastructure.Native;
using Microsoft.Extensions.Logging;

namespace GameSirMacros.Infrastructure.Input;

/// <summary>
/// Global WH_KEYBOARD_LL hook on its own message-loop thread (never blocked by the UI).
/// Watched keys are reported and swallowed so games never receive the Nexus keystrokes.
/// The hook callback only classifies the event and queues it (no logging, no locks held long, no allocation but the
/// queued edge); a dispatch thread runs the macro engine and writes the log.
/// A Raw Input reader (<see cref="ControllerKeyboardWatcher"/>) sees the controller's own keyboard: a watched key that
/// reaches it slipped past the hook and is delivered from there.
/// A watchdog can replace either thread if it stalls (<see cref="Recover"/>).
/// </summary>
public sealed class LowLevelKeyboardSource(ILogger<LowLevelKeyboardSource> log) : IKeyTriggerSource
{
    Thread? thread;
    volatile uint threadId;
    volatile int hookGeneration, dispatchGeneration;
    IntPtr hook;
    Win32.LowLevelProc? proc; // keep delegate alive
    volatile HashSet<int> watched = new();
    volatile HashSet<int> chordWatched = new();
    volatile HashSet<int> idleWatched = new();
    /// <summary>A key typed within this time means the next one is typing too ("12 + 3", Ctrl and +).</summary>
    internal const int TypingMs = 4000;
    long lastTyped = -TypingMs;
    readonly KeyEdgeTracker tracker = new();
    internal KeyEdgeTracker Tracker => tracker; // tests: what the hook has reported
    TaskCompletionSource<int?>? capture;
    long eventsSeen, hookMisses;
    ControllerKeyboardWatcher? device;

    enum Note : byte { Edge, PrintScreenPassed, ControllerKey }
    readonly record struct Item(Note Kind, KeyEventArgs? Edge, int Vk = 0, bool Down = false, bool Flag = false, string? Text = null);
    // The hook callback must return fast (Windows silently drops hooks that exceed LowLevelHooksTimeout),
    // so edges are handed to a dispatch thread that runs the macro engine and logging.
    // A plain queue and an event, not an async channel: a channel wakes its reader through the thread pool, so a busy pool
    // delayed the back buttons (seen on the 2-core CI machine: more than 2 s).
    readonly System.Collections.Concurrent.ConcurrentQueue<Item> edges = new();
    readonly AutoResetEvent edgeReady = new(false);
    void Post(Item i) { edges.Enqueue(i); edgeReady.Set(); }
    Thread? dispatcher;
    const uint RehookMessage = Win32.WM_APP + 1, PingMessage = Win32.WM_APP + 2;
    static readonly TimeSpan RehookEvery = TimeSpan.FromSeconds(30);
    long lastPump = Environment.TickCount64, pingSentAt, dispatchBusySince;
    bool disposed;

    // Modifiers seen pass through untouched. When a watched key is swallowed while Win or Alt is held (the
    // controller's Share sends Win+PrintScreen style shortcuts), releasing that modifier alone would open the Start
    // menu / the menu bar: a neutral "mask" key is sent first, as AutoHotkey does.
    bool winHeld, altHeld, ctrlHeld, shiftHeld, maskPending;
    const int MaskKey = 0xE8; // unassigned virtual key
    static readonly string?[] ModNames = Enumerable.Range(0, 16).Select(m => m == 0 ? null : string.Join("+",
        new[] { (m & 1) != 0 ? "Ctrl" : null, (m & 2) != 0 ? "Alt" : null, (m & 4) != 0 ? "Shift" : null, (m & 8) != 0 ? "Win" : null }.Where(s => s is not null))).ToArray();
    string? Mods() => ModNames[(ctrlHeld ? 1 : 0) | (altHeld ? 2 : 0) | (shiftHeld ? 4 : 0) | (winHeld ? 8 : 0)]; // cached: no allocation on the hook thread

    // Last key and per-key times as plain numbers, written by the hook without allocating.
    readonly long[] lastSeenTicks = new long[256];
    long lastKeyTicks; int lastKeyVk; bool lastKeyInjected;
    public KeySignal? LastKey
    {
        get
        {
            long t = Interlocked.Read(ref lastKeyTicks);
            return t == 0 ? null : new KeySignal(lastKeyVk, lastKeyInjected, new DateTime(t, DateTimeKind.Utc).ToLocalTime());
        }
    }
    public long EventsSeen => Interlocked.Read(ref eventsSeen);
    public DateTime? LastSeen(int virtualKey)
    {
        if ((uint)virtualKey > 255) return null;
        long t = Interlocked.Read(ref lastSeenTicks[virtualKey]);
        return t == 0 ? null : new DateTime(t, DateTimeKind.Utc).ToLocalTime();
    }
    /// <summary>Releases that never arrived and were made up (on the next press, or when an auto-repeating key fell silent).</summary>
    public long LostReleases => tracker.LostReleases;
    /// <summary>Watched controller keys the hook missed and the Raw Input reader delivered.</summary>
    public long HookMisses => Interlocked.Read(ref hookMisses);
    /// <summary>Keys from the controller's own keyboard (Raw Input), watched or not; -1 when the reader is not running.</summary>
    public long ControllerKeys => device is { IsRunning: true } d ? d.KeysSeen : -1;
    public long Recoveries { get; private set; }

    public bool IsRunning => hook != IntPtr.Zero;
    public event EventHandler<KeyEventArgs>? KeyChanged;
    /// <summary>A key from the controller's keyboard reached Windows (not swallowed by the hook): (virtual key, down,
    /// delivered to the macros because the hook missed it). Raised on the dispatch thread.</summary>
    public event Action<int, bool, bool>? ControllerKeyPassed;

    public long HookSilentMs
    {
        get
        {
            long sent = Interlocked.Read(ref pingSentAt), pumped = Interlocked.Read(ref lastPump);
            return thread is null || sent <= pumped ? 0 : Environment.TickCount64 - sent;
        }
    }

    public long DispatchBusyMs { get { long b = Interlocked.Read(ref dispatchBusySince); return b == 0 ? 0 : Environment.TickCount64 - b; } }

    public void Ping()
    {
        if (threadId == 0) return;
        // one ping at a time: a ping still unanswered keeps its time, so the silence keeps growing
        if (Interlocked.Read(ref pingSentAt) <= Interlocked.Read(ref lastPump)) Interlocked.Exchange(ref pingSentAt, Environment.TickCount64);
        Win32.PostThreadMessage(threadId, PingMessage, IntPtr.Zero, IntPtr.Zero);
        // A key that was auto-repeating and went silent was let go: its release was lost (hook skipped by Windows).
        // Release it now instead of on the next press, so a held macro does not keep running.
        foreach (var vk in tracker.StaleHeld(Environment.TickCount64))
            Post(new Item(Note.Edge, new KeyEventArgs(vk, false, false, null, "soltura perdida")));
    }

    public void Start()
    {
        if (thread is not null) return;
        StartHookThread(waitReady: true);
        StartDispatcher();
        device = new ControllerKeyboardWatcher(log);
        device.Key += OnControllerKey;
        device.Start();
    }

    /// <summary>A key from the controller's keyboard reached Raw Input, so the hook did not swallow it. Raw Input thread.</summary>
    internal void OnControllerKey(int vk, bool isDown)
    {
        bool missed = watched.Contains(vk) && capture is null && !disposed;
        if (missed)
        {
            // Same tracker as the hook: an edge the hook already reported is not reported twice.
            var edge = tracker.OnEvent(vk, isDown, Environment.TickCount64);
            if (edge != KeyEdge.None)
            {
                Interlocked.Increment(ref hookMisses);
                if (edge == KeyEdge.UpThenDown) Post(new Item(Note.Edge, new KeyEventArgs(vk, false, false, null, "soltura perdida")));
                Post(new Item(Note.Edge, new KeyEventArgs(vk, edge != KeyEdge.Up, false, null, "Raw Input")));
            }
            else missed = false;
        }
        // Report presses (and the releases of delivered keys) for the log and the status page; auto-repeat is skipped.
        if (missed || (isDown && !tracker.IsDown(vk) && !passing.Contains(vk))) Post(new Item(Note.ControllerKey, null, vk, isDown, missed));
        if (!watched.Contains(vk)) { if (isDown) passing.Add(vk); else passing.Remove(vk); }
    }
    readonly HashSet<int> passing = new(); // Raw Input thread only: unwatched controller keys held now (skip their repeats)

    void StartHookThread(bool waitReady)
    {
        int gen = ++hookGeneration;
        var ready = new ManualResetEventSlim();
        proc ??= Hook;
        var t = new Thread(() => HookLoop(gen, ready)) { IsBackground = true, Name = "KeyboardHook", Priority = ThreadPriority.Highest };
        thread = t;
        Interlocked.Exchange(ref lastPump, Environment.TickCount64);
        Interlocked.Exchange(ref pingSentAt, 0);
        t.Start();
        if (waitReady) ready.Wait(3000);
    }

    void HookLoop(int gen, ManualResetEventSlim ready)
    {
        uint myId = Win32.GetCurrentThreadId();
        threadId = myId;
        var mine = Win32.SetWindowsHookEx(Win32.WH_KEYBOARD_LL, proc!, Win32.GetModuleHandle(null), 0);
        if (mine == IntPtr.Zero) log.LogError("Falha ao instalar o hook de teclado (Win32 {Err})", Marshal.GetLastWin32Error());
        else log.LogInformation("Hook de teclado instalado (thread {Tid})", myId);
        hook = mine;
        ready.Set();
        // Windows silently drops a low-level hook whose callback once runs past LowLevelHooksTimeout
        // (e.g. while the PC is busy); the keys would then reach the game. Re-hooking every 30 s
        // undoes that and keeps this hook first in the chain. No callback can run between installing the new hook
        // and removing the old one (callbacks are delivered by this thread's message loop), so nothing is lost.
        using var rehook = new Timer(_ => Win32.PostThreadMessage(myId, RehookMessage, IntPtr.Zero, IntPtr.Zero), null, RehookEvery, RehookEvery);
        while (gen == hookGeneration && Win32.GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            Interlocked.Exchange(ref lastPump, Environment.TickCount64);
            if (msg.message != RehookMessage || gen != hookGeneration) continue;
            var fresh = Win32.SetWindowsHookEx(Win32.WH_KEYBOARD_LL, proc!, Win32.GetModuleHandle(null), 0);
            if (fresh == IntPtr.Zero) { log.LogWarning("Falha ao renovar o hook de teclado (Win32 {Err})", Marshal.GetLastWin32Error()); continue; }
            var old = mine;
            mine = fresh;
            hook = fresh;
            if (old != IntPtr.Zero) Win32.UnhookWindowsHookEx(old);
        }
        if (mine != IntPtr.Zero) Win32.UnhookWindowsHookEx(mine);
        if (gen == hookGeneration) hook = IntPtr.Zero;
        log.LogInformation("Hook de teclado removido (thread {Tid}, {N} eventos vistos)", myId, Interlocked.Read(ref eventsSeen));
    }

    internal void StartDispatcher()
    {
        int gen = ++dispatchGeneration;
        dispatcher = new Thread(() => Dispatch(gen)) { IsBackground = true, Name = "KeyboardDispatch", Priority = ThreadPriority.Highest };
        dispatcher.Start();
    }

    public void Rearm()
    {
        if (threadId != 0) Win32.PostThreadMessage(threadId, RehookMessage, IntPtr.Zero, IntPtr.Zero);
    }

    /// <summary>Hook thread not pumping (its callbacks time out and Windows drops the hook) or a key handler stuck:
    /// start a fresh thread. The stuck one exits by itself if it ever returns.</summary>
    public void Recover(string why)
    {
        if (disposed || thread is null) return;
        Recoveries++;
        if (HookSilentMs > 0)
        {
            log.LogWarning("Hook de teclado sem resposta há {Ms} ms ({Why}): reinstalando em outra thread ({N}ª recuperação)", HookSilentMs, why, Recoveries);
            uint old = threadId;
            StartHookThread(waitReady: true);
            if (old != 0) Win32.PostThreadMessage(old, Win32.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        }
        if (DispatchBusyMs > 0)
        {
            log.LogWarning("Tratamento de tecla travado há {Ms} ms ({Why}): novo despacho de teclas ({N}ª recuperação)", DispatchBusyMs, why, Recoveries);
            Interlocked.Exchange(ref dispatchBusySince, 0);
            StartDispatcher();
        }
    }

    public void SetWatchedKeys(IReadOnlyCollection<int> keys)
    {
        if (keys.Count == watched.Count && keys.All(watched.Contains)) return; // same set: no churn, no log line
        var fresh = new HashSet<int>(keys);
        watched = fresh;
        // A key held while it stops being watched would never get its key-up: release it now, or its next
        // press would be taken for auto-repeat and ignored.
        foreach (var vk in tracker.Release(v => !fresh.Contains(v) && !chordWatched.Contains(v)))
            Post(new Item(Note.Edge, new KeyEventArgs(vk, false, false)));
        log.LogInformation("Teclas monitoradas: {Keys}", keys.Count == 0 ? "nenhuma (fora de jogo)" : string.Join(", ", keys.Select(Core.Domain.Names.Key)));
    }

    public void SetChordKeys(IReadOnlyCollection<int> keys)
    {
        var fresh = new HashSet<int>(keys);
        chordWatched = fresh;
        foreach (var vk in tracker.Release(v => !fresh.Contains(v) && !watched.Contains(v)))
            Post(new Item(Note.Edge, new KeyEventArgs(vk, false, false)));
        log.LogInformation("Teclas monitoradas só com Win/Alt: {Keys}", keys.Count == 0 ? "nenhuma" : string.Join(", ", keys.Select(Core.Domain.Names.Key)));
    }

    public void SetIdleKeys(IReadOnlyCollection<int> keys)
    {
        if (keys.Count == idleWatched.Count && keys.All(idleWatched.Contains)) return;
        var fresh = new HashSet<int>(keys);
        idleWatched = fresh;
        foreach (var vk in tracker.Release(v => !fresh.Contains(v) && !watched.Contains(v) && !chordWatched.Contains(v)))
            Post(new Item(Note.Edge, new KeyEventArgs(vk, false, false)));
        log.LogInformation("Teclas das pás no Windows: {Keys}", keys.Count == 0 ? "nenhuma" : string.Join(", ", keys.Select(Core.Domain.Names.Key)));
    }

    /// <summary>Hook thread. Whether a back-button key outside games is a back button (true) or somebody typing.</summary>
    internal bool TakeIdle(int vk, bool isDown, bool injected, long now)
    {
        bool mine = idleWatched.Contains(vk);
        if (mine && (tracker.IsDown(vk) || (isDown && now - lastTyped > TypingMs))) return true;
        // a keypad sign that no back button acts on may be a back button left alone: it says nothing about typing
        if (isDown && !injected && (mine || vk is < 0x6A or > 0x6F)) lastTyped = now;
        return false;
    }

    public void ReleaseAll()
    {
        var gone = tracker.Release(_ => true);
        foreach (var vk in gone) Post(new Item(Note.Edge, new KeyEventArgs(vk, false, false)));
        if (gone.Count > 0) log.LogInformation("{N} tecla(s) segurada(s) liberada(s)", gone.Count);
    }

    public async Task<int?> CaptureNextKeyAsync(TimeSpan timeout, CancellationToken token)
    {
        var tcs = new TaskCompletionSource<int?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Interlocked.Exchange(ref capture, tcs)?.TrySetResult(null);
        log.LogInformation("Aguardando tecla (captura, {Timeout} s)", timeout.TotalSeconds);
        using var reg = token.Register(() => tcs.TrySetResult(null));
        var done = await Task.WhenAny(tcs.Task, Task.Delay(timeout, CancellationToken.None)).ConfigureAwait(false);
        Interlocked.CompareExchange(ref capture, null, tcs);
        var result = done == tcs.Task ? tcs.Task.Result : null;
        log.LogInformation("Captura terminou: {Key}{Src}", result is int k ? Core.Domain.Names.Key(k) + $" (0x{k:X2})" : "nenhuma tecla", result is not null && LastKey is { Injected: true } ? " [injetada por software, ex.: Nexus]" : "");
        return result;
    }

    IntPtr Hook(int code, IntPtr wParam, IntPtr lParam)
    {
        long t0 = Core.Engine.LatencyMetric.Now();
        try { return HookCore(code, wParam, lParam); }
        finally { Core.Engine.LatencyTrace.Hook.RecordSince(t0); }
    }

    IntPtr HookCore(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code < 0) return Win32.CallNextHookEx(hook, code, wParam, lParam);
        Win32.KBDLLHOOKSTRUCT k;
        unsafe { k = *(Win32.KBDLLHOOKSTRUCT*)lParam; }
        long now = Environment.TickCount64;
        Interlocked.Exchange(ref lastPump, now);
        // GameSir Nexus emits the back-button keys with SendInput, so injected keys must be accepted
        // (macros go to the virtual pad; the only keys this app injects are the Win/Alt mask below).
        bool injected = (k.flags & Win32.LLKHF_INJECTED) != 0;
        Interlocked.Increment(ref eventsSeen);
        int msg = (int)wParam;
        bool isDown = msg is Win32.WM_KEYDOWN or Win32.WM_SYSKEYDOWN;
        int vk = (int)k.vkCode;
        if (isDown && (uint)vk < 256)
        {
            long t = DateTime.UtcNow.Ticks;
            lastSeenTicks[vk] = t;
            lastKeyVk = vk; lastKeyInjected = injected;
            Interlocked.Exchange(ref lastKeyTicks, t);
        }
        switch (vk)
        {
            case 0x5B or 0x5C: winHeld = isDown; if (!isDown && Unmask(vk)) return (IntPtr)1; break;
            case 0x12 or 0xA4 or 0xA5: altHeld = isDown; if (!isDown && Unmask(vk)) return (IntPtr)1; break;
            case 0x11 or 0xA2 or 0xA3: ctrlHeld = isDown; break;
            case 0x10 or 0xA0 or 0xA1: shiftHeld = isDown; break;
        }

        var cap = capture;
        if (cap is not null)
        {
            if (isDown) cap.TrySetResult(vk);
            // a watched key held when the capture began must still get its release, or it would stay "held"
            else if (tracker.OnEvent(vk, false, now) == KeyEdge.Up) Post(new Item(Note.Edge, new KeyEventArgs(vk, false, injected)));
            return (IntPtr)1;
        }

        bool chord = chordWatched.Contains(vk);
        bool take = watched.Contains(vk);
        if (!take && chord) take = winHeld || altHeld || tracker.IsDown(vk); // release after the modifiers
        if (!take) take = TakeIdle(vk, isDown, injected, now);
        if (!take && vk == 0x2C && isDown)
            Post(new Item(Note.PrintScreenPassed, null, vk, true, injected, Mods())); // logged by the dispatcher, not here
        if (take)
        {
            switch (tracker.OnEvent(vk, isDown, now))
            {
                case KeyEdge.Down: Post(new Item(Note.Edge, new KeyEventArgs(vk, true, injected, Mods()))); break;
                case KeyEdge.Up: Post(new Item(Note.Edge, new KeyEventArgs(vk, false, injected))); break;
                case KeyEdge.UpThenDown:
                    Post(new Item(Note.Edge, new KeyEventArgs(vk, false, injected, null, "soltura perdida")));
                    Post(new Item(Note.Edge, new KeyEventArgs(vk, true, injected, Mods())));
                    break;
            }
            if (winHeld || altHeld) maskPending = true;
            return (IntPtr)1; // swallow, including auto-repeat
        }
        return Win32.CallNextHookEx(hook, code, wParam, lParam);
    }

    /// <summary>A Win/Alt release after a swallowed key: send mask key + the release, so Windows does not see a lone press. True = the real release must be swallowed.</summary>
    bool Unmask(int modifierVk)
    {
        if (!maskPending) return false;
        maskPending = false;
        var size = Marshal.SizeOf<Win32.INPUT>();
        var inputs = new[]
        {
            new Win32.INPUT { type = Win32.INPUT_KEYBOARD, ki = new Win32.KEYBDINPUT { wVk = MaskKey } },
            new Win32.INPUT { type = Win32.INPUT_KEYBOARD, ki = new Win32.KEYBDINPUT { wVk = MaskKey, dwFlags = Win32.KEYEVENTF_KEYUP } },
            // the real release is swallowed and sent again after the mask, so the order is guaranteed
            new Win32.INPUT { type = Win32.INPUT_KEYBOARD, ki = new Win32.KEYBDINPUT { wVk = (ushort)modifierVk, dwFlags = Win32.KEYEVENTF_KEYUP } },
        };
        return Win32.SendInput(3, inputs, size) == 3;
    }

    void Dispatch(int gen)
    {
        try
        {
            for (; gen == dispatchGeneration; edgeReady.WaitOne())
                while (gen == dispatchGeneration && edges.TryDequeue(out var item))
                {
                    if (item.Kind == Note.PrintScreenPassed)
                    {
                        log.LogInformation("PrintScreen{Mods} passou para o Windows{Src}", item.Text is string m ? " (com " + m + ")" : "", item.Flag ? " [injetada]" : " [teclado/controle]");
                        continue;
                    }
                    if (item.Kind == Note.ControllerKey)
                    {
                        try { ControllerKeyPassed?.Invoke(item.Vk, item.Down, item.Flag); }
                        catch (Exception ex) { log.LogError(ex, "Erro tratando tecla do controle 0x{Vk:X2}", item.Vk); }
                        continue;
                    }
                    var e = item.Edge!;
                    if (e.IsDown) log.LogDebug("Tecla {Key}{Mods} retida (o jogo não a recebe){Src}", Core.Domain.Names.Key(e.VirtualKey), e.Modifiers is null ? "" : " (com " + e.Modifiers + ")",
                        e.Via == "Raw Input" ? " [Raw Input: o gancho não a pegou]" : e.Injected ? " [injetada, ex.: Nexus]" : " [teclado/controle]");
                    else if (e.Via == "soltura perdida") log.LogInformation("Tecla {Key}: a soltura não chegou; liberada", Core.Domain.Names.Key(e.VirtualKey));
                    Interlocked.Exchange(ref dispatchBusySince, Environment.TickCount64);
                    try { KeyChanged?.Invoke(this, e); }
                    catch (Exception ex) { log.LogError(ex, "Erro tratando tecla 0x{Vk:X2}", e.VirtualKey); }
                    finally
                    {
                        if (gen == dispatchGeneration) Interlocked.Exchange(ref dispatchBusySince, 0);
                        if (e.IsDown) Core.Engine.LatencyTrace.KeyToMacro.RecordSince(e.SeenAt);
                    }
                }
        }
        catch (Exception ex) { log.LogError(ex, "Despacho de teclas parou"); }
        finally { edgeReady.Set(); } // a replaced dispatcher may have taken the signal meant for the new one: pass it on
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        device?.Dispose();
        hookGeneration++;
        if (threadId != 0) Win32.PostThreadMessage(threadId, Win32.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        thread?.Join(1000);
        thread = null;
        hook = IntPtr.Zero;
        dispatchGeneration++; // ends the dispatcher once it wakes
        edgeReady.Set();
        dispatcher?.Join(1000);
    }
}
