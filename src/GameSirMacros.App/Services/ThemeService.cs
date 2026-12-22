using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using GameSirMacros.Core.Domain;
using Microsoft.Win32;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace GameSirMacros.App.Services;

/// <summary>
/// Light/dark palette and accent colour, on the Windows 11 material system: windows are Mica, cards are translucent
/// layers over it. Every view uses DynamicResource for these brushes, so a change applies to open windows at once.
/// "System" follows Windows (Settings, Personalization, Colors).
/// </summary>
public static class ThemeService
{
    static readonly Color GameSirRed = Color.FromRgb(0xE5, 0x32, 0x3B);
    /// <summary>What a macro sends, on the controller and in the lists. Always red: it is a meaning, not the accent.</summary>
    static readonly Color MacroRed = Color.FromRgb(0xFF, 0x3B, 0x45);

    /// <summary>Colour behind the cards where there is no Mica (Windows 10) and in the QA screenshots.</summary>
    public static Color BaseColor(bool light) => light ? Color.FromRgb(0xF3, 0xF3, 0xF3) : Color.FromRgb(0x20, 0x20, 0x20);

    public static bool SystemIsLight()
    {
        try { return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 0) is int v && v == 1; }
        catch { return false; }
    }

    /// <summary>
    /// The accent as Windows itself paints buttons and switches: the lighter shade on dark, the darker one on light.
    /// AccentPalette holds eight RGBA colours: light 3, 2, 1, the accent, dark 1, 2, 3.
    /// </summary>
    public static Color? SystemAccent(bool light)
    {
        try
        {
            if (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Accent", "AccentPalette", null) is byte[] { Length: >= 28 } p)
            {
                int i = (light ? 4 : 1) * 4;
                return Color.FromRgb(p[i], p[i + 1], p[i + 2]);
            }
            // DWM stores it as 0xAABBGGRR.
            if (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\DWM", "AccentColor", null) is int abgr)
                return Color.FromRgb((byte)abgr, (byte)(abgr >> 8), (byte)(abgr >> 16));
        }
        catch { }
        return null;
    }

    /// <summary>Black or white, whichever reads better on the colour (WCAG relative luminance).</summary>
    public static Color TextOn(Color c)
    {
        static double Lin(byte v) { double s = v / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
        double l = 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
        return l > 0.25 ? Colors.Black : Colors.White;
    }

    public static bool IsLight(AppTheme t) => t == AppTheme.Light || (t == AppTheme.System && SystemIsLight());

    public static void Apply(AppTheme theme, bool useSystemAccent)
    {
        var app = Application.Current;
        if (app is null) return;
        bool light = IsLight(theme), mica = WindowBackdrop.IsSupported(WindowBackdropType.Mica);
        var accent = useSystemAccent && SystemAccent(light) is Color c ? c : GameSirRed;
        var r = app.Resources;
        void Set(string key, Color color) { var b = new SolidColorBrush(color); b.Freeze(); r[key] = b; }
        void Hex(string key, string hex) => Set(key, (Color)ColorConverter.ConvertFromString(hex));
        // Soft halo behind the controller and its floor shadow: fainter on light backgrounds.
        void Glow(byte centre, byte mid, byte shadow)
        {
            var glow = new RadialGradientBrush(new GradientStopCollection
            {
                new(Color.FromArgb(centre, 0xE5, 0x32, 0x3B), 0), new(Color.FromArgb(mid, 0xE5, 0x32, 0x3B), 0.6), new(Color.FromArgb(0, 0xE5, 0x32, 0x3B), 1),
            });
            glow.Freeze(); r["StageGlowBrush"] = glow;
            var floor = new RadialGradientBrush(Color.FromArgb(shadow, 0, 0, 0), Color.FromArgb(0, 0, 0, 0));
            floor.Freeze(); r["StageShadowBrush"] = floor;
        }

        Set("BgBrush", mica ? Colors.Transparent : BaseColor(light));
        if (light)
        {
            Hex("CardBrush", "#B3FFFFFF"); Hex("CardHoverBrush", "#0F000000"); Hex("FlyoutBrush", "#FFFCFCFC"); Hex("SurfaceBrush", "#FFF9F9F9");
            Hex("StrokeBrush", "#17000000"); Hex("Stroke2Brush", "#0D000000"); Hex("InputBrush", "#0A000000");
            Hex("TextBrush", "#E4000000"); Hex("TextDimBrush", "#A6000000"); Hex("TextFaintBrush", "#8C000000"); Hex("InverseTextBrush", "#FFFFFF");
            Hex("SuccessBrush", "#0F7B0F"); Hex("WarningBrush", "#9D5D00"); Hex("DangerBrush", "#C42B1C");
            Hex("SuccessSoftBrush", "#DFF6DD"); Hex("WarningSoftBrush", "#FFF4CE"); Hex("DangerSoftBrush", "#FDE7E9");
            Hex("StageChipBrush", "#FFFFFF"); Hex("StageChipTextBrush", "#3C3C3C"); Hex("StageLineBrush", "#B8B8B8"); Hex("StageActiveBrush", "#1A1A1A");
            Glow(0x16, 0x05, 0x38);
        }
        else
        {
            Hex("CardBrush", "#0DFFFFFF"); Hex("CardHoverBrush", "#14FFFFFF"); Hex("FlyoutBrush", "#FF2C2C2C"); Hex("SurfaceBrush", "#FF272727");
            Hex("StrokeBrush", "#17FFFFFF"); Hex("Stroke2Brush", "#12FFFFFF"); Hex("InputBrush", "#24000000");
            Hex("TextBrush", "#FFFFFF"); Hex("TextDimBrush", "#C8FFFFFF"); Hex("TextFaintBrush", "#96FFFFFF"); Hex("InverseTextBrush", "#1A1A1A");
            Hex("SuccessBrush", "#6CCB5F"); Hex("WarningBrush", "#FCE100"); Hex("DangerBrush", "#FF99A4");
            Hex("SuccessSoftBrush", "#1E3A24"); Hex("WarningSoftBrush", "#433519"); Hex("DangerSoftBrush", "#442726");
            Hex("StageChipBrush", "#2D2D2D"); Hex("StageChipTextBrush", "#E0E0E0"); Hex("StageLineBrush", "#5C5C5C"); Hex("StageActiveBrush", "#FFFFFF");
            Glow(0x2C, 0x0B, 0x70);
        }
        Set("AccentBrush", accent);
        Set("AccentSoftBrush", Color.FromArgb(0x2B, accent.R, accent.G, accent.B));
        Set("AccentTintBrush", Color.FromArgb(0x1F, accent.R, accent.G, accent.B));
        Set("TextOnAccentBrush", TextOn(accent));
        Set("MacroBrush", MacroRed);
        var glowFx = new DropShadowEffect { Color = accent, BlurRadius = 18, ShadowDepth = 0, Opacity = 0.7 };
        glowFx.Freeze(); r["AccentGlow"] = glowFx;

        var wpfTheme = light ? ApplicationTheme.Light : ApplicationTheme.Dark;
        ApplicationAccentColorManager.Apply(accent, accent, accent, accent); // the theme dictionaries read it while they load
        ApplicationThemeManager.Apply(wpfTheme, mica ? WindowBackdropType.Mica : WindowBackdropType.None, false);
        // same shade for every state, so switches, sliders and our own buttons match
        ApplicationAccentColorManager.Apply(accent, accent, accent, accent);
        foreach (var key in new[] { "ToggleSwitchFillOn", "ToggleSwitchFillOnPointerOver", "ToggleSwitchFillOnPressed", "SliderThumbBackground", "SliderThumbBackgroundPointerOver", "SliderThumbBackgroundPressed", "CheckBoxCheckBackgroundFillChecked", "CheckBoxCheckBackgroundFillCheckedPointerOver", "CheckBoxCheckBackgroundFillCheckedPressed" })
            Set(key, accent);
        var on = TextOn(accent);
        foreach (var key in new[] { "TextOnAccentFillColorPrimaryBrush", "ToggleSwitchKnobFillOn", "ToggleSwitchKnobFillOnPointerOver", "ToggleSwitchKnobFillOnPressed", "CheckBoxCheckGlyphForeground" })
            Set(key, on);
    }
}
