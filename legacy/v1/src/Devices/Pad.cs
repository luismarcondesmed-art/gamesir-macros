// Controle: leitura do controle físico (XInput) + controle virtual Xbox 360 (ViGEmBus).
// O estado do físico é repassado ao virtual e a macro é sobreposta (botões apertados pela macro).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

public static class Pad
{
    // ── XInput ──
    [StructLayout(LayoutKind.Sequential)] public struct XState { public uint Packet; public ushort Buttons; public byte LT, RT; public short LX, LY, RX, RY; }
    [DllImport("xinput1_4.dll")] static extern uint XInputGetState(uint i, out XState s);

    // Códigos de passo para o controle (0x2001..)
    static readonly string[] Names = { "", "A", "B", "X", "Y", "LB", "RB", "View (Back)", "Menu (Start)", "LS (clique)", "RS (clique)",
        "D-pad ↑", "D-pad ↓", "D-pad ←", "D-pad →", "Botão Xbox", "LT", "RT", "LS ↑", "LS ↓", "LS ←", "LS →", "RS ↑", "RS ↓", "RS ←", "RS →" };
    static readonly ushort[] Bits = { 0, 0x1000, 0x2000, 0x4000, 0x8000, 0x0100, 0x0200, 0x0020, 0x0010, 0x0040, 0x0080, 0x0001, 0x0002, 0x0004, 0x0008, 0x0400 };
    public static string Name(int c) { int i = c - 0x2000; return i > 0 && i < Names.Length ? "Controle: " + Names[i] : "0x" + c.ToString("X"); }

    static readonly Dictionary<int, int> active = new Dictionary<int, int>(); // código -> contagem
    public static void Set(int code, bool on)
    {
        lock (active)
        {
            int n; active.TryGetValue(code, out n);
            n = on ? n + 1 : Math.Max(0, n - 1);
            if (n == 0) active.Remove(code); else active[code] = n;
        }
        dirty = true;
    }

    public static Action<int> CapturePad;               // + Botão do controle
    public static volatile bool VirtualWanted;
    public static string Status = "Controle virtual desligado.";
    public static int PhysSlot = -1, VirtSlot = -1;
    static volatile bool dirty; static Thread th; static ViGEm vg;
    static readonly int[] SlotOrder = { 0, 1, 2, 3 };

    public static void Start() { th = new Thread(Loop) { IsBackground = true, Priority = ThreadPriority.AboveNormal }; th.Start(); }

    static int Mask(XState s)
    {
        int m = s.Buttons;
        if (s.LT > 128) m |= 1 << 16; if (s.RT > 128) m |= 1 << 17;
        if (s.LY > 24000) m |= 1 << 18; if (s.LY < -24000) m |= 1 << 19; if (s.LX < -24000) m |= 1 << 20; if (s.LX > 24000) m |= 1 << 21;
        if (s.RY > 24000) m |= 1 << 22; if (s.RY < -24000) m |= 1 << 23; if (s.RX < -24000) m |= 1 << 24; if (s.RX > 24000) m |= 1 << 25;
        return m;
    }
    static int CodeForBit(int bit)
    {
        if (bit >= 16) return 0x2010 + (bit - 16);
        ushort b = (ushort)(1 << bit);
        for (int i = 1; i < Bits.Length; i++) if (Bits[i] == b) return 0x2000 + i;
        return 0;
    }

