using System.IO;
using System.Windows;
using System.Windows.Media;
using Ellipse = System.Windows.Shapes.Ellipse;
using NmTputty.App.Services;
using NmTputty.App.Views;
using NmTputty.Core.Models;

// Executable checks for the Themes/ resource organisation and ThemeService.
// Runs inside the private-desktop feature-view child with the compiled App.
internal static class ThemeResourceScenarios
{
    private static readonly string[] StyleKeys =
    [
        "AppWindowStyle", "WindowCaptionButtonStyle", "MenuSeparatorStyle",
        "ScrollBarThumbStyle", "TabStatusDotStyle", "AccentButtonStyle",
        "TextCaption", "TextBody", "TextBodyStrong", "TextSubtitle",
        "TextTitle", "TextDisplay", "IconGlyph",
    ];

    public static void Run(Application application)
    {
        string[] semanticKeys =
        [
            "OnAccentBrush", "TerminalBackdropBrush", "SelectionBrush",
            "FocusRingBrush", "HoverSurfaceBrush", "PressedSurfaceBrush",
            "DisabledTextBrush", "TabActiveIndicatorBrush",
        ];
        Check(
            semanticKeys.All(ThemeService.BrushKeys.Contains) &&
            ThemeService.BrushKeys.Count == 19,
            "ThemeService does not own every semantic brush key.");

        // Before ThemeService runs, the merged Brushes.xaml supplies the
        // light defaults; they must match the light palette exactly.
        var light = ThemeService.LightPalette;
        Check(
            BrushColor(application, "OnAccentBrush") == light.OnAccent &&
            BrushColor(application, "SelectionBrush") == light.Selection &&
            BrushColor(application, "WindowBrush") == light.Window,
            "Brushes.xaml defaults drifted from ThemeService.LightPalette.");
        foreach (var key in ThemeService.BrushKeys)
        {
            Check(
                application.TryFindResource(key) is SolidColorBrush,
                $"Theme brush '{key}' is missing from the merged resources.");
        }

        foreach (var key in StyleKeys)
        {
            Check(
                application.TryFindResource(key) is Style,
                $"Style '{key}' is missing from the merged resources.");
        }

        double[] scale =
        [
            FontSize(application, "TextCaption"), FontSize(application, "TextBody"),
            FontSize(application, "TextSubtitle"), FontSize(application, "TextTitle"),
            FontSize(application, "TextDisplay"),
        ];
        Check(
            scale.Zip(scale.Skip(1)).All(pair => pair.First < pair.Second) &&
            FontSize(application, "TextBodyStrong") == FontSize(application, "TextBody"),
            "The typography styles do not form an increasing scale.");
        Check(
            application.TryFindResource(typeof(System.Windows.Controls.Button)) is Style,
            "The implicit Button style is missing.");
        Check(
            application.TryFindResource("TabStatusDotStyle") is Style { TargetType: var dotType } &&
            dotType == typeof(Ellipse),
            "The shared status-dot style does not target Ellipse.");

        // ThemeService writes brushes by key into Application.Resources; the
        // top-level value must shadow the merged-dictionary default.
        ThemeService.Apply("Custom", new ThemePalette { Accent = "#123456" });
        Check(
            application.TryFindResource("AccentBrush") is SolidColorBrush accent &&
            accent.Color == Color.FromRgb(0x12, 0x34, 0x56),
            "ThemeService did not override the merged accent brush.");
        ThemeService.Apply("Dark");
        Check(
            application.TryFindResource("WindowBrush") is SolidColorBrush window &&
            window.Color == Color.FromRgb(0x15, 0x19, 0x1F),
            "ThemeService did not apply the dark window brush.");
        Check(
            BrushColor(application, "OnAccentBrush") == new ThemePalette().OnAccent,
            "ThemeService did not apply the dark OnAccent token.");

        // A saved low-contrast palette renders with readable text.
        ThemeService.Apply(
            "Custom",
            new ThemePalette { Window = "#FFFFFF", Text = "#F0F0F0" });
        Check(
            BrushColor(application, "TextBrush") != "#F0F0F0",
            "ThemeService rendered unreadable custom text.");
        ThemeService.Apply("Light");
        Console.WriteLine("PASS theme resources merge from Themes/ and ThemeService applies semantic tokens");
    }

    public static void RunWindows()
    {
        RunNoHardcodedColours();
        var editor = new ThemeEditorWindow(new ThemePalette());
        Check(editor.Rows.Count == 19, "The theme editor does not expose every palette token.");
        editor.Close();
        var message = new ThemedMessageBoxWindow(
            "Body",
            "Caption",
            MessageBoxButton.OKCancel,
            MessageBoxImage.Warning,
            MessageBoxResult.OK,
            MessageBoxOptions.None);
        var defaultButton = message.ButtonPanel.Children
            .OfType<System.Windows.Controls.Button>()
            .Single(button => button.IsDefault);
        Check(
            ReferenceEquals(defaultButton.Style, Application.Current.FindResource("AccentButtonStyle")),
            "The message-box default button is not the accent button.");
        message.Close();
        Console.WriteLine("PASS themed dialogs resolve every shared resource");
    }

    /// <summary>
    /// Colours belong to palette tokens: no XAML outside Themes/Brushes.xaml
    /// may hardcode a hex or named colour.
    /// </summary>
    public static void RunNoHardcodedColours()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "nmtputty.sln")))
        {
            directory = directory.Parent;
        }

        if (directory is null)
        {
            Console.WriteLine("SKIP hardcoded colour scan: source tree not found");
            return;
        }

        var appRoot = Path.Combine(directory.FullName, "src", "NmTputty.App");
        var literal = new System.Text.RegularExpressions.Regex(
            "(?:Background|Foreground|Fill|Stroke|BorderBrush|Color|CaretBrush|Value)=\"" +
            "(?:#[0-9A-Fa-f]{3,8}|White|Black|Red|Green|Blue|Gray|Grey|Yellow|Orange|Silver)\"");
        var offenders = Directory
            .EnumerateFiles(appRoot, "*.xaml", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) &&
                !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) &&
                !path.EndsWith(Path.Combine("Themes", "Brushes.xaml"), StringComparison.OrdinalIgnoreCase))
            .SelectMany(path => File.ReadLines(path)
                .Select((line, index) => (path, line, index))
                .Where(item => literal.IsMatch(item.line))
                .Select(item => $"{Path.GetRelativePath(appRoot, item.path)}:{item.index + 1}"))
            .ToArray();
        Check(
            offenders.Length == 0,
            "Hardcoded colours found; use a palette brush token: " + string.Join(", ", offenders));
        Console.WriteLine("PASS application XAML uses palette tokens instead of literal colours");
    }

    private static double FontSize(Application application, string styleKey)
    {
        var style = (Style)application.FindResource(styleKey);
        for (var current = style; current is not null; current = current.BasedOn)
        {
            var setter = current.Setters
                .OfType<Setter>()
                .FirstOrDefault(item => item.Property == System.Windows.Controls.TextBlock.FontSizeProperty);
            if (setter is not null)
            {
                return (double)setter.Value;
            }
        }

        throw new InvalidOperationException($"Text style '{styleKey}' sets no font size.");
    }

    private static string BrushColor(Application application, string key)
    {
        var color = ((SolidColorBrush)application.FindResource(key)).Color;
        return color.A == 0xFF
            ? $"#{color.R:X2}{color.G:X2}{color.B:X2}"
            : $"#{color.A:X2}{color.R:X2}{color.G:X2}{color.B:X2}";
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
