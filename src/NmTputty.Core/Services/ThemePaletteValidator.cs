using System.Globalization;
using NmTputty.Core.Models;

namespace NmTputty.Core.Services;

/// <summary>A pair of palette colours whose contrast is below the target.</summary>
public sealed record ThemeContrastIssue(
    string ForegroundToken,
    string BackgroundToken,
    double Ratio,
    double Minimum)
{
    public string Describe() =>
        $"{ForegroundToken} on {BackgroundToken} has contrast " +
        $"{Ratio.ToString("0.0", CultureInfo.InvariantCulture)}:1 " +
        $"(at least {Minimum.ToString("0.0", CultureInfo.InvariantCulture)}:1 is recommended).";
}

public static class ThemePaletteValidator
{
    /// <summary>WCAG 2.x AA contrast for normal-size text.</summary>
    public const double MinimumTextContrast = 4.5;

    private const string LightInk = "#FFFFFF";
    private const string DarkInk = "#0B1220";
    private const string DefaultTerminalBackdrop = "#101318";

    public static bool IsValidColor(string? value)
    {
        if (value is null || value.Length is not (7 or 9) || value[0] != '#')
        {
            return false;
        }

        return value.AsSpan(1).IndexOfAnyExcept(
            "0123456789abcdefABCDEF".AsSpan()) < 0;
    }

    /// <summary>
    /// Repairs invalid colours. Invalid base colours fall back to the dark
    /// defaults; invalid semantic tokens are derived from the repaired base
    /// colours so a light custom palette never gains dark-theme tokens.
    /// </summary>
    public static ThemePalette Normalize(ThemePalette? value)
    {
        return Normalize(value, deriveSemanticTokens: false);
    }

    /// <summary>
    /// Repairs invalid colours. When <paramref name="deriveSemanticTokens"/>
    /// is true (a palette saved before the semantic tokens existed), every
    /// semantic token is derived from the base colours instead of read.
    /// </summary>
    public static ThemePalette Normalize(
        ThemePalette? value,
        bool deriveSemanticTokens)
    {
        var defaults = new ThemePalette();
        var normalized = new ThemePalette
        {
            Window = ValidOrDefault(value?.Window, defaults.Window),
            Surface = ValidOrDefault(value?.Surface, defaults.Surface),
            SurfaceAlternate = ValidOrDefault(
                value?.SurfaceAlternate,
                defaults.SurfaceAlternate),
            Border = ValidOrDefault(value?.Border, defaults.Border),
            Text = ValidOrDefault(value?.Text, defaults.Text),
            MutedText = ValidOrDefault(value?.MutedText, defaults.MutedText),
            Accent = ValidOrDefault(value?.Accent, defaults.Accent),
            AccentHover = ValidOrDefault(value?.AccentHover, defaults.AccentHover),
            Success = ValidOrDefault(value?.Success, defaults.Success),
            Warning = ValidOrDefault(value?.Warning, defaults.Warning),
            Danger = ValidOrDefault(value?.Danger, defaults.Danger)
        };

        var derived = DeriveSemanticTokens(normalized);
        if (value is null)
        {
            CopySemanticTokens(defaults, normalized);
            return normalized;
        }

        if (deriveSemanticTokens)
        {
            CopySemanticTokens(derived, normalized);
            return normalized;
        }

        normalized.OnAccent = ValidOrDefault(value.OnAccent, derived.OnAccent);
        normalized.TerminalBackdrop = ValidOrDefault(
            value.TerminalBackdrop,
            derived.TerminalBackdrop);
        normalized.Selection = ValidOrDefault(value.Selection, derived.Selection);
        normalized.FocusRing = ValidOrDefault(value.FocusRing, derived.FocusRing);
        normalized.HoverSurface = ValidOrDefault(
            value.HoverSurface,
            derived.HoverSurface);
        normalized.PressedSurface = ValidOrDefault(
            value.PressedSurface,
            derived.PressedSurface);
        normalized.DisabledText = ValidOrDefault(
            value.DisabledText,
            derived.DisabledText);
        normalized.TabActiveIndicator = ValidOrDefault(
            value.TabActiveIndicator,
            derived.TabActiveIndicator);
        return normalized;
    }

    /// <summary>
    /// Returns a copy whose semantic tokens are computed from its (valid)
    /// base colours. Used to migrate palettes that predate the tokens.
    /// </summary>
    public static ThemePalette DeriveSemanticTokens(ThemePalette palette)
    {
        ArgumentNullException.ThrowIfNull(palette);
        var result = palette.Copy();
        result.OnAccent = BestInk(palette.Accent);
        result.TerminalBackdrop = DefaultTerminalBackdrop;
        result.Selection = Blend(palette.Accent, palette.Surface, 0.3);
        result.FocusRing = ContrastRatio(palette.Accent, palette.Window) >= 3
            ? Normalized(palette.Accent)
            : Normalized(palette.AccentHover);
        result.HoverSurface = Normalized(palette.SurfaceAlternate);
        result.PressedSurface = Blend(palette.Border, palette.SurfaceAlternate, 0.5);
        result.DisabledText = Blend(palette.MutedText, palette.Window, 0.6);
        result.TabActiveIndicator = Normalized(palette.Accent);
        return result;
    }

