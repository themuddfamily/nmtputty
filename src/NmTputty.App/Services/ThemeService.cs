using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using NmTputty.Core.Models;
using NmTputty.Core.Services;

namespace NmTputty.App.Services;

public static class ThemeService
{
    private static readonly object WatchGate = new();
    private static string? _requestedTheme;
    private static ThemePalette? _customTheme;
    private static bool _watching;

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

    /// <summary>True while ThemeService listens for system theme changes.</summary>
    public static bool IsWatchingSystemTheme
    {
        get
        {
            lock (WatchGate)
            {
                return _watching;
            }
        }
    }

    // Seams for executable checks; production uses the live system state.
    internal static Func<bool> HighContrastProbe { get; set; } =
        () => SystemParameters.HighContrast;

    internal static Func<bool> SystemDarkProbe { get; set; } = IsSystemDark;

    /// <summary>
    /// Applies the requested theme. When Windows High Contrast is on, every
    /// brush maps to the matching SystemColors value instead, and the
    /// requested theme is restored automatically when it is turned off.
    /// </summary>
    public static void Apply(string? requestedTheme, ThemePalette? customTheme = null)
    {
        _requestedTheme = requestedTheme;
        _customTheme = customTheme?.Copy();
        StartWatchingSystemTheme();
        ApplyResources(ResolveResources(
            requestedTheme,
            customTheme,
            HighContrastProbe(),
            SystemDarkProbe()));
    }

    /// <summary>Stops listening for system theme changes (call on exit).</summary>
    public static void StopWatchingSystemTheme()
    {
        lock (WatchGate)
        {
            if (!_watching)
            {
                return;
            }

            SystemParameters.StaticPropertyChanged -= SystemParameters_StaticPropertyChanged;
            SystemEvents.UserPreferenceChanged -= SystemEvents_UserPreferenceChanged;
            _watching = false;
        }
    }

    /// <summary>Re-applies the last requested theme against current system state.</summary>
    internal static void RefreshFromSystem()
    {
        if (Application.Current is not { } application)
        {
            return;
        }

        if (!application.Dispatcher.CheckAccess())
        {
            _ = application.Dispatcher.BeginInvoke(new Action(RefreshFromSystem));
            return;
        }

        ApplyResources(ResolveResources(
            _requestedTheme,
            _customTheme,
            HighContrastProbe(),
            SystemDarkProbe()));
    }

    internal static IReadOnlyDictionary<string, string> ResolveResources(
        string? requestedTheme,
        ThemePalette? customTheme,
        bool highContrast,
        bool systemDark)
    {
        if (highContrast)
        {
            return ToResources(HighContrastPalette());
        }

        var custom = requestedTheme?.Equals("Custom", StringComparison.OrdinalIgnoreCase) == true;
        var dark = requestedTheme?.Equals("Dark", StringComparison.OrdinalIgnoreCase) == true ||
            requestedTheme?.Equals("System", StringComparison.OrdinalIgnoreCase) == true &&
            systemDark;
        var palette = custom
            ? ThemePaletteValidator.Normalize(customTheme)
            : dark
                ? DarkPalette
                : LightPalette;

        // Saved palettes are never rewritten for contrast; only the rendered
        // copy swaps illegible text colours for a readable ink.
        return ToResources(ThemePaletteValidator.EnsureReadable(palette));
    }

    /// <summary>
    /// Maps every token to a Windows High Contrast system colour. Selection
    /// stays on the window colour because list text keeps WindowText; the
    /// selected item is marked by its Highlight border instead.
    /// </summary>
    internal static ThemePalette HighContrastPalette()
    {
        return new ThemePalette
        {
            Window = Hex(SystemColors.WindowColor),
            Surface = Hex(SystemColors.WindowColor),
            SurfaceAlternate = Hex(SystemColors.ControlColor),
            Border = Hex(SystemColors.WindowTextColor),
            Text = Hex(SystemColors.WindowTextColor),
            MutedText = Hex(SystemColors.WindowTextColor),
            Accent = Hex(SystemColors.HighlightColor),
            AccentHover = Hex(SystemColors.HotTrackColor),
            Success = Hex(SystemColors.HighlightColor),
            Warning = Hex(SystemColors.HotTrackColor),
            Danger = Hex(SystemColors.WindowTextColor),
            OnAccent = Hex(SystemColors.HighlightTextColor),
            TerminalBackdrop = Hex(SystemColors.WindowColor),
            Selection = Hex(SystemColors.WindowColor),
            FocusRing = Hex(SystemColors.HighlightColor),
            HoverSurface = Hex(SystemColors.ControlColor),
            PressedSurface = Hex(SystemColors.ControlColor),
            DisabledText = Hex(SystemColors.GrayTextColor),
            TabActiveIndicator = Hex(SystemColors.HighlightColor),
        };
    }

    private static void StartWatchingSystemTheme()
    {
        lock (WatchGate)
        {
            if (_watching)
            {
                return;
            }

            SystemParameters.StaticPropertyChanged += SystemParameters_StaticPropertyChanged;
            SystemEvents.UserPreferenceChanged += SystemEvents_UserPreferenceChanged;
            _watching = true;
        }
    }

    private static void SystemParameters_StaticPropertyChanged(
        object? sender,
        PropertyChangedEventArgs e)
    {
        _ = sender;
        if (e.PropertyName == nameof(SystemParameters.HighContrast))
        {
            RefreshFromSystem();
        }
    }

    // Raised on the SystemEvents thread: colour scheme switches between
    // High Contrast variants and light/dark changes for the System theme.
    private static void SystemEvents_UserPreferenceChanged(
        object sender,
        UserPreferenceChangedEventArgs e)
    {
        _ = sender;
        if (e.Category is UserPreferenceCategory.Color
            or UserPreferenceCategory.Accessibility
            or UserPreferenceCategory.General
            or UserPreferenceCategory.VisualStyle)
        {
            RefreshFromSystem();
        }
    }

    private static void ApplyResources(IReadOnlyDictionary<string, string> resources)
    {
        if (Application.Current is not { } application)
        {
            return;
        }

        foreach (var (key, value) in resources)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
            brush.Freeze();
            application.Resources[key] = brush;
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

    private static string Hex(Color color) =>
        $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    private static bool IsSystemDark()
    {
        using var key = Registry.CurrentUser.OpenSubKey(
            @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is int value && value == 0;
    }
}
