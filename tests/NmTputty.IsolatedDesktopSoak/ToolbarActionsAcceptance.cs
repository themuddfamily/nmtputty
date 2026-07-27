using System.Diagnostics;
using System.IO;
using System.Windows.Automation;
using NmTputty.Core.Commands;
using NmTputty.Core.Models;
using NmTputty.Core.Services;

namespace NmTputty.IsolatedDesktopSoak;

internal static partial class Program
{
    private static async Task<ToolbarActionsEvidence>
        ExerciseToolbarActionsAsync(
            IntPtr desktop,
            IntPtr harnessDesktop,
            string desktopName,
            string appPath,
            string appDirectory,
            string puttyPath,
            IDictionary<int, ProcessIdentity> appIdentities)
    {
        await WriteToolbarActionsWorkspaceAsync(
            appDirectory,
            puttyPath);
        return await RunOnDesktopStaThreadAsync(
            desktop,
            () => RunToolbarActionsLifecycleAsync(
                desktop,
                harnessDesktop,
                desktopName,
                appPath,
                appDirectory,
                appIdentities));
    }

    private static async Task<ToolbarActionsEvidence>
        RunToolbarActionsLifecycleAsync(
            IntPtr desktop,
            IntPtr harnessDesktop,
            string desktopName,
            string appPath,
            string appDirectory,
            IDictionary<int, ProcessIdentity> appIdentities)
    {
        if (NativeMethods.GetThreadDesktop(
                NativeMethods.GetCurrentThreadId()) != desktop)
        {
            throw new InvalidOperationException(
                "The toolbar-actions UI Automation worker is not on the " +
                "isolated desktop.");
        }

        var evidence = new ToolbarActionsEvidence
        {
            UsedIsolatedDesktop = true,
        };
        var workspacePath = Path.Combine(appDirectory, "nmtputty.json");
        var initialIds = new[]
        {
            "AddServerButton",
            "ToolbarCommandButton.plugin.missing",
            "ToolbarCommandButton.tools.appearance",
        };
        var finalIds = new[]
        {
            "AddServerButton",
            "ToolbarCommandButton.help.about",
            "ToolbarCommandButton.tools.appearance",
        };

        var started = NativeMethods.StartOnDesktop(
            appPath,
            appDirectory,
            desktopName);
        using (var app = Process.GetProcessById(started.ProcessId))
        {
            appIdentities[app.Id] = ProcessIdentity.Capture(app);
            evidence.InitialApplicationProcessId = app.Id;
            var mainWindow = await WaitForMainWindowAsync(
                desktop,
                app,
                LaunchTimeout);
            evidence.InitialMainWindowHandle =
                NativeMethods.FormatHandle(mainWindow);
            RequireCommandPaletteIsolation(
                desktop,
                harnessDesktop,
                mainWindow);
            await WaitForStableNoHostedTerminalsAsync(
                app,
                mainWindow,
                TimeSpan.FromMilliseconds(500));

            try
            {
                var initialToolbar = await WaitForToolbarSnapshotAsync(
                    mainWindow,
                    initialIds,
                    LaunchTimeout);
                evidence.InitialToolbarIds = initialToolbar.Ids;
                evidence.InitialToolbarNames = initialToolbar.Names;
                evidence.InitialToolbarEnabled = initialToolbar.Enabled;
                if (!initialToolbar.Enabled.SequenceEqual(
                    [true, false, true]))
                {
                    throw new InvalidOperationException(
                        "The missing toolbar command was not retained as a " +
                        "disabled placeholder.");
                }

                var palette = await OpenCommandPaletteAsync(
                    desktop,
                    app.Id,
                    mainWindow,
                    LaunchTimeout);
                await SetCommandPaletteSearchAsync(
                    palette,
                    "configure toolbar actions",
                    LaunchTimeout);
                var paletteState = await WaitForCommandPaletteStateAsync(
                    palette,
                    "1 matching command",
                    "Configure toolbar actions",
                    runEnabled: true,
                    LaunchTimeout);
                evidence.EditorCommandSelection =
                    paletteState.Selection.Single();
                InvokeAutomationElement(paletteState.Run);
                await WaitForConditionAsync(
                    () => !NativeMethods.IsWindow(palette),
                    LaunchTimeout,
                    "The toolbar-actions command did not close the palette.");

                var editor = await WaitForOwnedDialogAsync(
                    desktop,
                    app.Id,
                    mainWindow,
                    "Toolbar actions",
                    LaunchTimeout);
                evidence.EditorWindowHandle =
                    NativeMethods.FormatHandle(editor);
                var status = await WaitForAutomationElementByIdAsync(
                    editor,
                    "ToolbarActionsStatusText",
                    ControlType.Text,
                    LaunchTimeout);
                evidence.InitialEditorStatus = status.Current.Name;
                if (evidence.InitialEditorStatus !=
                    "3 of 8 actions selected.")
                {
                    throw new InvalidOperationException(
                        "The toolbar editor did not expose its bounded " +
                        "selection count.");
                }

                var initialConfigured =
                    await WaitForConfiguredToolbarOrderAsync(
                        editor,
                        [
                            "Add server, Server · server.add",
                            "Unavailable command · plugin.missing, " +
                                "command is not installed",
                            "Open appearance settings, " +
                                "Tools · tools.appearance",
                        ],
                        LaunchTimeout);
                evidence.InitialConfiguredItems = initialConfigured;

                var missingItem = await WaitForAutomationElementAsync(
                    editor,
                    "Unavailable command · plugin.missing, " +
                        "command is not installed",
                    ControlType.ListItem,
                    LaunchTimeout);
                SelectAutomationElement(missingItem);
                var remove = await WaitForAutomationElementByIdAsync(
                    editor,
                    "ToolbarCommandRemoveButton",
                    ControlType.Button,
                    LaunchTimeout);
                InvokeAutomationElement(remove);
                _ = await WaitForConfiguredToolbarOrderAsync(
                    editor,
                    [
                        "Add server, Server · server.add",
                        "Open appearance settings, " +
                            "Tools · tools.appearance",
                    ],
                    LaunchTimeout);

                var aboutItem = await WaitForAutomationElementAsync(
                    editor,
                    "About NMT PuTTY, Help · help.about",
                    ControlType.ListItem,
                    LaunchTimeout);
                SelectAutomationElement(aboutItem);
                var add = await WaitForAutomationElementByIdAsync(
                    editor,
                    "ToolbarCommandAddButton",
                    ControlType.Button,
                    LaunchTimeout);
                InvokeAutomationElement(add);
                _ = await WaitForConfiguredToolbarOrderAsync(
                    editor,
                    [
                        "Add server, Server · server.add",
                        "Open appearance settings, " +
                            "Tools · tools.appearance",
                        "About NMT PuTTY, Help · help.about",
                    ],
                    LaunchTimeout);

                var moveUp = await WaitForAutomationElementByIdAsync(
                    editor,
                    "ToolbarCommandMoveUpButton",
                    ControlType.Button,
                    LaunchTimeout);
                await WaitForConditionAsync(
                    () =>
                    {
                        try
                        {
                            return moveUp.Current.IsEnabled;
                        }
                        catch (ElementNotAvailableException)
                        {
                            return false;
                        }
                    },
                    LaunchTimeout,
                    "The selected toolbar command could not be moved.");
                InvokeAutomationElement(moveUp);
                evidence.FinalConfiguredItems =
                    await WaitForConfiguredToolbarOrderAsync(
                        editor,
                        [
                            "Add server, Server · server.add",
                            "About NMT PuTTY, Help · help.about",
                            "Open appearance settings, " +
                                "Tools · tools.appearance",
                        ],
                        LaunchTimeout);

                var save = await WaitForAutomationElementByIdAsync(
                    editor,
                    "ToolbarActionsSaveButton",
                    ControlType.Button,
                    LaunchTimeout);
                InvokeAutomationElement(save);
                await WaitForConditionAsync(
                    () => !NativeMethods.IsWindow(editor),
                    LaunchTimeout,
                    "The toolbar editor did not close after Save.");

                var savedToolbar = await WaitForToolbarSnapshotAsync(
                    mainWindow,
                    finalIds,
                    LaunchTimeout);
                evidence.SavedToolbarIds = savedToolbar.Ids;
                evidence.SavedToolbarNames = savedToolbar.Names;
                if (savedToolbar.Enabled.Any(enabled => !enabled))
                {
                    throw new InvalidOperationException(
                        "A configured built-in toolbar command was disabled.");
                }

                evidence.SavedWorkspaceCommandIds =
                    await WaitForToolbarWorkspaceIdsAsync(
                        workspacePath,
                        [
                            ShellCommandIds.ServerAdd,
                            ShellCommandIds.HelpAbout,
                            ShellCommandIds.ToolsAppearance,
                        ],
                        LaunchTimeout);

                var appearanceButton =
                    await WaitForAutomationElementByIdAsync(
                        mainWindow,
                        "ToolbarCommandButton.tools.appearance",
                        ControlType.Button,
                        LaunchTimeout);
                InvokeAutomationElement(appearanceButton);
                var appearance = await WaitForOwnedDialogAsync(
                    desktop,
                    app.Id,
                    mainWindow,
                    "Application appearance",
                    LaunchTimeout);
                evidence.ToolbarCommandRoutedToExistingDialog = true;
                var cancel = await WaitForAutomationElementByIdAsync(
                    appearance,
                    "AppearanceCancelButton",
                    ControlType.Button,
                    LaunchTimeout);
                InvokeAutomationElement(cancel);
                await WaitForConditionAsync(
                    () => !NativeMethods.IsWindow(appearance),
                    LaunchTimeout,
                    "The appearance dialog did not close.");
            }
            finally
            {
                if (!app.HasExited)
                {
                    evidence.InitialExitCode =
                        await CloseCommandPaletteApplicationAsync(
                            app,
                            mainWindow,
                            appIdentities);
                }
            }
        }

        var restarted = NativeMethods.StartOnDesktop(
            appPath,
            appDirectory,
            desktopName);
        using (var app = Process.GetProcessById(restarted.ProcessId))
        {
            appIdentities[app.Id] = ProcessIdentity.Capture(app);
            evidence.RestartApplicationProcessId = app.Id;
            var mainWindow = await WaitForMainWindowAsync(
                desktop,
                app,
                LaunchTimeout);
            evidence.RestartMainWindowHandle =
                NativeMethods.FormatHandle(mainWindow);
            RequireCommandPaletteIsolation(
                desktop,
                harnessDesktop,
                mainWindow);

            try
            {
                var restartToolbar = await WaitForToolbarSnapshotAsync(
                    mainWindow,
                    finalIds,
                    LaunchTimeout);
                evidence.RestartToolbarIds = restartToolbar.Ids;
                evidence.RestartToolbarNames = restartToolbar.Names;
                evidence.OrderPersistedAcrossRestart = true;
            }
            finally
            {
                if (!app.HasExited)
                {
                    evidence.RestartExitCode =
                        await CloseCommandPaletteApplicationAsync(
                            app,
                            mainWindow,
                            appIdentities);
                }
            }
        }

        return evidence;
    }

