using System.Runtime.InteropServices;
using GameSirMacros.Core.Abstractions;
using GameSirMacros.Infrastructure.Native;
using Microsoft.Extensions.Logging;

namespace GameSirMacros.Infrastructure.Input;

/// <summary>
/// Global WH_KEYBOARD_LL hook on its own message-loop thread (never blocked by the UI).
/// Watched keys are reported and swallowed so games never receive the Nexus keystrokes.
/// The hook callback only classifies the event and queues it; a dispatch thread runs the macro engine.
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
    readonly KeyEdgeTracker tracker = new();
    TaskCompletionSource<int?>? capture;
    long eventsSeen;
    readonly System.Collections.Concurrent.ConcurrentDictionary<int, DateTime> lastSeen = new();
    // The hook callback must return fast (Windows silently drops hooks that exceed LowLevelHooksTimeout),
    // so edges are handed to a dispatch thread that runs the macro engine and logging.
    readonly System.Threading.Channels.Channel<KeyEventArgs> edges = System.Threading.Channels.Channel.CreateUnbounded<KeyEventArgs>(new() { SingleReader = false });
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
    string? Mods() => winHeld || altHeld || ctrlHeld || shiftHeld
        ? string.Join("+", new[] { ctrlHeld ? "Ctrl" : null, altHeld ? "Alt" : null, shiftHeld ? "Shift" : null, winHeld ? "Win" : null }.Where(s => s is not null))
        : null;

    KeySignal? lastKey;
    public KeySignal? LastKey => lastKey;
    public long EventsSeen => Interlocked.Read(ref eventsSeen);
    public DateTime? LastSeen(int virtualKey) => lastSeen.TryGetValue(virtualKey, out var t) ? t : null;
    /// <summary>Releases that never arrived and were made up when the key was pressed again.</summary>
    public long LostReleases => tracker.LostReleases;
    public long Recoveries { get; private set; }

    public bool IsRunning => hook != IntPtr.Zero;
    public event EventHandler<KeyEventArgs>? KeyChanged;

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
    }

    public void Start()
    {
        if (thread is not null) return;
        StartHookThread(waitReady: true);
        StartDispatcher();
    }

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

    void StartDispatcher()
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
            edges.Writer.TryWrite(new KeyEventArgs(vk, false, false));
        log.LogInformation("Teclas monitoradas: {Keys}", keys.Count == 0 ? "nenhuma (fora de jogo)" : string.Join(", ", keys.Select(Core.Domain.Names.Key)));
    }

    public void SetChordKeys(IReadOnlyCollection<int> keys)
    {
        var fresh = new HashSet<int>(keys);
        chordWatched = fresh;
        foreach (var vk in tracker.Release(v => !fresh.Contains(v) && !watched.Contains(v)))
            edges.Writer.TryWrite(new KeyEventArgs(vk, false, false));
        log.LogInformation("Teclas monitoradas só com Win/Alt: {Keys}", keys.Count == 0 ? "nenhuma" : string.Join(", ", keys.Select(Core.Domain.Names.Key)));
    }

    public void ReleaseAll()
    {
        var gone = tracker.Release(_ => true);
        foreach (var vk in gone) edges.Writer.TryWrite(new KeyEventArgs(vk, false, false));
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
        log.LogInformation("Captura terminou: {Key}{Src}", result is int k ? Core.Domain.Names.Key(k) + $" (0x{k:X2})" : "nenhuma tecla", result is not null && lastKey is { Injected: true } ? " [injetada por software, ex.: Nexus]" : "");
        return result;
    }

    IntPtr Hook(int code, IntPtr wParam, IntPtr lParam)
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
        if (isDown) { var t = DateTime.Now; lastSeen[vk] = t; lastKey = new KeySignal(vk, injected, t); }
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
            else if (tracker.OnEvent(vk, false, now) == KeyEdge.Up) edges.Writer.TryWrite(new KeyEventArgs(vk, false, injected));
            return (IntPtr)1;
        }

        bool chord = chordWatched.Contains(vk);
        bool take = watched.Contains(vk);
        if (!take && chord) take = winHeld || altHeld || tracker.IsDown(vk); // release after the modifiers
        if (!take && vk == 0x2C && isDown)
            log.LogInformation("PrintScreen{Mods} passou para o Windows{Src}", Mods() is string m ? " (com " + m + ")" : "", injected ? " [injetada]" : " [teclado/controle]");
        if (take)
        {
            switch (tracker.OnEvent(vk, isDown, now))
            {
                case KeyEdge.Down: edges.Writer.TryWrite(new KeyEventArgs(vk, true, injected, Mods())); break;
                case KeyEdge.Up: edges.Writer.TryWrite(new KeyEventArgs(vk, false, injected)); break;
                case KeyEdge.UpThenDown:
                    edges.Writer.TryWrite(new KeyEventArgs(vk, false, injected, "soltura perdida"));
                    edges.Writer.TryWrite(new KeyEventArgs(vk, true, injected, Mods()));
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
        var reader = edges.Reader;
        try
        {
            while (gen == dispatchGeneration && reader.WaitToReadAsync().AsTask().GetAwaiter().GetResult())
                while (gen == dispatchGeneration && reader.TryRead(out var e))
                {
                    if (e.IsDown) log.LogDebug("Tecla {Key}{Mods} retida (o jogo não a recebe){Src}", Core.Domain.Names.Key(e.VirtualKey), e.Modifiers is null ? "" : " (com " + e.Modifiers + ")", e.Injected ? " [injetada, ex.: Nexus]" : " [teclado/controle]");
                    else if (e.Modifiers is not null) log.LogInformation("Tecla {Key}: a soltura não chegou; liberada ao apertar de novo", Core.Domain.Names.Key(e.VirtualKey));
                    Interlocked.Exchange(ref dispatchBusySince, Environment.TickCount64);
                    try { KeyChanged?.Invoke(this, e); }
                    catch (Exception ex) { log.LogError(ex, "Erro tratando tecla 0x{Vk:X2}", e.VirtualKey); }
                    finally { if (gen == dispatchGeneration) Interlocked.Exchange(ref dispatchBusySince, 0); }
                }
        }
        catch (Exception ex) { log.LogError(ex, "Despacho de teclas parou"); }
    }

    public void Dispose()
    {
        if (thread is null || disposed) return;
        disposed = true;
        hookGeneration++;
        if (threadId != 0) Win32.PostThreadMessage(threadId, Win32.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        thread.Join(1000);
        thread = null;
        hook = IntPtr.Zero;
        edges.Writer.TryComplete();
        dispatcher?.Join(1000);
    }
}
