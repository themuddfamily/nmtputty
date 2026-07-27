using NmTputty.Core.Models;

namespace NmTputty.Core.Services;

public static class ThemePaletteValidator
{
    public static bool IsValidColor(string? value)
    {
        if (value is null || value.Length is not (7 or 9) || value[0] != '#')
        {
            return false;
        }

        return value.AsSpan(1).IndexOfAnyExcept(
            "0123456789abcdefABCDEF".AsSpan()) < 0;
    }

    public static ThemePalette Normalize(ThemePalette? value)
    {
        var defaults = new ThemePalette();
        return new ThemePalette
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
    }

    private static string ValidOrDefault(string? value, string fallback)
    {
        return IsValidColor(value) ? value!.ToUpperInvariant() : fallback;
    }
}
