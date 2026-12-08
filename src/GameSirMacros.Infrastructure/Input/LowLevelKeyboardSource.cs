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

    public void SetWatchedKeys(IReadOnlyCollection<int> keys)
    {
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
        // (this app never injects keys itself; macros go to the virtual pad).
        bool injected = (k.flags & Win32.LLKHF_INJECTED) != 0;
        Interlocked.Increment(ref eventsSeen);
        int msg = (int)wParam;
        bool isDown = msg is Win32.WM_KEYDOWN or Win32.WM_SYSKEYDOWN;
        int vk = (int)k.vkCode;
        if (isDown) { var t = DateTime.Now; lastSeen[vk] = t; lastKey = new KeySignal(vk, injected, t); }

        var cap = capture;
        if (cap is not null)
        {
            if (isDown) cap.TrySetResult(vk);
            return (IntPtr)1;
        }

        if (watched.Contains(vk))
        {
            bool changed;
            lock (down) changed = isDown ? down.Add(vk) : down.Remove(vk);
            if (changed) edges.Writer.TryWrite(new KeyEventArgs(vk, isDown, injected));
            return (IntPtr)1; // swallow, including auto-repeat
        }
        return Win32.CallNextHookEx(hook, code, wParam, lParam);
    }

    void Dispatch()
    {
        var reader = edges.Reader;
        try
        {
            while (reader.WaitToReadAsync().AsTask().GetAwaiter().GetResult())
                while (reader.TryRead(out var e))
                {
                    if (e.IsDown) log.LogDebug("Tecla {Key} retida (o jogo não a recebe){Src}", Core.Domain.Names.Key(e.VirtualKey), e.Injected ? " [injetada, ex.: Nexus]" : " [teclado físico]");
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
