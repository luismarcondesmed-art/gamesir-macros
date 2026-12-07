// GameSir Macros — Modelo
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
[DataContract] public class Step
{
    [DataMember] public int Kind;   // 0 = pressiona, 1 = solta, 2 = espera
    [DataMember] public int Code;   // VK do teclado, ou 0x1001..0x1005 = botões do mouse
    [DataMember] public int Ms;
    public Step() { }
    public Step(int k, int c, int ms) { Kind = k; Code = c; Ms = ms; }
}
[DataContract] public class ButtonCfg
{
    [DataMember] public string Name;
    [DataMember] public int TriggerVk;
    [DataMember] public string MacroName = "";
    [DataMember] public int Mode;          // 0 = uma vez, 1 = repetir enquanto segura, 2 = liga/desliga
    [DataMember] public int IntervalMs = 30;
    [DataMember] public bool Enabled = true;
    [DataMember] public List<Step> Steps = new List<Step>();
}
[DataContract] public class Profile
{
    [DataMember] public string Name;
    [DataMember] public List<ButtonCfg> Buttons = new List<ButtonCfg>();
}
[DataContract] public class Config
{
    [DataMember] public bool Enabled = true;
    [DataMember] public bool VirtualPad = true;
    [DataMember] public List<Profile> Profiles = new List<Profile>();
    [DataMember] public int ActiveProfile;
    [DataMember] public bool SetupDone;
    public List<ButtonCfg> Buttons { get { return Profiles[Math.Max(0, Math.Min(ActiveProfile, Profiles.Count - 1))].Buttons; } }
    public static string Dir { get { return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GameSirMacros"); } }
    public static string FilePath { get { return System.IO.Path.Combine(Dir, "config.json"); } }
    public static Config Default()
    {
        var c = new Config();
        string[] n = { "L4", "L5", "R4", "R5" };
        int[] vk = { 0x6F, 0x6A, 0x6D, 0x6B }; // Num /  Num *  Num -  Num +
        for (int p = 0; p < 4; p++)
        {
            var pr = new Profile { Name = "Perfil " + (p + 1) };
            for (int i = 0; i < 4; i++) pr.Buttons.Add(new ButtonCfg { Name = n[i], TriggerVk = vk[i] });
            c.Profiles.Add(pr);
        }
        return c;
    }
    public static Config Load()
    {
        try
        {
            if (File.Exists(FilePath))
                using (var f = File.OpenRead(FilePath))
                {
                    var c = (Config)new DataContractJsonSerializer(typeof(Config)).ReadObject(f);
                    if (c != null && c.Profiles != null && c.Profiles.Count > 0 && c.Profiles.TrueForAll(p => p.Buttons != null && p.Buttons.Count == 4))
                    { foreach (var p in c.Profiles) foreach (var b in p.Buttons) if (b.Steps == null) b.Steps = new List<Step>(); return c; }
                }
        }
        catch (Exception ex) { Log.Error("Config", "Falha ao ler config, usando padrão: " + ex.Message); }
        return Default();
    }
    public void Save()
    {
        Directory.CreateDirectory(Dir);
        var tmp = FilePath + ".tmp";
        using (var f = File.Create(tmp)) new DataContractJsonSerializer(typeof(Config)).WriteObject(f, this);
        if (File.Exists(FilePath)) File.Delete(FilePath);
        File.Move(tmp, FilePath);
    }
}


