using System.Runtime.InteropServices;
using GameSirMacros.Core.Abstractions;
using GameSirMacros.Infrastructure.Native;
using Microsoft.Extensions.Logging;

namespace GameSirMacros.Infrastructure.Input;

/// <summary>
/// Global WH_KEYBOARD_LL hook on its own message-loop thread (never blocked by the UI).
/// Watched keys are reported and swallowed so games never receive the Nexus keystrokes.
/// </summary>
public sealed class LowLevelKeyboardSource(ILogger<LowLevelKeyboardSource> log) : IKeyTriggerSource
{
    Thread? thread;
    uint threadId;
    IntPtr hook;
    Win32.LowLevelProc? proc; // keep delegate alive
    volatile HashSet<int> watched = new();
    volatile HashSet<int> chordWatched = new();
    readonly HashSet<int> down = new();
    TaskCompletionSource<int?>? capture;
    long eventsSeen;
    readonly System.Collections.Concurrent.ConcurrentDictionary<int, DateTime> lastSeen = new();
    // The hook callback must return fast (Windows silently drops hooks that exceed LowLevelHooksTimeout),
    // so edges are handed to a dispatch thread that runs the macro engine and logging.
    readonly System.Threading.Channels.Channel<KeyEventArgs> edges = System.Threading.Channels.Channel.CreateUnbounded<KeyEventArgs>(new() { SingleReader = true });
    Thread? dispatcher;
    const uint RehookMessage = Win32.WM_APP + 1;
    static readonly TimeSpan RehookEvery = TimeSpan.FromSeconds(30);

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

    public bool IsRunning => hook != IntPtr.Zero;
    public event EventHandler<KeyEventArgs>? KeyChanged;

    public void Start()
    {
        if (thread is not null) return;
        var ready = new ManualResetEventSlim();
        thread = new Thread(() =>
        {
            threadId = Win32.GetCurrentThreadId();
            proc = Hook;
            hook = Win32.SetWindowsHookEx(Win32.WH_KEYBOARD_LL, proc, Win32.GetModuleHandle(null), 0);
            if (hook == IntPtr.Zero) log.LogError("Falha ao instalar o hook de teclado (Win32 {Err})", Marshal.GetLastWin32Error());
            else log.LogInformation("Hook de teclado instalado (thread {Tid})", threadId);
            ready.Set();
            // Windows silently drops a low-level hook whose callback once runs past LowLevelHooksTimeout
            // (e.g. while the PC is busy); the keys would then reach the game. Re-hooking every 30 s
            // undoes that and keeps this hook first in the chain.
            using var rehook = new Timer(_ => Win32.PostThreadMessage(threadId, RehookMessage, IntPtr.Zero, IntPtr.Zero), null, RehookEvery, RehookEvery);
            while (Win32.GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                if (msg.message != RehookMessage) continue;
                var fresh = Win32.SetWindowsHookEx(Win32.WH_KEYBOARD_LL, proc, Win32.GetModuleHandle(null), 0);
                if (fresh == IntPtr.Zero) { log.LogWarning("Falha ao renovar o hook de teclado (Win32 {Err})", Marshal.GetLastWin32Error()); continue; }
                var old = hook;
                hook = fresh;
                if (old != IntPtr.Zero) Win32.UnhookWindowsHookEx(old);
            }
            if (hook != IntPtr.Zero) Win32.UnhookWindowsHookEx(hook);
            hook = IntPtr.Zero;
            log.LogInformation("Hook de teclado removido ({N} eventos vistos)", Interlocked.Read(ref eventsSeen));
        })
        { IsBackground = true, Name = "KeyboardHook", Priority = ThreadPriority.Highest };
        thread.Start();
        dispatcher = new Thread(Dispatch) { IsBackground = true, Name = "KeyboardDispatch", Priority = ThreadPriority.Highest };
        dispatcher.Start();
        ready.Wait(3000);
    }

    public void Rearm()
    {
        if (threadId != 0) Win32.PostThreadMessage(threadId, RehookMessage, IntPtr.Zero, IntPtr.Zero);
    }

    public void SetWatchedKeys(IReadOnlyCollection<int> keys)
    {
        if (keys.Count == watched.Count && keys.All(watched.Contains)) return; // same set: no churn, no log line
        var fresh = new HashSet<int>(keys);
        watched = fresh;
        // A key held while it stops being watched would never get its key-up: release it now, or its next
        // press would be taken for auto-repeat and ignored.
        lock (down)
            foreach (var vk in down.Where(v => !fresh.Contains(v)).ToList())
            {
                down.Remove(vk);
                edges.Writer.TryWrite(new KeyEventArgs(vk, false, false));
            }
        log.LogInformation("Teclas monitoradas: {Keys}", string.Join(", ", keys.Select(Core.Domain.Names.Key)));
    }

    public void SetChordKeys(IReadOnlyCollection<int> keys)
    {
        chordWatched = new HashSet<int>(keys);
        lock (down)
            foreach (var vk in down.Where(v => !keys.Contains(v) && !watched.Contains(v)).ToList())
            {
                down.Remove(vk);
                edges.Writer.TryWrite(new KeyEventArgs(vk, false, false));
            }
        log.LogInformation("Teclas monitoradas só com Win/Alt: {Keys}", keys.Count == 0 ? "nenhuma" : string.Join(", ", keys.Select(Core.Domain.Names.Key)));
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
            return (IntPtr)1;
        }

        bool chord = chordWatched.Contains(vk);
        bool take = watched.Contains(vk);
        if (!take && chord) { if (winHeld || altHeld) take = true; else lock (down) take = down.Contains(vk); } // release after the modifiers
        if (!take && vk == 0x2C && isDown)
            log.LogInformation("PrintScreen{Mods} passou para o Windows{Src}", Mods() is string m ? " (com " + m + ")" : "", injected ? " [injetada]" : " [teclado/controle]");
        if (take)
        {
            bool changed;
            lock (down) changed = isDown ? down.Add(vk) : down.Remove(vk);
            if (changed) edges.Writer.TryWrite(new KeyEventArgs(vk, isDown, injected, isDown ? Mods() : null));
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

    void Dispatch()
    {
        var reader = edges.Reader;
        try
        {
            while (reader.WaitToReadAsync().AsTask().GetAwaiter().GetResult())
                while (reader.TryRead(out var e))
                {
                    if (e.IsDown) log.LogDebug("Tecla {Key}{Mods} retida (o jogo não a recebe){Src}", Core.Domain.Names.Key(e.VirtualKey), e.Modifiers is null ? "" : " (com " + e.Modifiers + ")", e.Injected ? " [injetada, ex.: Nexus]" : " [teclado/controle]");
                    try { KeyChanged?.Invoke(this, e); }
                    catch (Exception ex) { log.LogError(ex, "Erro tratando tecla 0x{Vk:X2}", e.VirtualKey); }
                }
        }
        catch (Exception ex) { log.LogError(ex, "Despacho de teclas parou"); }
    }

    public void Dispose()
    {
        if (thread is null) return;
        Win32.PostThreadMessage(threadId, Win32.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        thread.Join(1000);
        thread = null;
        edges.Writer.TryComplete();
        dispatcher?.Join(1000);
    }
}
