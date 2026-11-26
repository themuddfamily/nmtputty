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
        "TextTitle", "TextDisplay", "IconGlyph", "IconButtonStyle",
        "IconButtonSmallStyle",
    ];

    public static void Run(Application application)
    {
        // Deterministic regardless of the test machine's contrast setting.
        var liveProbe = ThemeService.HighContrastProbe;
        ThemeService.HighContrastProbe = () => false;
        try
        {
            RunResources(application);
            RunHighContrast(application);
        }
        finally
        {
            ThemeService.HighContrastProbe = liveProbe;
        }
    }

    private static void RunResources(Application application)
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
            application.TryFindResource("Space1") is 4d &&
            application.TryFindResource("Space2") is 8d &&
            application.TryFindResource("Space3") is 12d &&
            application.TryFindResource("Space4") is 16d &&
            application.TryFindResource("Space6") is 24d &&
            application.TryFindResource("Inset2") is Thickness { Left: 8, Bottom: 8 },
            "The spacing scale resources are missing or changed.");
        var iconButton = new System.Windows.Controls.Button
        {
            Style = (Style)application.FindResource("IconButtonStyle"),
        };
        iconButton.ApplyTemplate();
        Check(
            iconButton.Width == iconButton.Height && iconButton.Width > 0 &&
            iconButton.Template.FindName("FocusRing", iconButton) is System.Windows.Controls.Border,
            "IconButtonStyle is not a square button with a focus ring.");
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

    private static void RunHighContrast(Application application)
    {
        var mapped = ThemeService.ResolveResources("Dark", null, highContrast: true, systemDark: true);
        Check(
            ThemeService.BrushKeys.All(mapped.ContainsKey) &&
            mapped["TextBrush"] == Hex(SystemColors.WindowTextColor) &&
            mapped["WindowBrush"] == Hex(SystemColors.WindowColor) &&
            mapped["AccentBrush"] == Hex(SystemColors.HighlightColor) &&
            mapped["OnAccentBrush"] == Hex(SystemColors.HighlightTextColor) &&
            mapped["FocusRingBrush"] == Hex(SystemColors.HighlightColor) &&
            mapped["DisabledTextBrush"] == Hex(SystemColors.GrayTextColor),
            "High contrast did not map the brush tokens to SystemColors.");

        var originalProbe = ThemeService.HighContrastProbe;
        try
        {
            ThemeService.HighContrastProbe = () => true;
            ThemeService.Apply("Dark");
            Check(
                ThemeService.IsWatchingSystemTheme,
                "ThemeService is not listening for high-contrast changes.");
            Check(
                BrushColor(application, "TextBrush") == Hex(SystemColors.WindowTextColor),
                "Applying a theme under high contrast did not use SystemColors.");

            // Simulate Windows turning high contrast off at runtime.
            ThemeService.HighContrastProbe = () => false;
            ThemeService.RefreshFromSystem();
            Check(
                BrushColor(application, "WindowBrush") == ThemeService.DarkPalette.Window,
                "Leaving high contrast did not restore the requested theme.");
        }
        finally
        {
            ThemeService.HighContrastProbe = originalProbe;
            ThemeService.StopWatchingSystemTheme();
        }

        Check(
            !ThemeService.IsWatchingSystemTheme,
            "ThemeService did not unsubscribe from system theme events.");
        ThemeService.Apply("Light");
        ThemeService.StopWatchingSystemTheme();
        Console.WriteLine("PASS high contrast maps tokens to SystemColors and follows runtime changes");
    }

    private static string Hex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    public static void RunWindows()
    {
        RunNoHardcodedColours();
        RunTypographyAndIconButtonScan();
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
    /// Files styled by this design pass use the type scale and icon-button
    /// styles instead of raw font sizes, MDL2 font names or ad-hoc widths.
    /// </summary>
    public static void RunTypographyAndIconButtonScan()
    {
        var appRoot = FindAppRoot();
        if (appRoot is null)
        {
            Console.WriteLine("SKIP typography scan: source tree not found");
            return;
        }

        string[] files =
        [
            "MainWindow.xaml", "ServerTreeImportDecisionWindow.xaml",
            Path.Combine("Views", "AttachPuttyWindowWindow.xaml"),
            Path.Combine("Views", "CommandPaletteWindow.xaml"),
            Path.Combine("Views", "HelpWindow.xaml"),
            Path.Combine("Views", "MoveTreeItemWindow.xaml"),
            Path.Combine("Views", "ScriptReferenceWindow.xaml"),
            Path.Combine("Views", "SendScriptWindow.xaml"),
            Path.Combine("Views", "ThemeEditorWindow.xaml"),
            Path.Combine("Views", "ThemedMessageBoxWindow.xaml"),
        ];
        var forbidden = new System.Text.RegularExpressions.Regex(
            @"FontSize=""[0-9.]+""|Segoe MDL2|<Button\s[^>]*Width=""(?:2[0-9]|3[0-6])""",
            System.Text.RegularExpressions.RegexOptions.Singleline);
        var offenders = files
            .Select(file => (file, text: File.ReadAllText(Path.Combine(appRoot, file))))
            .SelectMany(item => forbidden.Matches(item.text)
                .Select(match => $"{item.file}:{item.text[..match.Index].Count(c => c == '\n') + 1}"))
            .ToArray();
        Check(
            offenders.Length == 0,
            "Raw font sizes, MDL2 font names or ad-hoc icon button widths found: " +
            string.Join(", ", offenders));
        Console.WriteLine("PASS styled views use the type scale, IconGlyph and icon button styles");
    }

    private static string? FindAppRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "nmtputty.sln")))
        {
            directory = directory.Parent;
        }

        return directory is null
            ? null
            : Path.Combine(directory.FullName, "src", "NmTputty.App");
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