    static void Loop()
    {
        int lastMask = 0; int lastSubmit = 0; int lastPhys = -2;
        Log.Info("Controle", "Leitura do controle iniciada (XInput)");
        while (true)
        {
            try
            {
                // Liga/desliga o controle virtual
                if (VirtualWanted && vg == null) PlugVirtual();
                if (!VirtualWanted && vg != null) { Log.Info("Virtual", "Desligando controle virtual"); vg.Dispose(); vg = null; VirtSlot = -1; Status = "Controle virtual desligado."; }

                // Acha o físico (qualquer slot conectado que não seja o virtual)
                XState st = new XState(); bool ok = false;
                if (PhysSlot >= 0 && PhysSlot != VirtSlot && XInputGetState((uint)PhysSlot, out st) == 0) ok = true;
                else
                {
                    PhysSlot = -1;
                    foreach (var i in SlotOrder) if (i != VirtSlot && XInputGetState((uint)i, out st) == 0) { PhysSlot = i; ok = true; break; }
                }
                if (!ok) st = new XState();
                if (PhysSlot != lastPhys) { if (PhysSlot >= 0) Log.Info("Controle", "Controle físico detectado no slot XInput " + PhysSlot + " (jogador " + (PhysSlot + 1) + ")"); else Log.Warn("Controle", "Controle físico desconectado"); lastPhys = PhysSlot; }

                int mask = Mask(st);
                int changed = mask ^ lastMask;
                if (changed != 0)
                {
                    for (int bit = 0; bit < 26; bit++)
                    {
                        if ((changed & (1 << bit)) == 0) continue;
                        int code = CodeForBit(bit); if (code == 0) continue;
                        bool down = (mask & (1 << bit)) != 0;
                        if (down && CapturePad != null) { var c = CapturePad; CapturePad = null; Log.Info("Captura", "Botão do controle capturado: " + Name(code)); c(code); }
                        var rec = Engine.Recorder; if (rec != null) rec(code, !down, Environment.TickCount);
                    }
                    lastMask = mask;
                }

                if (vg != null && (changed != 0 || dirty || st.LX != 0 || st.LY != 0 || st.RX != 0 || st.RY != 0 || Environment.TickCount - lastSubmit > 100))
                {
                    dirty = false; lastSubmit = Environment.TickCount;
                    vg.Submit(Compose(st));
                }
            }
            catch (Exception e) { Log.Error("Virtual", e); Status = "Erro no controle virtual: " + e.Message; if (vg != null) { try { vg.Dispose(); } catch { } vg = null; } VirtualWanted = false; }
            Thread.Sleep(vg != null ? 2 : 8);
        }
    }

    static XState Compose(XState s)
    {
        int[] codes; lock (active) codes = active.Keys.ToArray();
        foreach (var c in codes)
        {
            int i = c - 0x2000;
            if (i >= 1 && i < Bits.Length) s.Buttons |= Bits[i];
            switch (c)
            {
                case 0x2010: s.LT = 255; break; case 0x2011: s.RT = 255; break;
                case 0x2012: s.LY = 32767; break; case 0x2013: s.LY = -32768; break; case 0x2014: s.LX = -32768; break; case 0x2015: s.LX = 32767; break;
                case 0x2016: s.RY = 32767; break; case 0x2017: s.RY = -32768; break; case 0x2018: s.RX = -32768; break; case 0x2019: s.RX = 32767; break;
            }
        }
        return s;
    }

