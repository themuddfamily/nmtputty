using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Automation;
using NmTputty.Core.Models;
using NmTputty.Core.Services;

namespace NmTputty.IsolatedDesktopSoak;

internal static partial class Program
{
    private static async Task<CommandPaletteEvidence>
        ExerciseCommandPaletteAsync(
            IntPtr desktop,
            IntPtr harnessDesktop,
            string desktopName,
            string appPath,
            string appDirectory,
            string outputDirectory,
            string puttyPath,
            IDictionary<int, ProcessIdentity> appIdentities)
    {
        await WriteCommandPaletteWorkspaceAsync(
            appDirectory,
            puttyPath);
        return await RunOnDesktopStaThreadAsync(
            desktop,
            () => RunCommandPaletteLifecycleAsync(
                desktop,
                harnessDesktop,
                desktopName,
                appPath,
                appDirectory,
                outputDirectory,
                appIdentities));
    }

    private static async Task<CommandPaletteEvidence>
        RunCommandPaletteLifecycleAsync(
            IntPtr desktop,
            IntPtr harnessDesktop,
            string desktopName,
            string appPath,
            string appDirectory,
            string outputDirectory,
            IDictionary<int, ProcessIdentity> appIdentities)
    {
        if (NativeMethods.GetThreadDesktop(
                NativeMethods.GetCurrentThreadId()) != desktop)
        {
            throw new InvalidOperationException(
                "The command-palette UI Automation worker is not on the " +
                "isolated desktop.");
        }

        var evidence = new CommandPaletteEvidence
        {
            UsedIsolatedDesktop = true,
        };
        var workspacePath = Path.Combine(appDirectory, "nmtputty.json");
        var started = NativeMethods.StartOnDesktop(
            appPath,
            appDirectory,
            desktopName);
        using var app = Process.GetProcessById(started.ProcessId);
        appIdentities[app.Id] = ProcessIdentity.Capture(app);
        evidence.ApplicationProcessId = app.Id;
        var mainWindow = await WaitForMainWindowAsync(
            desktop,
            app,
            LaunchTimeout);
        evidence.MainWindowHandle = NativeMethods.FormatHandle(mainWindow);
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
            var accessButton = await WaitForAutomationElementByIdAsync(
                mainWindow,
                "CommandPaletteAccessButton",
                ControlType.Button,
                LaunchTimeout);
            evidence.AccessButtonName = accessButton.Current.Name;
            evidence.AccessButtonHelpText =
                accessButton.Current.HelpText;
            if (evidence.AccessButtonName != "Open command palette" ||
                string.IsNullOrWhiteSpace(evidence.AccessButtonHelpText))
            {
                throw new InvalidOperationException(
                    "The always-visible command-palette entry point lost " +
                    "its accessible name or help text.");
            }

            var initialPalette = await OpenCommandPaletteAsync(
                desktop,
                app.Id,
                mainWindow,
                LaunchTimeout);
            evidence.InitialPaletteHandle =
                NativeMethods.FormatHandle(initialPalette);
            var controls = await ReadCommandPaletteControlsAsync(
                initialPalette,
                LaunchTimeout);
            evidence.SearchName = controls.Search.Current.Name;
            evidence.ListName = controls.List.Current.Name;
            evidence.RunName = controls.Run.Current.Name;
            evidence.CancelName = controls.Cancel.Current.Name;
            evidence.InitialResultText =
                controls.Result.Current.Name;
            evidence.InitialSelection =
                ReadSelectedAutomationItemNames(controls.List);
            if (evidence.InitialResultText != "38 matching commands")
            {
                throw new InvalidOperationException(
                    "The command palette did not expose the complete " +
                    $"bounded catalog. Observed '{evidence.InitialResultText}'.");
            }

            await SetCommandPaletteSearchAsync(
                initialPalette,
                "close selected session",
                LaunchTimeout);
            var disabled = await WaitForCommandPaletteStateAsync(
                initialPalette,
                "1 matching command",
                "Close selected session",
                runEnabled: false,
                LaunchTimeout);
            evidence.DisabledCommandName =
                disabled.Selection.Single();
            evidence.DisabledReason =
                disabled.SelectionText;
            evidence.DisabledRunEnabled =
                disabled.Run.Current.IsEnabled;
            if (evidence.DisabledReason !=
                "Select an open session first.")
            {
                throw new InvalidOperationException(
                    "The unavailable command did not explain its current " +
                    "state.");
            }

            InvokeAutomationElement(disabled.Cancel);
            await WaitForConditionAsync(
                () => !NativeMethods.IsWindow(initialPalette),
                LaunchTimeout,
                "The first command palette did not close.");

            var appearancePalette = await OpenCommandPaletteAsync(
                desktop,
                app.Id,
                mainWindow,
                LaunchTimeout);
            await SetCommandPaletteSearchAsync(
                appearancePalette,
                "theme light dark",
                LaunchTimeout);
            var appearanceState =
                await WaitForCommandPaletteStateAsync(
                    appearancePalette,
                    "1 matching command",
                    "Open appearance settings",
                    runEnabled: true,
                    LaunchTimeout);
            evidence.AppearanceSelection =
                appearanceState.Selection.Single();
            InvokeAutomationElement(appearanceState.Run);
            await WaitForConditionAsync(
                () => !NativeMethods.IsWindow(appearancePalette),
                LaunchTimeout,
                "The appearance command did not close the palette.");
            var appearance = await WaitForOwnedDialogAsync(
                desktop,
                app.Id,
                mainWindow,
                "Settings",
                LaunchTimeout);
            evidence.AppearanceDialogHandle =
                NativeMethods.FormatHandle(appearance);
            _ = await WaitForAutomationElementByIdAsync(
                appearance,
                "AppearanceThemeListBox",
                ControlType.List,
                LaunchTimeout);
            var appearanceCancel =
                await WaitForAutomationElementByIdAsync(
                    appearance,
                    "SettingsCancelButton",
                    ControlType.Button,
                    LaunchTimeout);
            InvokeAutomationElement(appearanceCancel);
            await WaitForConditionAsync(
                () => !NativeMethods.IsWindow(appearance),
                LaunchTimeout,
                "The appearance dialog did not close.");

            var addPalette = await OpenCommandPaletteAsync(
                desktop,
                app.Id,
                mainWindow,
                LaunchTimeout);
            await SetCommandPaletteSearchAsync(
                addPalette,
                "add server",
                LaunchTimeout);
            var addState = await WaitForCommandPaletteStateAsync(
                addPalette,
                "2 matching commands",
                "Add server",
                runEnabled: true,
                LaunchTimeout);
            evidence.AddServerSelection =
                addState.Selection.Single();
            InvokeAutomationElement(addState.Run);
            await WaitForConditionAsync(
                () => !NativeMethods.IsWindow(addPalette),
                LaunchTimeout,
                "The Add server command did not close the palette.");
            var addDialog = await WaitForOwnedDialogAsync(
                desktop,
                app.Id,
                mainWindow,
                "Add server",
                LaunchTimeout);
            evidence.AddServerDialogHandle =
                NativeMethods.FormatHandle(addDialog);
            _ = await WaitForAutomationElementByIdAsync(
                addDialog,
                "ProfileNameTextBox",
                ControlType.Edit,
                LaunchTimeout);
            var addCancel = await WaitForAutomationElementByIdAsync(
                addDialog,
                "ProfileCancelButton",
                ControlType.Button,
                LaunchTimeout);
            InvokeAutomationElement(addCancel);
            await WaitForConditionAsync(
                () => !NativeMethods.IsWindow(addDialog),
                LaunchTimeout,
                "The Add server dialog did not close.");

            var emptyPalette = await OpenCommandPaletteAsync(
                desktop,
                app.Id,
                mainWindow,
                LaunchTimeout);
            await SetCommandPaletteSearchAsync(
                emptyPalette,
                "definitely-not-a-command",
                LaunchTimeout);
            var emptyState = await WaitForCommandPaletteStateAsync(
                emptyPalette,
                "No matching commands",
                expectedSelection: null,
                runEnabled: false,
                LaunchTimeout);
            evidence.NoMatchResult = emptyState.Result.Current.Name;
            evidence.NoMatchSelectionCount =
                emptyState.Selection.Length;
            evidence.NoMatchRunEnabled =
                emptyState.Run.Current.IsEnabled;
            InvokeAutomationElement(emptyState.Cancel);
            await WaitForConditionAsync(
                () => !NativeMethods.IsWindow(emptyPalette),
                LaunchTimeout,
                "The no-match command palette did not close.");

            var workspace = await new JsonWorkspaceStore(workspacePath)
                .LoadAsync();
            if (workspace.Profiles.Count != 0 ||
                workspace.Folders.Count != 0 ||
                workspace.OpenSessions.Count != 0 ||
                workspace.ActiveSessionId is not null)
            {
                throw new InvalidOperationException(
                    "Read-only/cancelled palette acceptance changed the " +
                    "empty workspace.");
            }

            evidence.WorkspaceRemainedEmpty = true;
        }
        finally
        {
            if (!app.HasExited)
            {
                evidence.ExitCode =
                    await CloseCommandPaletteApplicationAsync(
                        app,
                        mainWindow,
                        appIdentities);
            }
        }

