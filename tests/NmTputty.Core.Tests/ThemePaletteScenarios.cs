using System.Text.Json;
using NmTputty.Core.Models;
using NmTputty.Core.Services;

namespace NmTputty.Core.Tests;

internal static class ThemePaletteScenarios
{
    public static IReadOnlyList<(string Name, Action Test)> Cases { get; } =
    [
        ("Schema 10 custom palette fixture migrates semantic tokens", MigratesSchema10Fixture),
        ("Current-schema semantic tokens are preserved or derived when invalid", PreservesCurrentTokens),
        ("Built-in palette defaults meet the text contrast target", DefaultsMeetContrast),
        ("Low-contrast palettes warn and render readable without rewriting", LowContrastIsNonDestructive),
    ];

    public static void RunAll()
    {
        foreach (var (_, test) in Cases)
        {
            test();
        }
    }

    private static void MigratesSchema10Fixture()
    {
        var fixture = Path.Combine(
            AppContext.BaseDirectory,
            "fixtures",
            "workspace",
            "schema-10-custom-theme.json");
        True(File.Exists(fixture), "The schema 10 palette fixture is missing.");
        WithTemporaryWorkspace(path =>
        {
            File.Copy(fixture, path);
            var store = new JsonWorkspaceStore(path);
            var migrated = store.LoadAsync().GetAwaiter().GetResult();
            var palette = migrated.Settings.CustomTheme;
            True(
                migrated.SchemaVersion == WorkspaceDocument.CurrentSchemaVersion,
                "The schema 10 workspace was not migrated in memory.");
            True(
                palette.Window == "#F7F3EA" && palette.Accent == "#8A4B08" &&
                palette.Danger == "#B3261E",
                "Migration changed a saved base colour.");

            var darkDefaults = new ThemePalette();
            True(
                palette.Selection != darkDefaults.Selection &&
                palette.HoverSurface == "#EFE8DA" &&
                palette.TabActiveIndicator == "#8A4B08" &&
                palette.TerminalBackdrop == "#101318",
                "A light legacy palette did not derive its semantic tokens.");
            True(
                ThemePaletteValidator.ContrastRatio(palette.OnAccent, palette.Accent) >=
                    ThemePaletteValidator.MinimumTextContrast,
                "The derived OnAccent colour is not legible on the accent.");
            True(
                ThemePaletteValidator.DeriveSemanticTokens(palette).Selection ==
                    palette.Selection,
                "Migration did not use the documented derivation.");

            store.SaveAsync(migrated).GetAwaiter().GetResult();
            using (var json = JsonDocument.Parse(File.ReadAllText(path)))
            {
                var root = json.RootElement;
                True(
                    root.GetProperty("schemaVersion").GetInt32() ==
                        WorkspaceDocument.CurrentSchemaVersion,
                    "The migrated workspace did not save the current schema.");
                True(
                    root.GetProperty("settings")
                        .GetProperty("customTheme")
                        .GetProperty("onAccent")
                        .GetString() == palette.OnAccent,
                    "The migrated semantic tokens were not persisted.");
            }

            var reloaded = store.LoadAsync().GetAwaiter().GetResult();
            True(
                reloaded.Settings.CustomTheme.Selection == palette.Selection &&
                reloaded.Settings.CustomTheme.OnAccent == palette.OnAccent,
                "Reloading a migrated palette changed its tokens.");
        });
    }

    private static void PreservesCurrentTokens()
    {
        WithTemporaryWorkspace(path =>
        {
            File.WriteAllText(
                path,
                $$"""
                {
                  "schemaVersion": {{WorkspaceDocument.CurrentSchemaVersion}},
                  "settings": {
                    "theme": "Custom",
                    "customTheme": {
                      "accent": "#112233",
                      "selection": "#abcdef",
                      "focusRing": "not-a-colour"
                    }
                  }
                }
                """);
            var palette = new JsonWorkspaceStore(path)
                .LoadAsync()
                .GetAwaiter()
                .GetResult()
                .Settings
                .CustomTheme;
            True(palette.Selection == "#ABCDEF", "A saved semantic token was not kept.");
            True(
                palette.FocusRing == ThemePaletteValidator
                    .DeriveSemanticTokens(palette)
                    .FocusRing,
                "An invalid semantic token was not derived from the base colours.");
            True(
                palette.OnAccent == new ThemePalette().OnAccent,
                "An omitted current-schema token did not use its default.");
        });

        var copy = new ThemePalette { DisabledText = "#010203" }.Copy();
        True(copy.DisabledText == "#010203", "Palette copy dropped a semantic token.");
    }

    private static void DefaultsMeetContrast()
    {
        True(
            ThemePaletteValidator.CheckContrast(new ThemePalette()).Count == 0,
            "The default dark palette fails the contrast check.");
        True(
            ThemePaletteValidator.CheckContrast(ThemePaletteValidator.Normalize(null)).Count == 0,
            "The normalized default palette fails the contrast check.");
    }

    private static void LowContrastIsNonDestructive()
    {
        var weak = new ThemePalette
        {
            Window = "#FFFFFF",
            Text = "#EEEEEE",
            Accent = "#FFFF00",
            OnAccent = "#FFFFFF",
        };
        var normalized = ThemePaletteValidator.Normalize(weak);
        True(
            normalized.Text == "#EEEEEE" && normalized.OnAccent == "#FFFFFF",
            "Normalization rewrote a saved low-contrast colour.");

        var issues = ThemePaletteValidator.CheckContrast(normalized);
        True(
            issues.Any(issue => issue.ForegroundToken == "Text") &&
            issues.Any(issue => issue.ForegroundToken == "OnAccent") &&
            issues.All(issue => issue.Describe().Contains(":1", StringComparison.Ordinal)),
            "Low-contrast text pairs were not reported.");

        var readable = ThemePaletteValidator.EnsureReadable(normalized);
        True(
            ThemePaletteValidator.CheckContrast(readable).Count == 0,
            "The render-time palette is still unreadable.");
        True(
            readable.Window == normalized.Window && readable.Accent == normalized.Accent,
            "Render-time adjustment changed a background colour.");
    }

    private static void WithTemporaryWorkspace(Action<string> test)
    {
        var root = Path.Combine(
            Path.GetTempPath(),
            "nmtputty-tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            test(Path.Combine(root, "workspace.json"));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static void True(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
