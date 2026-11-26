using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using NmTputty.Core.Models;
using NmTputty.Core.Services;

namespace NmTputty.IsolatedDesktopSoak;

internal static partial class Program
{
    private static async Task<QuickConnectEvidence>
        ExerciseQuickConnectAsync(
            IntPtr desktop,
            IntPtr harnessDesktop,
            string desktopName,
            string appPath,
            string appDirectory,
            string puttyPath,
            int port,
            IDictionary<int, ProcessIdentity> appIdentities,
            IDictionary<int, ProcessIdentity> puttyIdentities)
    {
        await WriteQuickConnectWorkspaceAsync(
            appDirectory,
            puttyPath);
        return await RunOnDesktopStaThreadAsync(
            desktop,
            () => RunQuickConnectLifecycleAsync(
                desktop,
                harnessDesktop,
                desktopName,
                appPath,
                appDirectory,
                port,
                appIdentities,
                puttyIdentities));
    }

    private static async Task<QuickConnectEvidence>
        RunQuickConnectLifecycleAsync(
            IntPtr desktop,
            IntPtr harnessDesktop,
            string desktopName,
            string appPath,
            string appDirectory,
            int port,
            IDictionary<int, ProcessIdentity> appIdentities,
            IDictionary<int, ProcessIdentity> puttyIdentities)
    {
        if (NativeMethods.GetThreadDesktop(
                NativeMethods.GetCurrentThreadId()) != desktop)
        {
            throw new InvalidOperationException(
                "The Quick Connect UI Automation worker is not on the " +
                "isolated desktop.");
        }

        var workspacePath = Path.Combine(
            appDirectory,
            "nmtputty.json");
        var evidence = new QuickConnectEvidence
        {
            UsedIsolatedDesktop = true,
            Protocol = ConnectionProtocol.Raw.ToString(),
            Host = "127.0.0.1",
            Port = port,
        };
        var initialDocument = await new JsonWorkspaceStore(workspacePath)
            .LoadAsync();
        evidence.InitialProfileCount = initialDocument.Profiles.Count;
        evidence.InitialOpenProfileIdCount =
            initialDocument.OpenProfileIds.Count;
        evidence.InitialOpenSessionCount =
            initialDocument.OpenSessions.Count;
        evidence.InitialDockLayoutPresent =
            initialDocument.DockLayout is not null;
        RequireEmptyQuickConnectWorkspace(
            initialDocument,
            "initial");

        var launched = NativeMethods.StartOnDesktop(
            appPath,
            appDirectory,
            desktopName);
        using (var app = Process.GetProcessById(launched.ProcessId))
        {
            appIdentities[app.Id] = ProcessIdentity.Capture(app);
            evidence.ApplicationProcessId = app.Id;
            var mainWindow = await WaitForMainWindowAsync(
                desktop,
                app,
                LaunchTimeout);
            evidence.MainWindowHandle =
                NativeMethods.FormatHandle(mainWindow);
            evidence.FoundOnIsolatedDesktop =
                NativeMethods.EnumerateDesktopWindows(desktop)
                    .Contains(mainWindow);
            evidence.FoundOnHarnessDesktop =
                NativeMethods.EnumerateDesktopWindows(harnessDesktop)
                    .Contains(mainWindow);
            if (!evidence.FoundOnIsolatedDesktop ||
                evidence.FoundOnHarnessDesktop)
            {
                throw new InvalidOperationException(
                    "The Quick Connect application escaped its isolated " +
                    "desktop.");
            }

            await WaitForStableNoHostedTerminalsAsync(
                app,
                mainWindow,
                TimeSpan.FromMilliseconds(500));
            _ = await WaitForAutomationElementAsync(
                mainWindow,
                "No open sessions",
                ControlType.Text,
                LaunchTimeout);
            await OpenQuickConnectFlyoutAsync(mainWindow);
            await SelectQuickConnectProtocolAsync(
                mainWindow,
                app.Id,
                ConnectionProtocol.Raw.ToString(),
                LaunchTimeout);
            await SetAutomationValueByIdAsync(
                mainWindow,
                "QuickHostTextBox",
                evidence.Host,
                LaunchTimeout);
            await SetAutomationValueByIdAsync(
                mainWindow,
                "QuickPortTextBox",
                port.ToString(CultureInfo.InvariantCulture),
                LaunchTimeout);
            await SetAutomationValueByIdAsync(
                mainWindow,
                "QuickUsernameTextBox",
                string.Empty,
                LaunchTimeout);

            var firstOpen = await WaitForAutomationElementByIdAsync(
                mainWindow,
                "QuickConnectButton",
                ControlType.Button,
                LaunchTimeout);
            evidence.OpenButtonName = firstOpen.Current.Name;
            evidence.OpenButtonHelpText = firstOpen.Current.HelpText;
            InvokeAutomationElement(firstOpen);
            var firstHosted = await WaitForHostedPuttyAsync(
                app,
                mainWindow,
                expectedCount: 1,
                LaunchTimeout);
            _ = await WaitForAutomationElementAsync(
                mainWindow,
                evidence.Host,
                ControlType.ListItem,
                LaunchTimeout);

            // A successful open closes the flyout; reopen it with the same fields.
            await OpenQuickConnectFlyoutAsync(mainWindow);
            var secondOpen = await WaitForAutomationElementByIdAsync(
                mainWindow,
                "QuickConnectButton",
                ControlType.Button,
                LaunchTimeout);
            InvokeAutomationElement(secondOpen);
            var hosted = await WaitForHostedPuttyAsync(
                app,
                mainWindow,
                expectedCount: 2,
                LaunchTimeout);
            _ = await WaitForAutomationElementAsync(
                mainWindow,
                $"{evidence.Host} (2)",
                ControlType.ListItem,
                LaunchTimeout);
            evidence.OpenedSessionTitles =
                [evidence.Host, $"{evidence.Host} (2)"];
            evidence.TerminalProcessIds = hosted
                .Select(window => window.ProcessId)
                .Order()
                .ToArray();
            evidence.TerminalWindowHandles = hosted
                .Select(window =>
                    NativeMethods.FormatHandle(window.Handle))
                .ToArray();
            evidence.DistinctTerminalProcesses =
                evidence.TerminalProcessIds.Distinct().Count() == 2;
            if (!evidence.DistinctTerminalProcesses ||
                !evidence.TerminalProcessIds.Contains(
                    firstHosted.Single().ProcessId))
            {
                throw new InvalidOperationException(
                    "Quick Connect did not create two independent terminal " +
                    "processes.");
            }

            foreach (var processId in evidence.TerminalProcessIds)
            {
                using var process = Process.GetProcessById(processId);
                puttyIdentities[processId] =
                    ProcessIdentity.Capture(process);
            }

            var liveDocument = await new JsonWorkspaceStore(workspacePath)
                .LoadAsync();
            evidence.LiveProfileCount = liveDocument.Profiles.Count;
            evidence.LiveOpenProfileIdCount =
                liveDocument.OpenProfileIds.Count;
            evidence.LiveOpenSessionCount =
                liveDocument.OpenSessions.Count;
            evidence.LiveDockLayoutPresent =
                liveDocument.DockLayout is not null;
            RequireEmptyQuickConnectWorkspace(
                liveDocument,
                "while two Quick Connect tabs were open");

            var terminalIdentities = evidence.TerminalProcessIds
                .Select(processId => puttyIdentities[processId])
                .ToArray();
            var terminalHandles = hosted
                .Select(window => window.Handle)
                .ToArray();
            await CloseQuickConnectApplicationAsync(
                app,
                mainWindow,
                terminalIdentities,
                terminalHandles,
                "initial");
            evidence.ApplicationExitedNormally = true;
            evidence.ApplicationExitCode = app.ExitCode;
            evidence.TerminalProcessesInvalidated =
                terminalIdentities.Length;
            evidence.TerminalWindowsInvalidated =
                terminalHandles.Length;
            foreach (var processId in evidence.TerminalProcessIds)
            {
                puttyIdentities.Remove(processId);
            }

            appIdentities.Remove(app.Id);
        }

        var afterQuit = await new JsonWorkspaceStore(workspacePath)
            .LoadAsync();
        evidence.AfterQuitProfileCount = afterQuit.Profiles.Count;
        evidence.AfterQuitOpenProfileIdCount =
            afterQuit.OpenProfileIds.Count;
        evidence.AfterQuitOpenSessionCount =
            afterQuit.OpenSessions.Count;
        evidence.AfterQuitActiveSessionPresent =
            afterQuit.ActiveSessionId is not null;
        evidence.AfterQuitDockLayoutPresent =
            afterQuit.DockLayout is not null;
        RequireEmptyQuickConnectWorkspace(
            afterQuit,
            "after quitting two Quick Connect tabs");

        var restart = NativeMethods.StartOnDesktop(
            appPath,
            appDirectory,
            desktopName);
        using (var app = Process.GetProcessById(restart.ProcessId))
        {
            appIdentities[app.Id] = ProcessIdentity.Capture(app);
            evidence.RestartApplicationProcessId = app.Id;
            var mainWindow = await WaitForMainWindowAsync(
                desktop,
                app,
                LaunchTimeout);
            evidence.RestartMainWindowHandle =
                NativeMethods.FormatHandle(mainWindow);
            evidence.RestartFoundOnIsolatedDesktop =
                NativeMethods.EnumerateDesktopWindows(desktop)
                    .Contains(mainWindow);
            evidence.RestartFoundOnHarnessDesktop =
                NativeMethods.EnumerateDesktopWindows(harnessDesktop)
                    .Contains(mainWindow);
            if (!evidence.RestartFoundOnIsolatedDesktop ||
                evidence.RestartFoundOnHarnessDesktop)
            {
                throw new InvalidOperationException(
                    "The restarted Quick Connect application escaped its " +
                    "isolated desktop.");
            }

            await WaitForStableNoHostedTerminalsAsync(
                app,
                mainWindow,
                TimeSpan.FromSeconds(2));
            _ = await WaitForAutomationElementAsync(
                mainWindow,
                "No open sessions",
                ControlType.Text,
                LaunchTimeout);
            await OpenQuickConnectFlyoutAsync(mainWindow);
            _ = await WaitForAutomationElementByIdAsync(
                mainWindow,
                "QuickConnectButton",
                ControlType.Button,
                LaunchTimeout);
            evidence.RestartEmptyStateAccessible = true;

            await CloseQuickConnectApplicationAsync(
                app,
                mainWindow,
                [],
                [],
                "restart");
            evidence.RestartApplicationExitedNormally = true;
            evidence.RestartApplicationExitCode = app.ExitCode;
            appIdentities.Remove(app.Id);
        }

        var finalDocument = await new JsonWorkspaceStore(workspacePath)
            .LoadAsync();
        evidence.FinalProfileCount = finalDocument.Profiles.Count;
        evidence.FinalOpenProfileIdCount =
            finalDocument.OpenProfileIds.Count;
        evidence.FinalOpenSessionCount =
            finalDocument.OpenSessions.Count;
        evidence.FinalActiveSessionPresent =
            finalDocument.ActiveSessionId is not null;
        evidence.FinalDockLayoutPresent =
            finalDocument.DockLayout is not null;
        RequireEmptyQuickConnectWorkspace(
            finalDocument,
            "after the empty restart");
        evidence.NoWorkspaceResidue = true;
        return evidence;
    }

