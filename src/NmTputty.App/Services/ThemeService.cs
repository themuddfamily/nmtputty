using System.Windows;
using System.Windows.Media;
using NmTputty.Core.Models;
using NmTputty.Core.Services;

namespace NmTputty.App.Services;

public static class ThemeService
{
    private static readonly IReadOnlyDictionary<string, string> Light = new Dictionary<string, string>
    {
        ["WindowBrush"] = "#F4F6F9",
        ["SurfaceBrush"] = "#FFFFFF",
        ["SurfaceAltBrush"] = "#E9EDF3",
        ["BorderBrush"] = "#CFD6E0",
        ["TextBrush"] = "#18202A",
        ["MutedTextBrush"] = "#667284",
        ["AccentBrush"] = "#2F6FED",
        ["AccentHoverBrush"] = "#245DCC",
        ["SuccessBrush"] = "#22863A",
        ["WarningBrush"] = "#B36B00",
        ["DangerBrush"] = "#C43737"
    };

    private static readonly IReadOnlyDictionary<string, string> Dark = new Dictionary<string, string>
    {
        ["WindowBrush"] = "#15191F",
        ["SurfaceBrush"] = "#1E242C",
        ["SurfaceAltBrush"] = "#272E38",
        ["BorderBrush"] = "#3A4451",
        ["TextBrush"] = "#EDF2F7",
        ["MutedTextBrush"] = "#A8B2C1",
        ["AccentBrush"] = "#5B8FF7",
        ["AccentHoverBrush"] = "#78A5FF",
        ["SuccessBrush"] = "#56D364",
        ["WarningBrush"] = "#E3B341",
        ["DangerBrush"] = "#F06A6A"
    };

    public static void Apply(string? requestedTheme, ThemePalette? customTheme = null)
    {
        var custom = requestedTheme?.Equals("Custom", StringComparison.OrdinalIgnoreCase) == true;
        var dark = requestedTheme?.Equals("Dark", StringComparison.OrdinalIgnoreCase) == true ||
            requestedTheme?.Equals("System", StringComparison.OrdinalIgnoreCase) == true &&
            IsSystemDark();
        var palette = custom
            ? ToResources(ThemePaletteValidator.Normalize(customTheme))
            : dark
                ? Dark
                : Light;
        foreach (var (key, value) in palette)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
            brush.Freeze();
            Application.Current.Resources[key] = brush;
        }
    }

    private static IReadOnlyDictionary<string, string> ToResources(ThemePalette palette)
    {
        return new Dictionary<string, string>
        {
            ["WindowBrush"] = palette.Window,
            ["SurfaceBrush"] = palette.Surface,
            ["SurfaceAltBrush"] = palette.SurfaceAlternate,
            ["BorderBrush"] = palette.Border,
            ["TextBrush"] = palette.Text,
            ["MutedTextBrush"] = palette.MutedText,
            ["AccentBrush"] = palette.Accent,
            ["AccentHoverBrush"] = palette.AccentHover,
            ["SuccessBrush"] = palette.Success,
            ["WarningBrush"] = palette.Warning,
            ["DangerBrush"] = palette.Danger
        };
    }

    private static bool IsSystemDark()
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
            @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is int value && value == 0;
    }
}
