namespace NmTputty.Core.Models;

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
            Danger = Danger
        };
    }
}
