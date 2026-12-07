// GameSir Macros — Motor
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
public static class Engine
{
    public static Config Cfg;
    public static IOutput Output = new KeyboardMouseOutput();
    public static Action<int, bool> CaptureKey;          // captura de tecla (Detectar / + Tecla)
    public static Action<int, bool, int> Recorder;       // gravação: código, solto?, tick
    public static Action<string> TriggerSeen;            // aviso visual
    public static IntPtr OurWindow;
    public static bool AllowTestTriggers;
    public static readonly IntPtr TestMarker = new IntPtr(0x47534D54);
    public static int OwnEventsSeen;
    public static void Down(int code) { if (code >= 0x2000) Pad.Set(code, true); else Output.Down(code); }
    public static void Up(int code) { if (code >= 0x2000) Pad.Set(code, false); else Output.Up(code); }

    delegate IntPtr HookProc(int code, IntPtr w, IntPtr l);
    [StructLayout(LayoutKind.Sequential)] struct KBD { public uint vk, scan, flags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Sequential)] struct MSLL { public int x, y; public uint data, flags, time; public IntPtr extra; }
    [DllImport("user32.dll")] static extern IntPtr SetWindowsHookEx(int id, HookProc p, IntPtr mod, uint tid);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr h, int c, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr h);
    [DllImport("kernel32.dll")] static extern IntPtr GetModuleHandle(string n);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    static HookProc kp, mp; static IntPtr kh, mh;
    static readonly Dictionary<int, Runner> runners = new Dictionary<int, Runner>();
    static readonly HashSet<int> held = new HashSet<int>();

    public static void Start()
    {
        kp = KeyHook; mp = MouseHook;
        kh = SetWindowsHookEx(13, kp, GetModuleHandle(null), 0);
        mh = SetWindowsHookEx(14, mp, GetModuleHandle(null), 0);
        if (kh == IntPtr.Zero) Log.Error("Hook", "Falha ao instalar hook de teclado (erro " + Marshal.GetLastWin32Error() + ")"); else Log.Info("Hook", "Hook de teclado instalado");
        if (mh == IntPtr.Zero) Log.Error("Hook", "Falha ao instalar hook de mouse (erro " + Marshal.GetLastWin32Error() + ")"); else Log.Info("Hook", "Hook de mouse instalado");
    }
    public static void Stop() { Log.Info("Hook", "Removendo hooks"); StopAll(); if (kh != IntPtr.Zero) UnhookWindowsHookEx(kh); if (mh != IntPtr.Zero) UnhookWindowsHookEx(mh); }
    public static void StopAll() { lock (runners) { foreach (var r in runners.Values) r.Cancel(); runners.Clear(); } }

    static IntPtr KeyHook(int code, IntPtr w, IntPtr l)
    {
        if (code >= 0)
        {
            var k = (KBD)Marshal.PtrToStructure(l, typeof(KBD));
            bool up = (int)w == 0x101 || (int)w == 0x105;
            int vk = (int)k.vk;
            if (k.extra == KeyboardMouseOutput.Marker) { Interlocked.Increment(ref OwnEventsSeen); return CallNextHookEx(kh, code, w, l); }
            bool injected = (k.flags & 0x10) != 0;
            if (CaptureKey != null && !injected) { var c = CaptureKey; if (!up) { CaptureKey = null; Log.Info("Captura", "Tecla capturada: " + CodeName(vk) + " (VK 0x" + vk.ToString("X2") + ")"); c(vk, false); } return (IntPtr)1; }
            if (Recorder != null && !injected) { Recorder(vk, up, Environment.TickCount); return CallNextHookEx(kh, code, w, l); }
            if (injected && !(AllowTestTriggers && k.extra == TestMarker)) return CallNextHookEx(kh, code, w, l);
            var cfg = Cfg;
            if (cfg != null && cfg.Enabled)
                foreach (var b in cfg.Buttons)
                    if (b.Enabled && b.TriggerVk == vk)
                    {
                        if (!up) { if (held.Add(vk)) { Log.Debug("Gatilho", b.Name + " pressionado (" + CodeName(vk) + ", modo " + b.Mode + ")"); OnPress(b); if (TriggerSeen != null) TriggerSeen(b.Name); } }
                        else { held.Remove(vk); Log.Debug("Gatilho", b.Name + " solto"); OnRelease(b); }
                        return (IntPtr)1; // engole a tecla do Nexus
                    }
        }
        return CallNextHookEx(kh, code, w, l);
    }
    static IntPtr MouseHook(int code, IntPtr w, IntPtr l)
    {
        if (code >= 0 && Recorder != null)
        {
            var m = (MSLL)Marshal.PtrToStructure(l, typeof(MSLL));
            if (m.extra != KeyboardMouseOutput.Marker && (m.flags & 1) == 0 && GetForegroundWindow() != OurWindow)
            {
                int msg = (int)w, c = 0; bool up = false;
                switch (msg)
                {
                    case 0x201: c = 0x1001; break; case 0x202: c = 0x1001; up = true; break;
                    case 0x204: c = 0x1002; break; case 0x205: c = 0x1002; up = true; break;
                    case 0x207: c = 0x1003; break; case 0x208: c = 0x1003; up = true; break;
                    case 0x20B: c = ((m.data >> 16) & 0xFFFF) == 1 ? 0x1004 : 0x1005; break;
                    case 0x20C: c = ((m.data >> 16) & 0xFFFF) == 1 ? 0x1004 : 0x1005; up = true; break;
                }
                if (c != 0) Recorder(c, up, Environment.TickCount);
            }
        }
        return CallNextHookEx(mh, code, w, l);
    }

    static void OnPress(ButtonCfg b)
    {
        lock (runners)
        {
            Runner r;
            bool running = runners.TryGetValue(b.TriggerVk, out r) && r.Alive;
            if (b.Mode == 2 && running) { Log.Info("Macro", b.Name + ": liga/desliga -> parando"); r.Cancel(); runners.Remove(b.TriggerVk); return; }
            if (running) { Log.Debug("Macro", b.Name + ": já em execução, ignorado"); return; }
            r = new Runner(b, b.Mode != 0);
            runners[b.TriggerVk] = r; r.Start();
        }
    }
    static void OnRelease(ButtonCfg b)
    {
        if (b.Mode != 1 && b.Mode != 3) return;
        lock (runners) { Runner r; if (runners.TryGetValue(b.TriggerVk, out r)) { r.Cancel(); runners.Remove(b.TriggerVk); } }
    }
    public static void TestRun(ButtonCfg b) { lock (runners) { var r = new Runner(b, false); runners[-1] = r; r.Start(); } }

    class Runner
    {
        readonly ButtonCfg b; readonly bool loop; volatile bool stop; Thread t;
        readonly HashSet<int> down = new HashSet<int>();
        public bool Alive { get { return t != null && t.IsAlive && !stop; } }
        public Runner(ButtonCfg b, bool loop) { this.b = b; this.loop = loop; }
        public void Start() { t = new Thread(Run) { IsBackground = true, Priority = ThreadPriority.AboveNormal }; t.Start(); }
        public void Cancel() { stop = true; }
        bool Wait(int ms) { var end = Environment.TickCount + ms; while (!stop) { int left = end - Environment.TickCount; if (left <= 0) return true; Thread.Sleep(Math.Min(left, 5)); } return false; }
        int t0, loops;
        void Run()
        {
            t0 = Environment.TickCount; loops = 0;
            try
            {
                var steps = b.Steps.ToList();
                if (steps.Count == 0) { Log.Warn("Macro", b.Name + ": sem passos"); return; }
                Log.Info("Macro", b.Name + " \"" + b.MacroName + "\" iniciada: " + steps.Count + " passos, " + (loop ? "repetindo, intervalo " + b.IntervalMs + " ms" : "uma vez"));
                do
                {
                    foreach (var s in steps)
                    {
                        if (stop) break;
                        if (s.Kind == 0) { Engine.Down(s.Code); down.Add(s.Code); }
                        else if (s.Kind == 1) { Engine.Up(s.Code); down.Remove(s.Code); }
                        else if (!Wait(Math.Max(0, s.Ms))) break;
                    }
                    loops++;
                    if (!loop || stop) break;
                    Wait(Math.Max(1, b.IntervalMs));
                } while (!stop);
            }
            catch (Exception ex) { Log.Error("Macro", ex); }
            finally { foreach (var c in down.ToList()) Engine.Up(c); down.Clear(); stop = true; Log.Info("Macro", b.Name + " terminada após " + (Environment.TickCount - t0) + " ms, " + loops + " ciclo(s)"); }
        }
    }

    public static string CodeName(int c)
    {
        switch (c)
        {
            case 0x1001: return "Clique esquerdo"; case 0x1002: return "Clique direito"; case 0x1003: return "Clique do meio";
            case 0x1004: return "Mouse 4"; case 0x1005: return "Mouse 5";
            case 0x6F: return "Num /"; case 0x6A: return "Num *"; case 0x6D: return "Num -"; case 0x6B: return "Num +";
            case 0x20: return "Espaço"; case 0x0D: return "Enter"; case 0x1B: return "Esc"; case 0x09: return "Tab";
            case 0xA0: return "Shift esq."; case 0xA1: return "Shift dir."; case 0xA2: return "Ctrl esq."; case 0xA3: return "Ctrl dir."; case 0xA4: return "Alt esq."; case 0xA5: return "Alt dir.";
        }
        if (c >= 0x2000) return Pad.Name(c);
        if (c >= 0x30 && c <= 0x39) return ((char)c).ToString();
        if (c >= 0x41 && c <= 0x5A) return ((char)c).ToString();
        if (c >= 0x60 && c <= 0x69) return "Num " + (c - 0x60);
        if (c >= 0x70 && c <= 0x87) return "F" + (c - 0x6F);
        return ((WF.Keys)c).ToString();
    }
}