        return evidence;
    }

    // Runs one palette command; used for actions that no longer have a
    // dedicated toolbar or status-bar button.
    internal static async Task RunCommandPaletteCommandAsync(
        IntPtr desktop,
        int applicationProcessId,
        IntPtr mainWindow,
        string query,
        string expectedResult,
        string commandName)
    {
        var palette = await OpenCommandPaletteAsync(
            desktop,
            applicationProcessId,
            mainWindow,
            LaunchTimeout);
        await SetCommandPaletteSearchAsync(palette, query, LaunchTimeout);
        var state = await WaitForCommandPaletteStateAsync(
            palette,
            expectedResult,
            commandName,
            runEnabled: true,
            LaunchTimeout);
        InvokeAutomationElement(state.Run);
        await WaitForConditionAsync(
            () => !NativeMethods.IsWindow(palette),
            LaunchTimeout,
            $"The command palette did not close after running {commandName}.");
    }

    private static async Task<IntPtr> OpenCommandPaletteAsync(
        IntPtr desktop,
        int applicationProcessId,
        IntPtr mainWindow,
        TimeSpan timeout)
    {
        var access = await WaitForAutomationElementByIdAsync(
            mainWindow,
            "CommandPaletteAccessButton",
            ControlType.Button,
            timeout);
        InvokeAutomationElement(access);
        return await WaitForOwnedDialogAsync(
            desktop,
            applicationProcessId,
            mainWindow,
            "Command palette",
            timeout);
    }

    private static async Task<CommandPaletteControls>
        ReadCommandPaletteControlsAsync(
            IntPtr palette,
            TimeSpan timeout)
    {
        return new CommandPaletteControls(
            await WaitForAutomationElementByIdAsync(
                palette,
                "CommandPaletteSearchTextBox",
                ControlType.Edit,
                timeout),
            await WaitForAutomationElementByIdAsync(
                palette,
                "CommandPaletteList",
                ControlType.List,
                timeout),
            await WaitForAutomationElementByIdAsync(
                palette,
                "CommandPaletteResultText",
                ControlType.Text,
                timeout),
            await WaitForAutomationElementByIdAsync(
                palette,
                "CommandPaletteSelectionText",
                ControlType.Text,
                timeout),
            await WaitForAutomationElementByIdAsync(
                palette,
                "CommandPaletteRunButton",
                ControlType.Button,
                timeout),
            await WaitForAutomationElementByIdAsync(
                palette,
                "CommandPaletteCancelButton",
                ControlType.Button,
                timeout));
    }

    private static async Task SetCommandPaletteSearchAsync(
        IntPtr palette,
        string value,
        TimeSpan timeout)
    {
        var search = await WaitForAutomationElementByIdAsync(
            palette,
            "CommandPaletteSearchTextBox",
            ControlType.Edit,
            timeout);
        if (!search.TryGetCurrentPattern(
                ValuePattern.Pattern,
                out var valueObject) ||
            valueObject is not ValuePattern valuePattern ||
            valuePattern.Current.IsReadOnly)
        {
            throw new InvalidOperationException(
                "The command-palette search box is not writable.");
        }

        valuePattern.SetValue(value);
        await WaitForConditionAsync(
            () =>
            {
                try
                {
                    var current = AutomationElement.FromHandle(palette)
                        .FindFirst(
                            TreeScope.Descendants,
                            new PropertyCondition(
                                AutomationElement.AutomationIdProperty,
                                "CommandPaletteSearchTextBox"));
                    return current?.TryGetCurrentPattern(
                            ValuePattern.Pattern,
                            out var currentValueObject) == true &&
                        currentValueObject is ValuePattern currentValue &&
                        currentValue.Current.Value == value;
                }
                catch (ElementNotAvailableException)
                {
                    return false;
                }
            },
            timeout,
            $"The command-palette query did not become '{value}'.");
    }

    private static async Task<CommandPaletteState>
        WaitForCommandPaletteStateAsync(
            IntPtr palette,
            string expectedResult,
            string? expectedSelection,
            bool runEnabled,
            TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        string observedResult = string.Empty;
        string[] observedSelection = [];
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                var controls = await ReadCommandPaletteControlsAsync(
                    palette,
                    PollInterval);
                observedResult = controls.Result.Current.Name;
                observedSelection =
                    ReadSelectedAutomationItemNames(controls.List);
                var selectionMatches = expectedSelection is null
                    ? observedSelection.Length == 0
                    : observedSelection.SequenceEqual(
                        [expectedSelection],
                        StringComparer.Ordinal);
                if (observedResult == expectedResult &&
                    selectionMatches &&
                    controls.Run.Current.IsEnabled == runEnabled)
                {
                    return new CommandPaletteState(
                        controls.Result,
                        controls.SelectionText.Current.Name,
                        observedSelection,
                        controls.Run,
                        controls.Cancel);
                }
            }
            catch (ElementNotAvailableException)
            {
                // Retry while WPF rebuilds the filtered item peers.
            }
            catch (TimeoutException)
            {
                // Retry the whole palette state until the outer deadline.
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            $"The palette did not reach result '{expectedResult}', " +
            $"selection '{expectedSelection ?? "<none>"}', run enabled " +
            $"'{runEnabled}'. Last result '{observedResult}', selection " +
            $"'{string.Join("', '", observedSelection)}'.");
    }

    private static void RequireCommandPaletteIsolation(
        IntPtr desktop,
        IntPtr harnessDesktop,
        IntPtr mainWindow)
    {
        if (!NativeMethods.EnumerateDesktopWindows(desktop)
                .Contains(mainWindow) ||
            NativeMethods.EnumerateDesktopWindows(harnessDesktop)
                .Contains(mainWindow))
        {
            throw new InvalidOperationException(
                "The command-palette application escaped its isolated " +
                "desktop.");
        }
    }

    private static async Task<int> CloseCommandPaletteApplicationAsync(
        Process app,
        IntPtr mainWindow,
        IDictionary<int, ProcessIdentity> appIdentities)
    {
        if (!NativeMethods.PostMessage(
                mainWindow,
                NativeMethods.WmClose,
                IntPtr.Zero,
                IntPtr.Zero))
        {
            throw new Win32Exception(
                Marshal.GetLastWin32Error(),
                "Could not close the command-palette application.");
        }

        if (!await WaitForExitAsync(
                app,
                TimeSpan.FromSeconds(30)) ||
            app.ExitCode != 0)
        {
            throw new InvalidOperationException(
                "The command-palette application did not close normally.");
        }

        appIdentities.Remove(app.Id);
        return app.ExitCode;
    }

    private static async Task WriteCommandPaletteWorkspaceAsync(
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
                ShowToolbar = false,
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

    private sealed record CommandPaletteControls(
        AutomationElement Search,
        AutomationElement List,
        AutomationElement Result,
        AutomationElement SelectionText,
        AutomationElement Run,
        AutomationElement Cancel);

    private sealed record CommandPaletteState(
        AutomationElement Result,
        string SelectionText,
        string[] Selection,
        AutomationElement Run,
        AutomationElement Cancel);
}