    private static async Task WriteQuickConnectWorkspaceAsync(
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
                TerminalLayout = TerminalLayoutMode.Docked,
                WindowWidth = 1240,
                WindowHeight = 780,
                ShowServerTree = false,
            },
            Profiles = [],
            OpenProfileIds = [],
            OpenSessions = [],
            ActiveSessionId = null,
            DockLayout = null,
            ShellPreferences = new ShellPreferences
            {
                ShowStartPage = true,
                ShowToolbar = true,
                ShowMainMenu = true,
                ShowSessionNavigator = true,
                ShowSidebar = false,
                ShowTabCloseButtons = true,
                ConfirmQuitWithOpenSessions = false,
            },
        };
        await new JsonWorkspaceStore(
                Path.Combine(appDirectory, "nmtputty.json"))
            .SaveAsync(document);
    }

    // Quick connect fields live in a toolbar flyout opened on demand.
    internal static async Task OpenQuickConnectFlyoutAsync(IntPtr mainWindow)
    {
        InvokeAutomationElement(await WaitForAutomationElementByIdAsync(
            mainWindow,
            "QuickConnectToggleButton",
            ControlType.Button,
            LaunchTimeout));
        _ = await WaitForAutomationElementByIdAsync(
            mainWindow,
            "QuickHostTextBox",
            ControlType.Edit,
            LaunchTimeout);
    }

    private static async Task SelectQuickConnectProtocolAsync(
        IntPtr mainWindow,
        int applicationProcessId,
        string itemName,
        TimeSpan timeout)
    {
        var combo = await WaitForAutomationElementByIdAsync(
            mainWindow,
            "QuickProtocolComboBox",
            ControlType.ComboBox,
            timeout);
        if (!combo.TryGetCurrentPattern(
                ExpandCollapsePattern.Pattern,
                out var expandObject) ||
            expandObject is not ExpandCollapsePattern expand)
        {
            throw new InvalidOperationException(
                "The Quick Connect protocol selector does not expose " +
                "ExpandCollapse.");
        }

        if (expand.Current.ExpandCollapseState !=
            ExpandCollapseState.Expanded)
        {
            expand.Expand();
        }

        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                var condition = new AndCondition(
                    new PropertyCondition(
                        AutomationElement.NameProperty,
                        itemName),
                    new PropertyCondition(
                        AutomationElement.ControlTypeProperty,
                        ControlType.ListItem),
                    new PropertyCondition(
                        AutomationElement.ProcessIdProperty,
                        applicationProcessId));
                var item = combo.FindFirst(
                               TreeScope.Descendants,
                               condition) ??
                           AutomationElement.RootElement.FindFirst(
                               TreeScope.Descendants,
                               condition);
                if (item is not null)
                {
                    SelectAutomationElement(item);
                    if (IsAutomationSelectionItemSelected(item))
                    {
                        combo = await WaitForAutomationElementByIdAsync(
                            mainWindow,
                            "QuickProtocolComboBox",
                            ControlType.ComboBox,
                            timeout);
                        if (combo.TryGetCurrentPattern(
                                ExpandCollapsePattern.Pattern,
                                out expandObject) &&
                            expandObject is ExpandCollapsePattern
                                currentExpand &&
                            currentExpand.Current.ExpandCollapseState ==
                                ExpandCollapseState.Expanded)
                        {
                            currentExpand.Collapse();
                        }

                        var selected =
                            ReadSelectedAutomationItemNames(combo);
                        if (selected.SequenceEqual(
                                [itemName],
                                StringComparer.Ordinal))
                        {
                            return;
                        }
                    }
                }
            }
            catch (ElementNotAvailableException)
            {
                // Retry while the WPF combo popup recreates its peer.
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            $"The Quick Connect protocol '{itemName}' was not selected.");
    }

    private static async Task WaitForStableNoHostedTerminalsAsync(
        Process app,
        IntPtr mainWindow,
        TimeSpan stableDuration)
    {
        var deadline = DateTime.UtcNow + stableDuration;
        while (DateTime.UtcNow < deadline)
        {
            if (app.HasExited)
            {
                throw new InvalidOperationException(
                    "The application exited while verifying an empty Quick " +
                    "Connect workspace.");
            }

            var hosted = NativeMethods.FindHostedPuttyWindows(
                mainWindow,
                app.Id);
            if (hosted.Length != 0)
            {
                throw new InvalidOperationException(
                    "An ephemeral Quick Connect terminal was restored.");
            }

            await Task.Delay(PollInterval);
        }
    }

    private static async Task CloseQuickConnectApplicationAsync(
        Process app,
        IntPtr mainWindow,
        IReadOnlyList<ProcessIdentity> terminalIdentities,
        IReadOnlyList<IntPtr> terminalHandles,
        string stage)
    {
        if (!NativeMethods.PostMessage(
                mainWindow,
                NativeMethods.WmClose,
                IntPtr.Zero,
                IntPtr.Zero))
        {
            throw new Win32Exception(
                Marshal.GetLastWin32Error(),
                $"Could not close the {stage} Quick Connect application.");
        }

        if (!await WaitForExitAsync(
                app,
                TimeSpan.FromSeconds(30)) ||
            app.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"The {stage} Quick Connect application did not close " +
                "normally.");
        }

        await WaitForConditionAsync(
            () => terminalIdentities.All(identity =>
                !ProcessIdentity.IsAlive(identity)),
            LaunchTimeout,
            $"A {stage} Quick Connect terminal process survived app exit.");
        await WaitForConditionAsync(
            () => terminalHandles.All(handle =>
                !NativeMethods.IsWindow(handle)),
            LaunchTimeout,
            $"A {stage} Quick Connect terminal HWND survived app exit.");
    }

    private static void RequireEmptyQuickConnectWorkspace(
        WorkspaceDocument document,
        string stage)
    {
        if (document.Profiles.Count != 0 ||
            document.OpenProfileIds.Count != 0 ||
            document.OpenSessions.Count != 0 ||
            document.ActiveSessionId is not null ||
            document.DockLayout is not null)
        {
            throw new InvalidOperationException(
                $"The Quick Connect workspace retained profile, session, " +
                $"active-tab, or dock-layout residue {stage}.");
        }
    }
}

