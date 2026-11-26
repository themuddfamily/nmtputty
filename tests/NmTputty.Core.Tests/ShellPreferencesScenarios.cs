using NmTputty.Core.Commands;
using NmTputty.Core.Models;
using NmTputty.Core.Services;

namespace NmTputty.Core.Tests;

internal static class ShellPreferencesScenarios
{
    public static IReadOnlyList<(string Name, Action Test)> Cases { get; } =
    [
        ("Shell preferences repair invalid values", RepairsInvalidPreferences),
        ("Window placement stays inside its saved display", ClampsToSavedDisplay),
        ("Window placement falls back from a removed display", HandlesRemovedDisplay),
        ("Window placement chooses its largest intersection", ChoosesLargestIntersection),
        ("Send bar visibility is optional and persists", PersistsSendBarVisibility),
    ];

    public static void RunAll()
    {
        foreach (var (_, test) in Cases)
        {
            test();
        }
    }

    private static void RepairsInvalidPreferences()
    {
        var defaults = ShellPreferencesNormalizer.Normalize(null);
        Equal(SessionTreeSortPreference.NameAscending, defaults.TreeSort);
        Equal(320d, defaults.SidebarWidth);
        True(defaults.SortFoldersFirst);
        True(defaults.ShowSessionNavigator);
        True(
            defaults.ToolbarCommandIds.SequenceEqual(
                ToolbarCommandDefaults.Create()));

        var expandedFolderId =
            Guid.Parse("906f82a7-099a-482b-8299-ce3b7d102410");
        var manualItemId =
            Guid.Parse("4b1d557b-974e-4167-b0a3-0e903c53ce25");
        var normalized = ShellPreferencesNormalizer.Normalize(
            new ShellPreferences
            {
                SidebarPlacement = (SidebarPlacement)999,
                SidebarWidth = double.NaN,
                ShowSessionNavigator = false,
                TreeSort = (SessionTreeSortPreference)999,
                WindowPlacement = new SavedWindowPlacement
                {
                    Left = double.PositiveInfinity,
                },
                ExpandedFolderIds =
                [
                    Guid.Empty,
                    expandedFolderId,
                    expandedFolderId,
                ],
                ManualTreeItemOrder =
                [
                    Guid.Empty,
                    manualItemId,
                    manualItemId,
                ],
                ToolbarCommandIds =
                [
                    " tools.appearance ",
                    "tools.appearance",
                    "Invalid command",
                    "plugin.alpha",
                    "server.add",
                    "server.edit",
                    "server.delete",
                    "session.attach",
                    "session.send-script",
                    "help.about",
                    "view.layout.grid",
                ],
            });

        Equal(SidebarPlacement.Left, normalized.SidebarPlacement);
        Equal(SessionTreeSortPreference.Manual, normalized.TreeSort);
        Equal(new ShellPreferences().SidebarWidth, normalized.SidebarWidth);
        True(!normalized.ShowSessionNavigator);
        Equal(1, normalized.ExpandedFolderIds.Count);
        Equal(expandedFolderId, normalized.ExpandedFolderIds[0]);
        Equal(1, normalized.ManualTreeItemOrder.Count);
        Equal(manualItemId, normalized.ManualTreeItemOrder[0]);
        True(normalized.WindowPlacement is null);
        True(
            normalized.ToolbarCommandIds.SequenceEqual(
            [
                "tools.appearance",
                "plugin.alpha",
                "server.add",
                "server.edit",
                "server.delete",
                "session.attach",
                "session.send-script",
                "help.about",
            ]));

        var narrow = ShellPreferencesNormalizer.Normalize(
            new ShellPreferences
            {
                SidebarWidth = 1,
            });
        Equal(ShellPreferencesNormalizer.MinimumSidebarWidth, narrow.SidebarWidth);

        var emptyToolbar = ShellPreferencesNormalizer.Normalize(
            new ShellPreferences
            {
                ToolbarCommandIds = [],
            });
        Equal(0, emptyToolbar.ToolbarCommandIds.Count);
    }

