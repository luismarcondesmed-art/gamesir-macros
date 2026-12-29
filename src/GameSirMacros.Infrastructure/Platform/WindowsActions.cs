using System.Runtime.InteropServices;
using GameSirMacros.Core.Domain;
using GameSirMacros.Infrastructure.Native;

namespace GameSirMacros.Infrastructure.Platform;

/// <summary>What a back button does in Windows outside games, sent as the key or shortcut Windows already has for it.</summary>
public static class WindowsActions
{
    const int Win = 0x5B, Alt = 0x12, Shift = 0x10;

    /// <summary>Virtual keys pressed in order and released in reverse; empty = nothing to send.</summary>
    public static int[] KeysFor(PaddleAction a) => a switch
    {
        PaddleAction.PlayPause => new[] { 0xB3 },
        PaddleAction.NextTrack => new[] { 0xB0 },
        PaddleAction.PreviousTrack => new[] { 0xB1 },
        PaddleAction.VolumeUp => new[] { 0xAF },
        PaddleAction.VolumeDown => new[] { 0xAE },
        PaddleAction.Mute => new[] { 0xAD },
        PaddleAction.SwitchWindow => new[] { Alt, 0x09 },
        PaddleAction.TaskView => new[] { Win, 0x09 },
        PaddleAction.ShowDesktop => new[] { Win, 'D' },
        PaddleAction.Snip => new[] { Win, Shift, 'S' },
        PaddleAction.GameBar => new[] { Win, 'G' },
        _ => Array.Empty<int>(),
    };

    public static bool Repeats(PaddleAction a) => a is PaddleAction.VolumeUp or PaddleAction.VolumeDown;

    /// <summary>False when Windows refused the keys (e.g. an administrator window is in front).</summary>
    public static bool Send(PaddleAction a)
    {
        var keys = KeysFor(a);
        if (keys.Length == 0) return true;
        static Win32.INPUT Key(int vk, uint flags) => new() { type = Win32.INPUT_KEYBOARD, ki = new Win32.KEYBDINPUT { wVk = (ushort)vk, dwFlags = flags } };
        var inputs = keys.Select(k => Key(k, 0)).Concat(Enumerable.Reverse(keys).Select(k => Key(k, Win32.KEYEVENTF_KEYUP))).ToArray();
        return Win32.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Win32.INPUT>()) == inputs.Length;
    }
}
