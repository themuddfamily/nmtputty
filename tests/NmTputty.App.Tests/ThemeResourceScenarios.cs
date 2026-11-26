using System.Windows;
using System.Windows.Media;
using System.Windows.Shapes;
using NmTputty.App.Services;
using NmTputty.App.Views;
using NmTputty.Core.Models;

// Executable checks for the Themes/ resource organisation and ThemeService.
// Runs inside the private-desktop feature-view child with the compiled App.
internal static class ThemeResourceScenarios
{
    private static readonly string[] BrushKeys =
    [
        "WindowBrush", "SurfaceBrush", "SurfaceAltBrush", "BorderBrush",
        "TextBrush", "MutedTextBrush", "AccentBrush", "AccentHoverBrush",
        "SuccessBrush", "WarningBrush", "DangerBrush",
    ];

    private static readonly string[] StyleKeys =
    [
        "AppWindowStyle", "WindowCaptionButtonStyle", "MenuSeparatorStyle",
        "ScrollBarThumbStyle", "TabStatusDotStyle",
    ];

    public static void Run(Application application)
    {
        foreach (var key in BrushKeys)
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
        ThemeService.Apply("Light");
        Console.WriteLine("PASS theme resources merge from Themes/ and ThemeService overrides them");
    }

    public static void RunWindows()
    {
        var editor = new ThemeEditorWindow(new ThemePalette());
        Check(editor.Rows.Count > 0, "The theme editor did not load palette rows.");
        editor.Close();
        var message = new ThemedMessageBoxWindow(
            "Body",
            "Caption",
            MessageBoxButton.OKCancel,
            MessageBoxImage.Warning,
            MessageBoxResult.OK,
            MessageBoxOptions.None);
        message.Close();
        Console.WriteLine("PASS themed dialogs resolve every shared resource");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