    static void PlugVirtual()
    {
        var before = new HashSet<int>(); XState t;
        for (int i = 0; i < 4; i++) if (XInputGetState((uint)i, out t) == 0) before.Add(i);
        Log.Info("Virtual", "Criando controle virtual. Slots físicos antes: [" + string.Join(",", before) + "]");
        try { vg = ViGEm.Open(); }
        catch (Exception e) { Log.Error("Virtual", e.Message); Status = e.Message; VirtualWanted = false; vg = null; return; }
        vg.Submit(new XState());
        for (int k = 0; k < 40 && VirtSlot < 0; k++)
        {
            Thread.Sleep(50);
            for (int i = 0; i < 4; i++) if (!before.Contains(i) && XInputGetState((uint)i, out t) == 0) { VirtSlot = i; break; }
        }
        Log.Info("Virtual", "Controle virtual ativo, slot " + VirtSlot + "; físico slot " + PhysSlot);
        Status = "Controle virtual ATIVO" + (VirtSlot >= 0 ? " (jogador " + (VirtSlot + 1) + ")" : "") + (PhysSlot >= 0 ? " · físico: jogador " + (PhysSlot + 1) : "");
    }
    // Autoteste: cria o controle virtual, aperta A, confere via XInput e remove.
    public static int VirtualSelfTest(string outPath)
    {
        var log = new List<string>(); bool ok = false;
        try
        {
            var before = new HashSet<int>(); XState t;
            for (int i = 0; i < 4; i++) if (XInputGetState((uint)i, out t) == 0) before.Add(i);
            log.Add("Slots antes: [" + string.Join(",", before) + "]");
            using (var v = ViGEm.Open())
            {
                int slot = -1;
                for (int k = 0; k < 60 && slot < 0; k++) { v.Submit(new XState()); Thread.Sleep(50); for (int i = 0; i < 4; i++) if (!before.Contains(i) && XInputGetState((uint)i, out t) == 0) { slot = i; break; } }
                log.Add("Slot do virtual: " + slot);
                if (slot >= 0)
                {
                    v.Submit(new XState { Buttons = 0x1000, RT = 255 }); Thread.Sleep(100);
                    XInputGetState((uint)slot, out t);
                    log.Add(string.Format("Lido com A+RT: botões=0x{0:X4} RT={1}", t.Buttons, t.RT));
                    ok = (t.Buttons & 0x1000) != 0 && t.RT == 255;
                    v.Submit(new XState()); Thread.Sleep(100); XInputGetState((uint)slot, out t);
                    log.Add(string.Format("Lido após soltar: botões=0x{0:X4} RT={1}", t.Buttons, t.RT));
                    ok = ok && t.Buttons == 0 && t.RT == 0;
                }
            }
        }
        catch (Exception e) { log.Add("ERRO: " + e.Message); Log.Error("Virtual", e); }
        log.Add(ok ? "RESULTADO: OK" : "RESULTADO: FALHOU");
        foreach (var l in log) Log.Info("Autoteste", l);
        System.IO.File.WriteAllLines(outPath, log); Log.Flush();
        return ok ? 0 : 1;
    }
    public static bool DriverInstalled() { try { return ViGEm.FindPath() != null; } catch { return false; } }
}

// Cliente mínimo do ViGEmBus (IOCTLs do ViGEmBus 1.x, alvo Xbox 360 com fio).
public sealed class ViGEm : IDisposable
{
    static readonly Guid BusGuid = new Guid("96E42B22-F5E9-42F8-B043-ED0F932F014F");
    const uint IOCTL_PLUGIN = 0x2AA004, IOCTL_UNPLUG = 0x2AA008, IOCTL_CHECK_VERSION = 0x2AA00C, IOCTL_WAIT_READY = 0x2AA010, IOCTL_XUSB_SUBMIT = 0x2AA804;
    SafeFileHandle h; uint serial;

