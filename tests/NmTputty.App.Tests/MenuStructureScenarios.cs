using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using NmTputty.App;
using NmTputty.Core.Commands;
using NmTputty.Core.Models;
using NmTputty.Core.Services;

/// <summary>
/// Private-desktop checks for the grouped main menu: the Session menu groups,
/// the single Settings entry, the Theme submenu and the Send key submenu.
/// </summary>
internal static class MenuStructureScenarios
{
    public static void RunAll()
    {
        var document = new WorkspaceDocument
        {
            ShellPreferences = new ShellPreferences { ConfirmQuitWithOpenSessions = false },
        };
        var main = new MainWindow(new MemoryStore(), document, false);
        try
        {
            CheckSessionMenuGroups(main);
            CheckToolsAndThemeMenus(main);
            CheckSendKeyMenu(main);
            CheckCommandPaletteKeepsSettingsEntries(main);
            CheckImportExportSubmenu(main);
        }
        finally
        {
            main.Close();
            main.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }
    }

    private static void CheckSessionMenuGroups(MainWindow main)
    {
        var server = TopLevel(main, "ServerMenu");
        var session = TopLevel(main, "SessionMenu");
        Check(Items(server).Any(item => AutomationProperties.GetAutomationId(item) == "AttachPuttyWindowMenuItem") &&
            Items(session).All(item => AutomationProperties.GetAutomationId(item) != "AttachPuttyWindowMenuItem"),
            "Attach terminal window was not moved to the Server menu.");

        string[][] expectedGroups =
        [
            ["NextSessionMenu", "PreviousSessionMenu", "FocusTerminalMenu"],
            ["DuplicateSessionMenu", "RenameSessionMenu", "MoveSessionEarlierMenu", "MoveSessionLaterMenu", "DockSessionMenu", "ReconnectSessionMenu", "DetachSessionMenu", "CloseSessionMenu"],
            ["PuttySystemMenu", "TerminalSettingsMenu"],
            ["SendKeyMenu", "SendCredentialMenu", "SendStoredCredentialMenu"],
            ["ForgetStoredCredentialMenu"],
        ];
        var groups = new List<List<string>> { new() };
        foreach (var item in session.Items)
        {
            if (item is Separator) groups.Add([]);
            else if (item is MenuItem menuItem) groups[^1].Add(menuItem.Name);
        }
        Check(groups.Count == expectedGroups.Length &&
            groups.Zip(expectedGroups).All(pair => pair.First.SequenceEqual(pair.Second)),
            "The Session menu is not grouped as Navigate, Tab, Terminal, Input and Credentials: " +
            string.Join(" | ", groups.Select(group => string.Join(",", group))));
        Check(AccessKeysAreUnique(session), "Session menu access keys collide.");
        Console.WriteLine("PASS Session menu is grouped into Navigate, Tab, Terminal, Input and Credentials");
    }

    private static void CheckToolsAndThemeMenus(MainWindow main)
    {
        var tools = TopLevel(main, "ToolsMenu");
        var headers = Items(tools).Select(item => item.Header as string ?? string.Empty).ToArray();
        Check(Items(tools).Count(item => AutomationProperties.GetAutomationId(item) == "SettingsMenuItem") == 1 &&
            !headers.Any(header => header.Contains("Hotkeys", StringComparison.Ordinal) ||
                header.Contains("Toolbar", StringComparison.Ordinal) ||
                header.Contains("Appearance", StringComparison.Ordinal)),
            "Tools still duplicates the Settings categories as separate items.");

        var view = TopLevel(main, "ViewMenu");
        var theme = Items(view).SingleOrDefault(item => AutomationProperties.GetAutomationId(item) == "ThemeMenu");
        Check(theme is not null &&
            Items(theme).Select(AutomationProperties.GetAutomationId).SequenceEqual(
                ["LightThemeMenuItem", "DarkThemeMenuItem", "SystemThemeMenuItem", "CustomThemeMenuItem"]) &&
            Items(view).All(item => !(item.Tag is string tag && tag is "Light" or "Dark" or "System" or "Custom")),
            "Theme quick-switch items are not grouped in one View > Theme submenu.");
        Console.WriteLine("PASS Tools has one Settings entry and View groups themes in a submenu");
    }

