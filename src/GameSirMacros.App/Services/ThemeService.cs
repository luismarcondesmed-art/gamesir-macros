using System.Windows;
using System.Windows.Media;
using GameSirMacros.Core.Domain;
using Microsoft.Win32;
using Wpf.Ui.Appearance;

namespace GameSirMacros.App.Services;

/// <summary>
/// Light/dark palette and accent colour. Every view uses DynamicResource for these brushes, so a change
/// applies to open windows at once. "System" follows Windows (Settings, Personalization, Colors).
/// </summary>
public static class ThemeService
{
    static readonly Color GameSirRed = Color.FromRgb(0xE5, 0x32, 0x3B);

    public static bool SystemIsLight()
    {
        try { return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 0) is int v && v == 1; }
        catch { return false; }
    }

    public static Color? SystemAccent()
    {
        try
        {
            // DWM stores it as 0xAABBGGRR.
            if (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\DWM", "AccentColor", null) is int abgr)
                return Color.FromRgb((byte)abgr, (byte)(abgr >> 8), (byte)(abgr >> 16));
        }
        catch { }
        return null;
    }

    public static bool IsLight(AppTheme t) => t == AppTheme.Light || (t == AppTheme.System && SystemIsLight());

    public static void Apply(AppTheme theme, bool useSystemAccent)
    {
        var app = Application.Current;
        if (app is null) return;
        bool light = IsLight(theme);
        var accent = useSystemAccent && SystemAccent() is Color c ? c : GameSirRed;
        var r = app.Resources;
        void Set(string key, Color color) { var b = new SolidColorBrush(color); b.Freeze(); r[key] = b; }
        void Hex(string key, string hex) => Set(key, (Color)ColorConverter.ConvertFromString(hex));
        // Soft red halo behind the controller and its floor shadow: fainter on light backgrounds.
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

        if (light)
        {
            Hex("BgBrush", "#F3F3F3"); Hex("SurfaceBrush", "#FAFAFA"); Hex("CardBrush", "#FFFFFF"); Hex("CardHoverBrush", "#EFEFEF");
            Hex("StrokeBrush", "#E2E2E2"); Hex("Stroke2Brush", "#D6D6D6"); Hex("InputBrush", "#ECECEC");
            Hex("TextBrush", "#1A1A1A"); Hex("TextDimBrush", "#505050"); Hex("TextFaintBrush", "#7A7A7A");
            Hex("SuccessBrush", "#17914B"); Hex("WarningBrush", "#B26A00");
            Hex("StageChipBrush", "#FFFFFF"); Hex("StageChipTextBrush", "#3C3C3C"); Hex("StageLineBrush", "#C4C4C4"); Hex("StageActiveBrush", "#1A1A1A");
            Glow(0x16, 0x05, 0x30);
        }
        else
        {
            Hex("BgBrush", "#121212"); Hex("SurfaceBrush", "#171717"); Hex("CardBrush", "#1D1D1D"); Hex("CardHoverBrush", "#252525");
            Hex("StrokeBrush", "#2B2B2B"); Hex("Stroke2Brush", "#262626"); Hex("InputBrush", "#161616");
            Hex("TextBrush", "#F2F2F2"); Hex("TextDimBrush", "#A3A3A3"); Hex("TextFaintBrush", "#6E6E6E");
            Hex("SuccessBrush", "#2BD576"); Hex("WarningBrush", "#F5B83D");
            Hex("StageChipBrush", "#242424"); Hex("StageChipTextBrush", "#D4D4D4"); Hex("StageLineBrush", "#4A4A4A"); Hex("StageActiveBrush", "#FFFFFF");
            Glow(0x30, 0x0C, 0x60);
        }
        Set("AccentBrush", accent);
        Set("AccentSoftBrush", Color.FromArgb(0x2B, accent.R, accent.G, accent.B));
        Set("AccentTintBrush", Color.FromArgb(0x1F, accent.R, accent.G, accent.B));

        var wpfTheme = light ? ApplicationTheme.Light : ApplicationTheme.Dark;
        ApplicationThemeManager.Apply(wpfTheme, Wpf.Ui.Controls.WindowBackdropType.None, false);
        ApplicationAccentColorManager.Apply(accent, wpfTheme);
    }
}
