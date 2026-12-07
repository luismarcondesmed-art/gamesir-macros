namespace NativeProbe;

static unsafe partial class GameInputDiagnostics
{
    [System.Runtime.InteropServices.DllImport("gameinput.dll", ExactSpelling = true)]
    static extern int GameInputCreate(out IntPtr gameInput);
    static IntPtr Slot(IntPtr obj, int i) => (*(IntPtr**)obj)[i];
    static void Release(IntPtr obj) { if (obj != IntPtr.Zero) ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Slot(obj, 2))(obj); }

    /// <summary>Counts how many distinct readings each query style returns (read-only).</summary>
    public static void Run(Action<string> log, TimeSpan duration)
    {
        if (GameInputCreate(out var gi) < 0) { log("diag: GameInputCreate falhou"); return; }
        log(">>> CLIQUE NESTA JANELA. Depois aperte L4, L5, R4, R5 (um de cada vez, devagar), espere 3 s, depois A e B.");
        var getCurrent = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, IntPtr*, int>)Slot(gi, 4);
        var dev = new Dictionary<IntPtr, (string name, HashSet<ulong> anyTs, HashSet<ulong> devTs, string lastBtn)>();
        var end = DateTime.UtcNow + duration;
        while (DateTime.UtcNow < end)
        {
            foreach (var kind in new uint[] { 0x0E, 0x40000, 0x1 })
            {
                IntPtr r = IntPtr.Zero;
                if (getCurrent(gi, kind, IntPtr.Zero, &r) >= 0 && r != IntPtr.Zero)
                {
                    IntPtr d = IntPtr.Zero; ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, void>)Slot(r, 6))(r, &d);
                    ulong ts = ((delegate* unmanaged[Stdcall]<IntPtr, ulong>)Slot(r, 5))(r);
                    if (d != IntPtr.Zero)
                    {
                        if (!dev.ContainsKey(d))
                        {
                            var info = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr>)Slot(d, 3))(d);
                            dev[d] = ($"{*(ushort*)(info + 4):X4}:{*(ushort*)(info + 6):X4}", new(), new(), "");
                        }
                        else Release(d);
                        dev[d].anyTs.Add(ts ^ ((ulong)kind << 56));
                    }
                    Release(r);
                }
                foreach (var k in dev.Keys.ToArray())
                {
                    IntPtr r2 = IntPtr.Zero;
                    int hr = getCurrent(gi, kind, k, &r2);
                    if (hr < 0 || r2 == IntPtr.Zero) continue;
                    ulong ts = ((delegate* unmanaged[Stdcall]<IntPtr, ulong>)Slot(r2, 5))(r2);
                    dev[k].devTs.Add(ts ^ ((ulong)kind << 56));
                    if (kind == 0x0E)
                    {
                        uint n = ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Slot(r2, 10))(r2);
                        if (n is > 0 and < 64)
                        {
                            var s = stackalloc bool[(int)n];
                            ((delegate* unmanaged[Stdcall]<IntPtr, uint, bool*, uint>)Slot(r2, 11))(r2, n, s);
                            var on = string.Join(",", Enumerable.Range(0, (int)n).Where(i => s[i]));
                            if (on != dev[k].lastBtn) { log($"diag {dev[k].name}: botões ligados [{on}]"); var v = dev[k]; v.lastBtn = on; dev[k] = v; }
                        }
                    }
                    Release(r2);
                }
            }
            Thread.Sleep(5);
        }
        foreach (var v in dev.Values) log($"diag {v.name}: leituras distintas (qualquer)={v.anyTs.Count} (por dispositivo)={v.devTs.Count}");
        Release(gi);
    }
}
