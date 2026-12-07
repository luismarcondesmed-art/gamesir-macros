// Drivers: detecção e instalação (com confirmação do usuário) do ViGEmBus e do HidHide.
// Baixa o instalador oficial da página de releases do GitHub do autor (Nefarius), confere a
// assinatura digital (WinVerifyTrust + editor "Nefarius") e só então executa com UAC.
using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;

public static class Drivers
{
    public const string ViGEmRepo = "nefarius/ViGEmBus", HidHideRepo = "nefarius/HidHide";

    public static bool ViGEmInstalled() { return Pad.DriverInstalled() || ServiceExists("ViGEmBus"); }
    public static bool HidHideInstalled() { return ServiceExists("HidHide"); }
    static bool ServiceExists(string name)
    {
        using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + name)) return k != null;
    }
    public static string HidHideClient()
    {
        foreach (var p in new[] { @"C:\Program Files\Nefarius Software Solutions\HidHide\x64\HidHideClient.exe", @"C:\Program Files\Nefarius Software Solutions e.U\HidHide\x64\HidHideClient.exe" })
            if (File.Exists(p)) return p;
        return null;
    }

    // Busca o .exe do release mais recente (API pública do GitHub).
    public static string LatestInstallerUrl(string repo)
    {
        ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; // TLS 1.2
        using (var wc = new WebClient())
        {
            wc.Headers.Add("User-Agent", "GameSirMacros");
            Log.Info("Drivers", "Consultando release mais recente de " + repo);
            var json = wc.DownloadString("https://api.github.com/repos/" + repo + "/releases/latest");
            foreach (Match m in Regex.Matches(json, "\"browser_download_url\"\\s*:\\s*\"([^\"]+\\.(exe|msi))\""))
            { Log.Info("Drivers", "Instalador: " + m.Groups[1].Value); return m.Groups[1].Value; }
        }
        throw new Exception("Não encontrei o instalador no release oficial de " + repo + ".");
    }

    public static string Download(string url, Action<int> progress)
    {
        if (!url.StartsWith("https://github.com/" , StringComparison.OrdinalIgnoreCase) && !url.StartsWith("https://objects.githubusercontent.com/", StringComparison.OrdinalIgnoreCase))
            throw new Exception("Endereço de download inesperado: " + url);
        var dir = Path.Combine(Path.GetTempPath(), "GameSirMacros"); Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, Path.GetFileName(new Uri(url).LocalPath));
        ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;
        using (var wc = new WebClient())
        {
            wc.Headers.Add("User-Agent", "GameSirMacros");
            wc.DownloadProgressChanged += (o, e) => { if (progress != null) progress(e.ProgressPercentage); };
            Log.Info("Drivers", "Baixando para " + file);
            var t = wc.DownloadFileTaskAsync(new Uri(url), file); t.Wait();
        }
        using (var sha = System.Security.Cryptography.SHA256.Create()) using (var fs = File.OpenRead(file))
            Log.Info("Drivers", "Download concluído: " + new FileInfo(file).Length + " bytes, SHA-256 " + BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", ""));
        return file;
    }

    // ── Assinatura digital ──
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct WINTRUST_FILE_INFO { public int cbStruct; public string path; public IntPtr hFile; public IntPtr pgKnownSubject; }
    [StructLayout(LayoutKind.Sequential)] struct WINTRUST_DATA
    {
        public int cbStruct; public IntPtr pPolicyCallbackData, pSIPClientData; public int dwUIChoice, fdwRevocationChecks, dwUnionChoice;
        public IntPtr pFile; public int dwStateAction; public IntPtr hWVTStateData, pwszURLReference; public int dwProvFlags, dwUIContext; public IntPtr pSignatureSettings;
    }
    [DllImport("wintrust.dll", CharSet = CharSet.Unicode)] static extern int WinVerifyTrust(IntPtr hwnd, ref Guid action, ref WINTRUST_DATA data);

    public static string VerifySignature(string file, string expectedPublisher)
    {
        var fi = new WINTRUST_FILE_INFO { cbStruct = Marshal.SizeOf(typeof(WINTRUST_FILE_INFO)), path = file };
        IntPtr pfi = Marshal.AllocHGlobal(fi.cbStruct); Marshal.StructureToPtr(fi, pfi, false);
        try
        {
            var d = new WINTRUST_DATA { cbStruct = Marshal.SizeOf(typeof(WINTRUST_DATA)), dwUIChoice = 2, fdwRevocationChecks = 0, dwUnionChoice = 1, pFile = pfi, dwStateAction = 0, dwProvFlags = 0x10 };
            var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE"); // WINTRUST_ACTION_GENERIC_VERIFY_V2
            int r = WinVerifyTrust(new IntPtr(-1), ref action, ref d);
            Log.Info("Drivers", "WinVerifyTrust = 0x" + r.ToString("X8"));
            if (r != 0) throw new Exception("Assinatura digital inválida (0x" + r.ToString("X8") + "). Instalação cancelada.");
        }
        finally { Marshal.FreeHGlobal(pfi); }
        var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(file));
        if (cert.Subject.IndexOf(expectedPublisher, StringComparison.OrdinalIgnoreCase) < 0)
            throw new Exception("Editor inesperado: " + cert.Subject + ". Instalação cancelada.");
        Log.Info("Drivers", "Assinado por: " + cert.Subject + " | emissor: " + cert.Issuer + " | válido até " + cert.NotAfter.ToString("yyyy-MM-dd"));
        return cert.GetNameInfo(X509NameType.SimpleName, false);
    }

    public static int RunElevated(string file)
    {
        var psi = new ProcessStartInfo(file) { UseShellExecute = true, Verb = "runas" };
        Log.Info("Drivers", "Executando instalador com elevação: " + file);
        try { using (var p = Process.Start(psi)) { p.WaitForExit(); Log.Info("Drivers", "Instalador terminou, código " + p.ExitCode); return p.ExitCode; } }
        catch (System.ComponentModel.Win32Exception ex) { Log.Warn("Drivers", "Elevação recusada/falhou: " + ex.Message); throw new Exception("A instalação foi cancelada na permissão de administrador."); }
    }

    public static void OpenNexus()
    {
        Log.Info("Nexus", "Abrindo GameSir Nexus");
        try { Process.Start(new ProcessStartInfo("explorer.exe", "shell:AppsFolder\\GuangzhouChickenRunNetwor.16460D2A87234_0zmrycy25r4k8!App") { UseShellExecute = true }); } catch { }
    }
}