    private static async Task<ToolbarSnapshot>
        WaitForToolbarSnapshotAsync(
            IntPtr mainWindow,
            IReadOnlyList<string> expectedIds,
            TimeSpan timeout)
    {
        var expected = expectedIds.ToHashSet(StringComparer.Ordinal);
        var deadline = DateTime.UtcNow + timeout;
        string[] observed = [];
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                var root = AutomationElement.FromHandle(mainWindow);
                var buttons = root.FindAll(
                    TreeScope.Descendants,
                    new PropertyCondition(
                        AutomationElement.ControlTypeProperty,
                        ControlType.Button));
                var matches = Enumerable.Range(0, buttons.Count)
                    .Select(index => buttons[index])
                    .Where(button =>
                        expected.Contains(button.Current.AutomationId))
                    .OrderBy(button =>
                        button.Current.BoundingRectangle.Left)
                    .ToArray();
                observed = matches
                    .Select(button => button.Current.AutomationId)
                    .ToArray();
                if (observed.SequenceEqual(
                    expectedIds,
                    StringComparer.Ordinal))
                {
                    return new ToolbarSnapshot(
                        observed,
                        matches.Select(button => button.Current.Name).ToArray(),
                        matches
                            .Select(button => button.Current.IsEnabled)
                            .ToArray());
                }
            }
            catch (ElementNotAvailableException)
            {
                // Retry while the toolbar projection is rebuilt.
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            "The toolbar did not expose the expected ordered command IDs. " +
            $"Expected [{string.Join(", ", expectedIds)}], observed " +
            $"[{string.Join(", ", observed)}].");
    }

    private static async Task<string[]>
        WaitForConfiguredToolbarOrderAsync(
            IntPtr editor,
            IReadOnlyList<string> expectedNames,
            TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        string[] observed = [];
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                var list = await WaitForAutomationElementByIdAsync(
                    editor,
                    "ConfiguredToolbarCommandList",
                    ControlType.List,
                    PollInterval);
                var items = list.FindAll(
                    TreeScope.Descendants,
                    new PropertyCondition(
                        AutomationElement.ControlTypeProperty,
                        ControlType.ListItem));
                observed = Enumerable.Range(0, items.Count)
                    .Select(index => items[index].Current.Name)
                    .ToArray();
                if (observed.SequenceEqual(
                    expectedNames,
                    StringComparer.Ordinal))
                {
                    return observed;
                }
            }
            catch (ElementNotAvailableException)
            {
                // Retry while WPF replaces the list-item peers.
            }
            catch (TimeoutException)
            {
                // Retry until the outer deadline.
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            "The configured toolbar order did not stabilize. Expected " +
            $"[{string.Join(", ", expectedNames)}], observed " +
            $"[{string.Join(", ", observed)}].");
    }

    private static async Task<string[]> WaitForToolbarWorkspaceIdsAsync(
        string workspacePath,
        IReadOnlyList<string> expected,
        TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        string[] observed = [];
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                var workspace = await new JsonWorkspaceStore(workspacePath)
                    .LoadAsync();
                observed = workspace.ShellPreferences.ToolbarCommandIds
                    .ToArray();
                if (observed.SequenceEqual(
                    expected,
                    StringComparer.Ordinal))
                {
                    return observed;
                }
            }
            catch (IOException)
            {
                // Retry while the atomic workspace replacement completes.
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            "The toolbar command order was not persisted. Expected " +
            $"[{string.Join(", ", expected)}], observed " +
            $"[{string.Join(", ", observed)}].");
    }

    private static async Task WriteToolbarActionsWorkspaceAsync(
        string appDirectory,
        string puttyPath)
    {
        var document = new WorkspaceDocument
        {
            Settings = new WorkspaceSettings
            {
                PuttyPath = puttyPath,
                Theme = "Dark",
                RestoreOpenSessions = true,
                ConfirmBeforeClosingSessions = false,
                CloseTabsOnNormalExit = false,
                CloseTabsOnUnexpectedExit = false,
                FollowTerminalWindowTitle = false,
                TerminalLayout = TerminalLayoutMode.Single,
                WindowWidth = 1240,
                WindowHeight = 780,
                ShowServerTree = false,
            },
            Profiles = [],
            Folders = [],
            OpenProfileIds = [],
            OpenSessions = [],
            ActiveSessionId = null,
            DockLayout = null,
            ShellPreferences = new ShellPreferences
            {
                ShowStartPage = false,
                ShowToolbar = true,
                ToolbarCommandIds =
                [
                    ShellCommandIds.ServerAdd,
                    "plugin.missing",
                    ShellCommandIds.ToolsAppearance,
                ],
                ShowMainMenu = false,
                ShowSessionNavigator = false,
                ShowSidebar = false,
                ShowTabCloseButtons = false,
                ConfirmQuitWithOpenSessions = false,
            },
        };
        await new JsonWorkspaceStore(
                Path.Combine(appDirectory, "nmtputty.json"))
            .SaveAsync(document);
    }

    private sealed record ToolbarSnapshot(
        string[] Ids,
        string[] Names,
        bool[] Enabled);
}