    private static void PersistsSendBarVisibility()
    {
        True(!new ShellPreferences().ShowSendBar);
        var root = Path.Combine(Path.GetTempPath(), "nmtputty-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            // Schema 12 and older workspaces have no showSendBar field; they
            // migrate to schema 13 with the bar hidden and other chrome intact.
            var legacy = Path.Combine(root, "legacy.json");
            File.Copy(
                Path.Combine(AppContext.BaseDirectory, "fixtures", "workspace", "schema-12-shell-preferences.json"),
                legacy);
            var legacyStore = new JsonWorkspaceStore(legacy);
            var migrated = legacyStore.LoadAsync().GetAwaiter().GetResult();
            True(migrated.SchemaVersion == WorkspaceDocument.CurrentSchemaVersion && WorkspaceDocument.CurrentSchemaVersion == 13);
            True(!migrated.ShellPreferences.ShowSendBar &&
                 !migrated.ShellPreferences.ShowToolbar &&
                 !migrated.ShellPreferences.ShowSessionNavigator &&
                 migrated.Folders.Single().Color == FolderColorTag.Green);
            legacyStore.SaveAsync(migrated).GetAwaiter().GetResult();
            True(File.ReadAllText(legacy).Contains("\"schemaVersion\": 13", StringComparison.Ordinal));

            var path = Path.Combine(root, "workspace.json");
            var store = new JsonWorkspaceStore(path);
            store.SaveAsync(new WorkspaceDocument
            {
                ShellPreferences = new ShellPreferences { ShowSendBar = true },
            }).GetAwaiter().GetResult();
            True(File.ReadAllText(path).Contains("\"showSendBar\": true", StringComparison.Ordinal));
            True(store.LoadAsync().GetAwaiter().GetResult().ShellPreferences.ShowSendBar);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static void ClampsToSavedDisplay()
    {
        var displays = Displays();
        var resolved = ShellPreferencesNormalizer.ResolveWindowPlacement(
            new SavedWindowPlacement
            {
                Left = 5000,
                Top = -500,
                Width = 800,
                Height = 600,
                MonitorId = "secondary",
                IsMaximized = true,
            },
            displays);

        Equal("secondary", resolved.MonitorId);
        Equal(3040d, resolved.Left);
        Equal(0d, resolved.Top);
        Equal(800d, resolved.Width);
        Equal(600d, resolved.Height);
        True(resolved.IsMaximized);
    }

    private static void HandlesRemovedDisplay()
    {
        var resolved = ShellPreferencesNormalizer.ResolveWindowPlacement(
            new SavedWindowPlacement
            {
                Left = 9000,
                Top = 9000,
                Width = 1000,
                Height = 700,
                MonitorId = "removed",
            },
            Displays());

        Equal("primary", resolved.MonitorId);
        Equal(920d, resolved.Left);
        Equal(380d, resolved.Top);
    }

    private static void ChoosesLargestIntersection()
    {
        var resolved = ShellPreferencesNormalizer.ResolveWindowPlacement(
            new SavedWindowPlacement
            {
                Left = 1700,
                Top = 100,
                Width = 1000,
                Height = 700,
            },
            Displays());

        Equal("secondary", resolved.MonitorId);
        Equal(1920d, resolved.Left);
    }

    private static IReadOnlyList<DisplayWorkArea> Displays()
    {
        return
        [
            new DisplayWorkArea(
                "primary",
                Left: 0,
                Top: 0,
                Width: 1920,
                Height: 1080,
                IsPrimary: true),
            new DisplayWorkArea(
                "secondary",
                Left: 1920,
                Top: 0,
                Width: 1920,
                Height: 1080),
        ];
    }

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException(
                $"Expected '{expected}', but received '{actual}'.");
        }
    }

    private static void True(bool condition)
    {
        if (!condition)
        {
            throw new InvalidOperationException("Expected condition to be true.");
        }
    }
}