internal sealed class QuickConnectEvidence
{
    public bool UsedIsolatedDesktop { get; set; }

    public string Protocol { get; set; } = string.Empty;

    public string Host { get; set; } = string.Empty;

    public int Port { get; set; }

    public int InitialProfileCount { get; set; }

    public int InitialOpenProfileIdCount { get; set; }

    public int InitialOpenSessionCount { get; set; }

    public bool InitialDockLayoutPresent { get; set; }

    public int ApplicationProcessId { get; set; }

    public string MainWindowHandle { get; set; } = string.Empty;

    public bool FoundOnIsolatedDesktop { get; set; }

    public bool FoundOnHarnessDesktop { get; set; }

    public string OpenButtonName { get; set; } = string.Empty;

    public string OpenButtonHelpText { get; set; } = string.Empty;

    public string[] OpenedSessionTitles { get; set; } = [];

    public int[] TerminalProcessIds { get; set; } = [];

    public string[] TerminalWindowHandles { get; set; } = [];

    public bool DistinctTerminalProcesses { get; set; }

    public int LiveProfileCount { get; set; }

    public int LiveOpenProfileIdCount { get; set; }

    public int LiveOpenSessionCount { get; set; }

    public bool LiveDockLayoutPresent { get; set; }

    public bool ApplicationExitedNormally { get; set; }

    public int? ApplicationExitCode { get; set; }

    public int TerminalProcessesInvalidated { get; set; }

    public int TerminalWindowsInvalidated { get; set; }

    public int AfterQuitProfileCount { get; set; }

    public int AfterQuitOpenProfileIdCount { get; set; }

    public int AfterQuitOpenSessionCount { get; set; }

    public bool AfterQuitActiveSessionPresent { get; set; }

    public bool AfterQuitDockLayoutPresent { get; set; }

    public int RestartApplicationProcessId { get; set; }

    public string RestartMainWindowHandle { get; set; } = string.Empty;

    public bool RestartFoundOnIsolatedDesktop { get; set; }

    public bool RestartFoundOnHarnessDesktop { get; set; }

    public bool RestartEmptyStateAccessible { get; set; }

    public bool RestartApplicationExitedNormally { get; set; }

    public int? RestartApplicationExitCode { get; set; }

    public int FinalProfileCount { get; set; }

    public int FinalOpenProfileIdCount { get; set; }

    public int FinalOpenSessionCount { get; set; }

    public bool FinalActiveSessionPresent { get; set; }

    public bool FinalDockLayoutPresent { get; set; }

    public bool NoWorkspaceResidue { get; set; }
}