    private static void CheckSendKeyMenu(MainWindow main)
    {
        var sendKey = (MenuItem)main.FindName("SendKeyMenu");
        var direct = Items(sendKey).Where(item => item.Tag is string).ToArray();
        var all = Descendants(sendKey).Where(item => item.Tag is string).Select(item => (string)item.Tag).ToArray();
        string[] expected =
        [
            "Enter", "Escape", "Tab", "Backspace", "Delete", "Insert", "Up", "Down", "Left", "Right",
            "Home", "End", "PageUp", "PageDown",
            "F1", "F2", "F3", "F4", "F5", "F6", "F7", "F8", "F9", "F10", "F11", "F12",
        ];
        Check(direct.Length <= 9 && all.Length == expected.Length && all.Order().SequenceEqual(expected.Order()) &&
            Items(sendKey).Any(item => AutomationProperties.GetAutomationId(item) == "SendKeyFunctionMenu"),
            "Send key did not keep every key while shrinking to the common keys plus submenus.");
        Console.WriteLine("PASS Send key lists common keys with navigation and function-key submenus");
    }

    private static void CheckCommandPaletteKeepsSettingsEntries(MainWindow main)
    {
        var commands = ((System.Collections.IEnumerable)typeof(MainWindow)
            .GetMethod("BuildCommandPaletteCommands", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(main, [])!).Cast<object>()
            .Select(command => (ShellCommandDescriptor)command.GetType().GetProperty("Descriptor")!.GetValue(command)!)
            .Select(descriptor => descriptor.Id)
            .ToHashSet();
        Check(new[] { ShellCommandIds.ToolsAppearance, ShellCommandIds.ToolsHotkeys, ShellCommandIds.ToolsToolbarActions, ShellCommandIds.ToolsSettings }
                .All(commands.Contains),
            "The command palette lost a Settings category entry after menu consolidation.");
        Console.WriteLine("PASS command palette still lists Appearance, Hotkeys, Toolbar and Settings");
    }

    private static void CheckImportExportSubmenu(MainWindow main)
    {
        var menu = (Menu)main.FindName("MainMenu");
        var server = TopLevel(main, "ServerMenu");
        Check(menu.Items.OfType<MenuItem>().All(item => AutomationProperties.GetAutomationId(item) != "ImportMenu"),
            "Import is still a top-level menu.");
        // The import items are rebuilt whenever hotkeys change; export must survive every rebuild.
        var rebuild = typeof(MainWindow).GetMethod("BuildImportMenu", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        rebuild.Invoke(main, []);
        rebuild.Invoke(main, []);
        var importExport = Items(server).SingleOrDefault(item => AutomationProperties.GetAutomationId(item) == "ImportMenu");
        var ids = importExport is null ? [] : Items(importExport).Select(AutomationProperties.GetAutomationId).ToArray();
        Check(importExport is not null && (importExport.Header as string)?.Replace("_", string.Empty) == "Import / Export" &&
            ids.Any(id => id.StartsWith("ImportMenu.ConnectionSource.", StringComparison.Ordinal)) &&
            ids.Contains("ImportMenu.Mtputty") && ids.Contains("ImportMenu.NmtputtyTree") &&
            ids.Count(id => id == "ExportServerTreeMenuItem") == 1 && ids[^1] == "ExportServerTreeMenuItem" &&
            Items(server).All(item => AutomationProperties.GetAutomationId(item) != "ExportServerTreeMenuItem"),
            "Server > Import / Export does not hold every import item followed by Export server tree: " + string.Join(",", ids));
        Console.WriteLine("PASS Server > Import / Export holds every import item and Export server tree");
    }

    private static bool AccessKeysAreUnique(MenuItem menu)
    {
        var keys = Items(menu)
            .Select(item => item.Header as string ?? string.Empty)
            .Select(header => header.IndexOf('_') is var index and >= 0 && index + 1 < header.Length
                ? char.ToUpperInvariant(header[index + 1])
                : '\0')
            .Where(key => key != '\0')
            .ToArray();
        return keys.Length == keys.Distinct().Count();
    }

    internal static MenuItem TopLevel(MainWindow main, string automationId) =>
        ((Menu)main.FindName("MainMenu")).Items.OfType<MenuItem>()
            .Single(item => AutomationProperties.GetAutomationId(item) == automationId);

    internal static IEnumerable<MenuItem> Items(MenuItem menu) => menu.Items.OfType<MenuItem>();

    internal static IEnumerable<MenuItem> Descendants(MenuItem menu) =>
        Items(menu).SelectMany(item => new[] { item }.Concat(Descendants(item)));

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class MemoryStore : IWorkspaceStore
    {
        public string FilePath => "memory";
        public Task<WorkspaceDocument> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(new WorkspaceDocument());
        public Task SaveAsync(WorkspaceDocument document, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