internal sealed class ToolbarActionsEvidence
{
    public bool UsedIsolatedDesktop { get; set; }

    public int InitialApplicationProcessId { get; set; }

    public string InitialMainWindowHandle { get; set; } = string.Empty;

    public string[] InitialToolbarIds { get; set; } = [];

    public string[] InitialToolbarNames { get; set; } = [];

    public bool[] InitialToolbarEnabled { get; set; } = [];

    public string EditorCommandSelection { get; set; } = string.Empty;

    public string EditorWindowHandle { get; set; } = string.Empty;

    public string InitialEditorStatus { get; set; } = string.Empty;

    public string[] InitialConfiguredItems { get; set; } = [];

    public string[] FinalConfiguredItems { get; set; } = [];

    public string[] SavedToolbarIds { get; set; } = [];

    public string[] SavedToolbarNames { get; set; } = [];

    public string[] SavedWorkspaceCommandIds { get; set; } = [];

    public bool ToolbarCommandRoutedToExistingDialog { get; set; }

    public int InitialExitCode { get; set; }

    public int RestartApplicationProcessId { get; set; }

    public string RestartMainWindowHandle { get; set; } = string.Empty;

    public string[] RestartToolbarIds { get; set; } = [];

    public string[] RestartToolbarNames { get; set; } = [];

    public bool OrderPersistedAcrossRestart { get; set; }

    public int RestartExitCode { get; set; }
}
