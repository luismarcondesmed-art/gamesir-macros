// GameSir Macros — Saída (plugável)
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using WF = System.Windows.Forms;
public interface IOutput { void Down(int code); void Up(int code); }

public class KeyboardMouseOutput : IOutput
{
    public static readonly IntPtr Marker = new IntPtr(0x47534D43); // "GSMC": nossos eventos
    [StructLayout(LayoutKind.Sequential)] struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Sequential)] struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Explicit)] struct INPUT { [FieldOffset(0)] public uint type; [FieldOffset(8)] public MOUSEINPUT mi; [FieldOffset(8)] public KEYBDINPUT ki; }
    [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint n, INPUT[] i, int size);
    [DllImport("user32.dll")] static extern uint MapVirtualKey(uint code, uint type);
    static readonly HashSet<int> Extended = new HashSet<int> { 0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28, 0x2D, 0x2E, 0x6F, 0x90, 0xA3, 0xA5, 0x5B, 0x5C, 0x5D, 0x2C };
    public IntPtr ExtraInfo = Marker;

    void Key(int vk, bool up)
    {
        var i = new INPUT { type = 1 };
        i.ki.wVk = (ushort)vk;
        i.ki.wScan = (ushort)MapVirtualKey((uint)vk, 0);
        i.ki.dwFlags = (up ? 2u : 0u) | (Extended.Contains(vk) ? 1u : 0u) | (i.ki.wScan != 0 ? 8u : 0u);
        if (i.ki.wScan == 0) i.ki.dwFlags &= ~8u;
        i.ki.extra = ExtraInfo;
        SendInput(1, new[] { i }, Marshal.SizeOf(typeof(INPUT)));
    }
    void Mouse(int code, bool up)
    {
        var i = new INPUT { type = 0 };
        switch (code)
        {
            case 0x1001: i.mi.dwFlags = up ? 0x4u : 0x2u; break;
            case 0x1002: i.mi.dwFlags = up ? 0x10u : 0x8u; break;
            case 0x1003: i.mi.dwFlags = up ? 0x40u : 0x20u; break;
            case 0x1004: i.mi.dwFlags = up ? 0x100u : 0x80u; i.mi.mouseData = 1; break;
            case 0x1005: i.mi.dwFlags = up ? 0x100u : 0x80u; i.mi.mouseData = 2; break;
        }
        i.mi.extra = ExtraInfo;
        SendInput(1, new[] { i }, Marshal.SizeOf(typeof(INPUT)));
    }
    public void Down(int code) { if (code >= 0x1000) Mouse(code, false); else Key(code, false); }
    public void Up(int code) { if (code >= 0x1000) Mouse(code, true); else Key(code, true); }
}

