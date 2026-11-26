using System.Windows;
using System.Windows.Media;
using NmTputty.Core.Models;
using NmTputty.Core.Services;

namespace NmTputty.App.Services;

public static class ThemeService
{
    /// <summary>The light built-in theme. The dark theme is the palette default.</summary>
    public static ThemePalette LightPalette => new()
    {
        Window = "#F4F6F9",
        Surface = "#FFFFFF",
        SurfaceAlternate = "#E9EDF3",
        Border = "#CFD6E0",
        Text = "#18202A",
        MutedText = "#667284",
        Accent = "#2F6FED",
        AccentHover = "#245DCC",
        Success = "#22863A",
        Warning = "#B36B00",
        Danger = "#C43737",
        OnAccent = "#FFFFFF",
        TerminalBackdrop = "#101318",
        Selection = "#D6E4FD",
        FocusRing = "#1F5FD6",
        HoverSurface = "#E3E8EF",
        PressedSurface = "#D5DCE6",
        DisabledText = "#9AA3B0",
        TabActiveIndicator = "#2F6FED",
    };

    public static ThemePalette DarkPalette => new();

    /// <summary>Every brush key ThemeService owns in Application.Resources.</summary>
    public static IReadOnlyList<string> BrushKeys { get; } = ToResources(new ThemePalette())
        .Keys
        .ToArray();

    public static void Apply(string? requestedTheme, ThemePalette? customTheme = null)
    {
        var custom = requestedTheme?.Equals("Custom", StringComparison.OrdinalIgnoreCase) == true;
        var dark = requestedTheme?.Equals("Dark", StringComparison.OrdinalIgnoreCase) == true ||
            requestedTheme?.Equals("System", StringComparison.OrdinalIgnoreCase) == true &&
            IsSystemDark();
        var palette = custom
            ? ThemePaletteValidator.Normalize(customTheme)
            : dark
                ? DarkPalette
                : LightPalette;

        // Saved palettes are never rewritten for contrast; only the rendered
        // copy swaps illegible text colours for a readable ink.
        palette = ThemePaletteValidator.EnsureReadable(palette);
        foreach (var (key, value) in ToResources(palette))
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
            ["DangerBrush"] = palette.Danger,
            ["OnAccentBrush"] = palette.OnAccent,
            ["TerminalBackdropBrush"] = palette.TerminalBackdrop,
            ["SelectionBrush"] = palette.Selection,
            ["FocusRingBrush"] = palette.FocusRing,
            ["HoverSurfaceBrush"] = palette.HoverSurface,
            ["PressedSurfaceBrush"] = palette.PressedSurface,
            ["DisabledTextBrush"] = palette.DisabledText,
            ["TabActiveIndicatorBrush"] = palette.TabActiveIndicator
        };
    }

    private static bool IsSystemDark()
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
            @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is int value && value == 0;
    }
}