    [StructLayout(LayoutKind.Sequential)] struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid g; public int Flags; public IntPtr Reserved; }
    [DllImport("setupapi.dll", SetLastError = true)] static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr e, IntPtr hwnd, int flags);
    [DllImport("setupapi.dll", SetLastError = true)] static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr dev, ref Guid g, int idx, ref SP_DEVICE_INTERFACE_DATA d);
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref SP_DEVICE_INTERFACE_DATA d, IntPtr detail, int size, out int req, IntPtr info);
    [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern SafeFileHandle CreateFile(string p, uint access, uint share, IntPtr sa, uint disp, uint flags, IntPtr tmpl);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] inb, int inl, byte[] outb, int outl, out int ret, IntPtr ov);

    public static string FindPath()
    {
        var g = BusGuid;
        IntPtr set = SetupDiGetClassDevs(ref g, IntPtr.Zero, IntPtr.Zero, 0x12); // PRESENT | DEVICEINTERFACE
        if (set == new IntPtr(-1)) return null;
        try
        {
            var d = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf(typeof(SP_DEVICE_INTERFACE_DATA)) };
            if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref g, 0, ref d)) return null;
            int req; SetupDiGetDeviceInterfaceDetail(set, ref d, IntPtr.Zero, 0, out req, IntPtr.Zero);
            IntPtr buf = Marshal.AllocHGlobal(req);
            try
            {
                Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
                if (!SetupDiGetDeviceInterfaceDetail(set, ref d, buf, req, out req, IntPtr.Zero)) return null;
                return Marshal.PtrToStringUni(buf + 4);
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
    }

    static byte[] U32s(params uint[] v) { var b = new byte[v.Length * 4]; for (int i = 0; i < v.Length; i++) BitConverter.GetBytes(v[i]).CopyTo(b, i * 4); return b; }
    bool Ioctl(uint code, byte[] inb) { int r; return DeviceIoControl(h, code, inb, inb.Length, null, 0, out r, IntPtr.Zero); }

    public static ViGEm Open()
    {
        var path = FindPath();
        if (path == null) throw new Exception("Driver ViGEmBus não encontrado. Instale o ViGEmBus e reinicie o app.");
        Log.Info("ViGEm", "Barramento: " + path);
        var v = new ViGEm();
        v.h = CreateFile(path, 0xC0000000, 3, IntPtr.Zero, 3, 0x80, IntPtr.Zero);
        if (v.h.IsInvalid) throw new Exception("Não consegui abrir o ViGEmBus (erro " + Marshal.GetLastWin32Error() + ").");
        if (!v.Ioctl(IOCTL_CHECK_VERSION, U32s(8, 1))) { v.Dispose(); throw new Exception("Versão do ViGEmBus incompatível (erro " + Marshal.GetLastWin32Error() + ")."); }
        for (uint s = 1; s <= 16; s++)
        {
            var b = new byte[16]; U32s(16, s, 0).CopyTo(b, 0); BitConverter.GetBytes((ushort)0x045E).CopyTo(b, 12); BitConverter.GetBytes((ushort)0x028E).CopyTo(b, 14);
            if (v.Ioctl(IOCTL_PLUGIN, b)) { v.serial = s; Log.Info("ViGEm", "Alvo X360 conectado, serial " + s); break; }
            Log.Debug("ViGEm", "Serial " + s + " indisponível (erro " + Marshal.GetLastWin32Error() + ")");
        }
        if (v.serial == 0) { v.Dispose(); throw new Exception("O ViGEmBus recusou criar o controle virtual (erro " + Marshal.GetLastWin32Error() + ")."); }
        if (!v.Ioctl(IOCTL_WAIT_READY, U32s(8, v.serial))) Log.Debug("ViGEm", "WAIT_READY não suportado/falhou (erro " + Marshal.GetLastWin32Error() + "), seguindo");
        return v;
    }

    public void Submit(Pad.XState s)
    {
        var b = new byte[20];
        U32s(20, serial).CopyTo(b, 0);
        BitConverter.GetBytes(s.Buttons).CopyTo(b, 8); b[10] = s.LT; b[11] = s.RT;
        BitConverter.GetBytes(s.LX).CopyTo(b, 12); BitConverter.GetBytes(s.LY).CopyTo(b, 14);
        BitConverter.GetBytes(s.RX).CopyTo(b, 16); BitConverter.GetBytes(s.RY).CopyTo(b, 18);
        if (!Ioctl(IOCTL_XUSB_SUBMIT, b)) throw new Exception("falha ao enviar estado (erro " + Marshal.GetLastWin32Error() + ")");
    }

    public void Dispose()
    {
        if (h != null && !h.IsInvalid) { if (serial != 0) { Ioctl(IOCTL_UNPLUG, U32s(8, serial)); Log.Info("ViGEm", "Alvo serial " + serial + " desconectado"); } h.Dispose(); }
        h = null;
    }
}