internal sealed class CommandPaletteEvidence
{
    public bool UsedIsolatedDesktop { get; set; }

    public int ApplicationProcessId { get; set; }

    public string MainWindowHandle { get; set; } = string.Empty;

    public string AccessButtonName { get; set; } = string.Empty;

    public string AccessButtonHelpText { get; set; } = string.Empty;

    public string InitialPaletteHandle { get; set; } = string.Empty;

    public string SearchName { get; set; } = string.Empty;

    public string ListName { get; set; } = string.Empty;

    public string RunName { get; set; } = string.Empty;

    public string CancelName { get; set; } = string.Empty;

    public string InitialResultText { get; set; } = string.Empty;

    public string[] InitialSelection { get; set; } = [];

    public string DisabledCommandName { get; set; } = string.Empty;

    public string DisabledReason { get; set; } = string.Empty;

    public bool DisabledRunEnabled { get; set; }

    public string AppearanceSelection { get; set; } = string.Empty;

    public string AppearanceDialogHandle { get; set; } = string.Empty;

    public string AddServerSelection { get; set; } = string.Empty;

    public string AddServerDialogHandle { get; set; } = string.Empty;

    public string NoMatchResult { get; set; } = string.Empty;

    public int NoMatchSelectionCount { get; set; }

    public bool NoMatchRunEnabled { get; set; }

    public bool WorkspaceRemainedEmpty { get; set; }

    public int ExitCode { get; set; }
}