    /// <summary>Reports text pairs below <see cref="MinimumTextContrast"/>.</summary>
    public static IReadOnlyList<ThemeContrastIssue> CheckContrast(ThemePalette palette)
    {
        ArgumentNullException.ThrowIfNull(palette);
        var issues = new List<ThemeContrastIssue>();
        AddIssue(issues, "Text", palette.Text, "Window", palette.Window);
        AddIssue(issues, "OnAccent", palette.OnAccent, "Accent", palette.Accent);
        return issues;
    }

    /// <summary>
    /// Returns a copy safe to render: any text colour failing the contrast
    /// check is replaced with the more legible of white or near-black. The
    /// stored palette is not changed, so loading never rejects or rewrites a
    /// user's saved colours.
    /// </summary>
    public static ThemePalette EnsureReadable(ThemePalette palette)
    {
        ArgumentNullException.ThrowIfNull(palette);
        var result = palette.Copy();
        if (ContrastRatio(result.Text, result.Window) < MinimumTextContrast)
        {
            result.Text = BestInk(result.Window);
        }

        if (ContrastRatio(result.OnAccent, result.Accent) < MinimumTextContrast)
        {
            result.OnAccent = BestInk(result.Accent);
        }

        return result;
    }

    /// <summary>WCAG contrast ratio of two opaque colours (alpha ignored).</summary>
    public static double ContrastRatio(string foreground, string background)
    {
        var first = RelativeLuminance(foreground);
        var second = RelativeLuminance(background);
        var lighter = Math.Max(first, second);
        var darker = Math.Min(first, second);
        return (lighter + 0.05) / (darker + 0.05);
    }

    public static double RelativeLuminance(string color)
    {
        var (r, g, b) = ParseRgb(color);
        return (0.2126 * Linear(r)) + (0.7152 * Linear(g)) + (0.0722 * Linear(b));

        static double Linear(byte channel)
        {
            var value = channel / 255.0;
            return value <= 0.03928
                ? value / 12.92
                : Math.Pow((value + 0.055) / 1.055, 2.4);
        }
    }

    private static void AddIssue(
        List<ThemeContrastIssue> issues,
        string foregroundToken,
        string foreground,
        string backgroundToken,
        string background)
    {
        if (!IsValidColor(foreground) || !IsValidColor(background))
        {
            return;
        }

        var ratio = ContrastRatio(foreground, background);
        if (ratio < MinimumTextContrast)
        {
            issues.Add(new ThemeContrastIssue(
                foregroundToken,
                backgroundToken,
                ratio,
                MinimumTextContrast));
        }
    }

    private static string BestInk(string background)
    {
        return ContrastRatio(LightInk, background) >= ContrastRatio(DarkInk, background)
            ? LightInk
            : DarkInk;
    }

    private static string Blend(string foreground, string background, double amount)
    {
        var (fr, fg, fb) = ParseRgb(foreground);
        var (br, bg, bb) = ParseRgb(background);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"#{Mix(fr, br):X2}{Mix(fg, bg):X2}{Mix(fb, bb):X2}");

        byte Mix(byte front, byte back) =>
            (byte)Math.Round((front * amount) + (back * (1 - amount)));
    }

    private static string Normalized(string color) =>
        IsValidColor(color) ? color.ToUpperInvariant() : color;

    // #RRGGBB or #AARRGGBB; alpha is ignored for contrast and blending.
    private static (byte R, byte G, byte B) ParseRgb(string color)
    {
        if (!IsValidColor(color))
        {
            throw new FormatException($"'{color}' is not a #RRGGBB or #AARRGGBB color.");
        }

        var offset = color.Length == 9 ? 3 : 1;
        return (
            byte.Parse(color.AsSpan(offset, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
            byte.Parse(color.AsSpan(offset + 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
            byte.Parse(color.AsSpan(offset + 4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
    }

    private static void CopySemanticTokens(ThemePalette source, ThemePalette target)
    {
        target.OnAccent = source.OnAccent;
        target.TerminalBackdrop = source.TerminalBackdrop;
        target.Selection = source.Selection;
        target.FocusRing = source.FocusRing;
        target.HoverSurface = source.HoverSurface;
        target.PressedSurface = source.PressedSurface;
        target.DisabledText = source.DisabledText;
        target.TabActiveIndicator = source.TabActiveIndicator;
    }

    private static string ValidOrDefault(string? value, string fallback)
    {
        return IsValidColor(value) ? value!.ToUpperInvariant() : fallback;
    }
}
