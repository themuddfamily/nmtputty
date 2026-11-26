namespace NmTputty.Core.Models;

/// <summary>
/// A custom colour palette. The first eleven values are base colours; the
/// remaining values are semantic tokens added in workspace schema 11. Palettes
/// saved before schema 11 have their semantic tokens derived from the base
/// colours during migration (see <c>ThemePaletteValidator.DeriveSemanticTokens</c>).
/// Property defaults are the built-in dark theme.
/// </summary>
public sealed class ThemePalette
{
    public string Window { get; set; } = "#15191F";

    public string Surface { get; set; } = "#1E242C";

    public string SurfaceAlternate { get; set; } = "#272E38";

    public string Border { get; set; } = "#3A4451";

    public string Text { get; set; } = "#EDF2F7";

    public string MutedText { get; set; } = "#A8B2C1";

    public string Accent { get; set; } = "#5B8FF7";

    public string AccentHover { get; set; } = "#78A5FF";

    public string Success { get; set; } = "#56D364";

    public string Warning { get; set; } = "#E3B341";

    public string Danger { get; set; } = "#F06A6A";

    /// <summary>Foreground drawn on Accent surfaces (buttons, checked boxes).</summary>
    public string OnAccent { get; set; } = "#0B1220";

    /// <summary>Backdrop behind embedded terminal windows.</summary>
    public string TerminalBackdrop { get; set; } = "#101318";

    /// <summary>Background of selected rows and items; drawn under Text.</summary>
    public string Selection { get; set; } = "#2A3F66";

    /// <summary>Keyboard focus indicator.</summary>
    public string FocusRing { get; set; } = "#9CC0FF";

    /// <summary>Background of interactive surfaces under the pointer.</summary>
    public string HoverSurface { get; set; } = "#2C3440";

    /// <summary>Background of interactive surfaces while pressed.</summary>
    public string PressedSurface { get; set; } = "#36404D";

    /// <summary>Foreground of disabled content.</summary>
    public string DisabledText { get; set; } = "#6B7584";

    /// <summary>Indicator stripe on the active session tab.</summary>
    public string TabActiveIndicator { get; set; } = "#5B8FF7";

    public ThemePalette Copy()
    {
        return new ThemePalette
        {
            Window = Window,
            Surface = Surface,
            SurfaceAlternate = SurfaceAlternate,
            Border = Border,
            Text = Text,
            MutedText = MutedText,
            Accent = Accent,
            AccentHover = AccentHover,
            Success = Success,
            Warning = Warning,
            Danger = Danger,
            OnAccent = OnAccent,
            TerminalBackdrop = TerminalBackdrop,
            Selection = Selection,
            FocusRing = FocusRing,
            HoverSurface = HoverSurface,
            PressedSurface = PressedSurface,
            DisabledText = DisabledText,
            TabActiveIndicator = TabActiveIndicator
        };
    }
}
