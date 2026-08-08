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
    private static async Task<TabCloseEvidence> ExerciseTabCloseAsync(
        IntPtr desktop,
        string appPath,
        string appDirectory,
        string outputDirectory,
        string puttyPath,
        int port,
        IDictionary<int, ProcessIdentity> appIdentities,
        IDictionary<int, ProcessIdentity> puttyIdentities)
    {
        var alphaProfileId = Guid.NewGuid();
        var betaProfileId = Guid.NewGuid();
        var alphaSessionId = Guid.NewGuid();
        var betaSessionId = Guid.NewGuid();
        var workspacePath = Path.Combine(appDirectory, "nmtputty.json");
        await WriteTabCloseWorkspaceAsync(
            appDirectory,
            puttyPath,
            port,
            alphaProfileId,
            betaProfileId,
            alphaSessionId,
            betaSessionId);

        var evidence = new TabCloseEvidence
        {
            AlphaSessionId = alphaSessionId,
            BetaSessionId = betaSessionId,
        };

        evidence.Runs.Add(
            await RunVisibleApplicationAsync(
                desktop,
                appPath,
                appDirectory,
                appIdentities,
                puttyIdentities,
                "hide-buttons",
                2,
                async (_, mainWindow, _) =>
                {
                    evidence.InitialCloseButtonCount =
                        await WaitForAutomationElementCountByIdAsync(
                            mainWindow,
                            "SessionTabCloseButton",
                            ControlType.Button,
                            2,
                            LaunchTimeout);
                    var sessionTabList =
                        await WaitForAutomationElementByIdAsync(
                            mainWindow,
                            "SessionTabList",
                            ControlType.List,
                            LaunchTimeout);
                    evidence.InitialSessionBarHeight =
                        sessionTabList.Current.BoundingRectangle.Height;
                    var sessionTabItems = sessionTabList.FindAll(
                        TreeScope.Children,
                        new PropertyCondition(
                            AutomationElement.ControlTypeProperty,
                            ControlType.ListItem));
                    evidence.AccessibleSessionStatuses = sessionTabItems
                        .Cast<AutomationElement>()
                        .Select(item => item.Current.ItemStatus)
                        .ToArray();
                    evidence.VisibleConnectedStatusTextCount =
                        sessionTabList.FindAll(
                            TreeScope.Descendants,
                            new AndCondition(
                                new PropertyCondition(
                                    AutomationElement.ControlTypeProperty,
                                    ControlType.Text),
                                new PropertyCondition(
                                    AutomationElement.NameProperty,
                                    "Connected")))
                        .Count;
                    if (evidence.InitialSessionBarHeight > 36 ||
                        evidence.VisibleConnectedStatusTextCount != 0 ||
                        evidence.AccessibleSessionStatuses.Length != 2 ||
                        evidence.AccessibleSessionStatuses.Any(status =>
                            status != "Connected"))
                    {
                        throw new InvalidOperationException(
                            "The compact session bar retained visible status " +
                            "text, exceeded 36 pixels, or lost accessible " +
                            "connection state.");
                    }

                    evidence.InitialShownCapture = CaptureThemedWindow(
                        mainWindow,
                        outputDirectory,
                        "tab-close-buttons-shown.png",
                        ("#15191F", "#1E242C"));

                    await SetCloseButtonPreferenceAsync(
                        desktop,
                        mainWindow,
                        workspacePath,
                        show: false,
                        LaunchTimeout);
                    evidence.HiddenCloseButtonCount =
                        await WaitForAutomationElementCountByIdAsync(
                            mainWindow,
                            "SessionTabCloseButton",
                            ControlType.Button,
                            0,
                            LaunchTimeout);
                    evidence.HiddenCapture = CaptureThemedWindow(
                        mainWindow,
                        outputDirectory,
                        "tab-close-buttons-hidden.png",
                        ("#15191F", "#1E242C"));
                }));

        evidence.Runs.Add(
            await RunVisibleApplicationAsync(
                desktop,
                appPath,
                appDirectory,
                appIdentities,
                puttyIdentities,
                "restore-buttons-and-confirm-close",
                2,
                async (app, mainWindow, hostedWindows) =>
                {
                    evidence.RestartHiddenCloseButtonCount =
                        await WaitForAutomationElementCountByIdAsync(
                            mainWindow,
                            "SessionTabCloseButton",
                            ControlType.Button,
                            0,
                            LaunchTimeout);
                    evidence.RestartHiddenCapture = CaptureThemedWindow(
                        mainWindow,
                        outputDirectory,
                        "tab-close-buttons-hidden-restart.png",
                        ("#15191F", "#1E242C"));

                    await SetCloseButtonPreferenceAsync(
                        desktop,
                        mainWindow,
                        workspacePath,
                        show: true,
                        LaunchTimeout);
                    evidence.RestoredCloseButtonCount =
                        await WaitForAutomationElementCountByIdAsync(
                            mainWindow,
                            "SessionTabCloseButton",
                            ControlType.Button,
                            2,
                            LaunchTimeout);
                    evidence.RestoredShownCapture = CaptureThemedWindow(
                        mainWindow,
                        outputDirectory,
                        "tab-close-buttons-restored.png",
                        ("#15191F", "#1E242C"));

                    var alpha = await WaitForAutomationElementAsync(
                        mainWindow,
                        "Close Alpha",
                        ControlType.ListItem,
                        LaunchTimeout);
                    SelectAutomationElement(alpha);
                    var alphaWindow = await WaitForSingleVisibleHostedWindowAsync(
                        mainWindow,
                        app.Id,
                        hostedWindows
                            .Select(window => window.ProcessId)
                            .ToHashSet(),
                        LaunchTimeout);
                    evidence.RetainedProcessId = alphaWindow.ProcessId;

                    var beta = await WaitForAutomationElementAsync(
                        mainWindow,
                        "Close Beta",
                        ControlType.ListItem,
                        LaunchTimeout);
                    SelectAutomationElement(beta);
                    var betaWindow = await WaitForSingleVisibleHostedWindowAsync(
                        mainWindow,
                        app.Id,
                        hostedWindows
                            .Select(window => window.ProcessId)
                            .ToHashSet(),
                        LaunchTimeout);
                    evidence.ClosedProcessId = betaWindow.ProcessId;
                    if (evidence.ClosedProcessId == evidence.RetainedProcessId)
                    {
                        throw new InvalidOperationException(
                            "The tab selections did not expose distinct terminal HWNDs.");
                    }

                    await InvokeTabCloseButtonAsync(
                        beta,
                        LaunchTimeout);
                    var cancelDialog = await WaitForOwnedDialogAsync(
                        desktop,
                        app.Id,
                        mainWindow,
                        "Close session",
                        LaunchTimeout);
                    await CheckDoNotWarnAgainAsync(
                        cancelDialog,
                        LaunchTimeout);
                    await InvokeDialogButtonAsync(
                        cancelDialog,
                        "No",
                        LaunchTimeout);
                    await WaitForConditionAsync(
                        () => !NativeMethods.IsWindow(cancelDialog),
                        LaunchTimeout,
                        "The cancelled close prompt did not close.");
                    await WaitForAutomationElementAsync(
                        mainWindow,
                        "Close Beta",
                        ControlType.ListItem,
                        LaunchTimeout);
                    if (!ProcessIdentity.IsAlive(
                            puttyIdentities[evidence.ClosedProcessId]) ||
                        !ProcessIdentity.IsAlive(
                            puttyIdentities[evidence.RetainedProcessId]))
                    {
                        throw new InvalidOperationException(
                            "Choosing No ended a terminal process.");
                    }

                    await WaitForCloseConfirmationPreferenceAsync(
                        workspacePath,
                        expected: true,
                        LaunchTimeout);
                    evidence.CancelledOptOutWasIgnored = true;
                    evidence.NoCancelledClose = true;
                    beta = await WaitForAutomationElementAsync(
                        mainWindow,
                        "Close Beta",
                        ControlType.ListItem,
                        LaunchTimeout);
                    await InvokeTabCloseButtonAsync(
                        beta,
                        LaunchTimeout);
                    var confirmDialog = await WaitForOwnedDialogAsync(
                        desktop,
                        app.Id,
                        mainWindow,
                        "Close session",
                        LaunchTimeout);
                    await CheckDoNotWarnAgainAsync(
                        confirmDialog,
                        LaunchTimeout);
                    await InvokeDialogButtonAsync(
                        confirmDialog,
                        "Yes",
                        LaunchTimeout);
                    await WaitForConditionAsync(
                        () => !NativeMethods.IsWindow(confirmDialog),
                        LaunchTimeout,
                        "The confirmed close prompt did not close.");
                    await WaitForConditionAsync(
                        () => !ProcessIdentity.IsAlive(
                            puttyIdentities[evidence.ClosedProcessId]),
                        LaunchTimeout,
                        "The targeted terminal process survived Yes.");
                    await WaitForConditionAsync(
                        () => FindAutomationElement(
                            mainWindow,
                            "Close Beta",
                            ControlType.ListItem) is null,
                        LaunchTimeout,
                        "The targeted tab survived Yes.");
                    if (!ProcessIdentity.IsAlive(
                            puttyIdentities[evidence.RetainedProcessId]))
                    {
                        throw new InvalidOperationException(
                            "Confirming Beta's close ended Alpha.");
                    }

                    await WaitForCloseConfirmationPreferenceAsync(
                        workspacePath,
                        expected: false,
                        LaunchTimeout);
                    await WaitForOpenSessionIdsAsync(
                        workspacePath,
                        [alphaSessionId],
                        LaunchTimeout);
                    evidence.ConfirmedOptOutPersisted = true;
                    evidence.YesClosedOnlyTarget = true;
                }));

        evidence.Runs.Add(
            await RunVisibleApplicationAsync(
                desktop,
                appPath,
                appDirectory,
                appIdentities,
                puttyIdentities,
                "final-restart",
                1,
                async (_, mainWindow, hostedWindows) =>
                {
                    evidence.FinalRestartCloseButtonCount =
                        await WaitForAutomationElementCountByIdAsync(
                            mainWindow,
                            "SessionTabCloseButton",
                            ControlType.Button,
                            1,
                            LaunchTimeout);
                    if (FindAutomationElement(
                            mainWindow,
                            "Close Beta",
                            ControlType.ListItem) is not null)
                    {
                        throw new InvalidOperationException(
                            "The closed Beta tab returned after restart.");
                    }

                    evidence.FinalRestartCapture = CaptureThemedWindow(
                        mainWindow,
                        outputDirectory,
                        "tab-close-final-restart.png",
                        ("#15191F", "#1E242C"));

                    var alpha = await WaitForAutomationElementAsync(
                        mainWindow,
                        "Close Alpha",
                        ControlType.ListItem,
                        LaunchTimeout);
                    var alphaProcessId = hostedWindows.Single().ProcessId;
                    await InvokeTabCloseButtonAsync(alpha, LaunchTimeout);
                    await WaitForConditionAsync(
                        () => !ProcessIdentity.IsAlive(
                            puttyIdentities[alphaProcessId]),
                        LaunchTimeout,
                        "The opted-out close did not end Alpha.");
                    await WaitForConditionAsync(
                        () => FindAutomationElement(
                            mainWindow,
                            "Close Alpha",
                            ControlType.ListItem) is null,
                        LaunchTimeout,
                        "The opted-out close did not remove Alpha's tab.");
                    if (FindOwnedDialog(
                            desktop,
                            NativeMethods.DescribeWindow(mainWindow).ProcessId,
                            mainWindow,
                            "Close session") != IntPtr.Zero)
                    {
                        throw new InvalidOperationException(
                            "A close prompt appeared after the opt-out was persisted.");
                    }

                    evidence.SubsequentCloseSkippedPrompt = true;
                }));

        var finalDocument = await new JsonWorkspaceStore(workspacePath)
            .LoadAsync();
        evidence.FinalShowCloseButtons =
            finalDocument.ShellPreferences.ShowTabCloseButtons;
        evidence.FinalConfirmBeforeClosingSessions =
            finalDocument.Settings.ConfirmBeforeClosingSessions;
        evidence.FinalConfirmQuitWithOpenSessions =
            finalDocument.ShellPreferences.ConfirmQuitWithOpenSessions;
        evidence.FinalOpenSessionIds = finalDocument.OpenSessions
            .Select(session => session.Id)
            .ToArray();
        if (!evidence.FinalShowCloseButtons ||
            evidence.FinalConfirmBeforeClosingSessions ||
            !evidence.FinalConfirmQuitWithOpenSessions ||
            evidence.FinalOpenSessionIds.Length != 0)
        {
            throw new InvalidOperationException(
                "The final close-button, warning opt-out, or empty session " +
                "state was not persisted.");
        }

        return evidence;
    }

    private static async Task WriteTabCloseWorkspaceAsync(
        string appDirectory,
        string puttyPath,
        int port,
        Guid alphaProfileId,
        Guid betaProfileId,
        Guid alphaSessionId,
        Guid betaSessionId)
    {
        var document = new WorkspaceDocument
        {
            Settings = new WorkspaceSettings
            {
                PuttyPath = puttyPath,
                Theme = "Dark",
                RestoreOpenSessions = true,
                ConfirmBeforeClosingSessions = true,
                CloseTabsOnNormalExit = false,
                CloseTabsOnUnexpectedExit = false,
                TerminalLayout = TerminalLayoutMode.Single,
                WindowWidth = 1240,
                WindowHeight = 780,
                ShowServerTree = false,
            },
            Profiles =
            [
                new ConnectionProfile
                {
                    Id = alphaProfileId,
                    Name = "Close Alpha",
                    Host = "127.0.0.1",
                    Protocol = ConnectionProtocol.Raw,
                    Port = port,
                },
                new ConnectionProfile
                {
                    Id = betaProfileId,
                    Name = "Close Beta",
                    Host = "127.0.0.1",
                    Protocol = ConnectionProtocol.Raw,
                    Port = port,
                },
            ],
            OpenProfileIds = [alphaProfileId, betaProfileId],
            OpenSessions =
            [
                new OpenSessionState
                {
                    Id = alphaSessionId,
                    ProfileId = alphaProfileId,
                    Title = "Close Alpha",
                },
                new OpenSessionState
                {
                    Id = betaSessionId,
                    ProfileId = betaProfileId,
                    Title = "Close Beta",
                },
            ],
            ActiveSessionId = betaSessionId,
            ShellPreferences = new ShellPreferences
            {
                ShowStartPage = false,
                ShowToolbar = false,
                ShowMainMenu = true,
                ShowSessionNavigator = false,
                ShowSidebar = false,
                ShowTabCloseButtons = true,
                ConfirmQuitWithOpenSessions = true,
            },
        };

        await new JsonWorkspaceStore(
                Path.Combine(appDirectory, "nmtputty.json"))
            .SaveAsync(document);
    }

    private static async Task<TabCloseApplicationRunEvidence>
        RunVisibleApplicationAsync(
            IntPtr desktop,
            string appPath,
            string appDirectory,
            IDictionary<int, ProcessIdentity> appIdentities,
            IDictionary<int, ProcessIdentity> puttyIdentities,
            string stage,
            int expectedSessionCount,
            Func<
                Process,
                IntPtr,
                NativeWindowSnapshot[],
                Task> exercise)
    {
        var run = new TabCloseApplicationRunEvidence
        {
            Stage = stage,
        };
        using var app = Process.Start(
            new ProcessStartInfo(appPath, "--portable")
            {
                WorkingDirectory = appDirectory,
                UseShellExecute = false,
            }) ?? throw new InvalidOperationException(
                "Could not start the visible acceptance application.");
        appIdentities[app.Id] = ProcessIdentity.Capture(app);
        run.ApplicationProcessId = app.Id;
        var mainWindow = await WaitForMainWindowAsync(
            desktop,
            app,
            LaunchTimeout);
        run.MainWindowHandle = NativeMethods.FormatHandle(mainWindow);
        run.FoundOnHarnessDesktop =
            NativeMethods.EnumerateDesktopWindows(desktop)
                .Contains(mainWindow);
        if (!run.FoundOnHarnessDesktop)
        {
            throw new InvalidOperationException(
                "The acceptance application did not appear on the harness desktop.");
        }

        var hostedWindows = await WaitForHostedPuttyAsync(
            app,
            mainWindow,
            expectedSessionCount,
            LaunchTimeout);
        run.TerminalProcessIds = hostedWindows
            .Select(window => window.ProcessId)
            .Order()
            .ToArray();
        foreach (var processId in run.TerminalProcessIds)
        {
            using var process = Process.GetProcessById(processId);
            puttyIdentities[processId] = ProcessIdentity.Capture(process);
        }

        await exercise(app, mainWindow, hostedWindows);
        var finalWindows = NativeMethods.FindHostedPuttyWindows(
            mainWindow,
            app.Id);
        var finalIdentities = finalWindows
            .Select(window => puttyIdentities[window.ProcessId])
            .ToArray();
        var finalHandles = finalWindows
            .Select(window => window.Handle)
            .ToArray();
        if (!NativeMethods.PostMessage(
                mainWindow,
                NativeMethods.WmClose,
                IntPtr.Zero,
                IntPtr.Zero))
        {
            throw new Win32Exception(
                Marshal.GetLastWin32Error(),
                "Could not close the acceptance application.");
        }

        run.ApplicationExitedNormally = await WaitForExitAsync(
            app,
            TimeSpan.FromSeconds(30));
        run.ApplicationExitCode = run.ApplicationExitedNormally
            ? app.ExitCode
            : null;
        if (!run.ApplicationExitedNormally || app.ExitCode != 0)
        {
            throw new InvalidOperationException(
                "The acceptance application did not close normally.");
        }

        await WaitForConditionAsync(
            () => finalIdentities.All(identity =>
                !ProcessIdentity.IsAlive(identity)),
            LaunchTimeout,
            "A final acceptance terminal process survived app exit.");
        await WaitForConditionAsync(
            () => finalHandles.All(handle =>
                !NativeMethods.IsWindow(handle)),
            LaunchTimeout,
            "An acceptance terminal HWND survived app exit.");
        run.FinalHostedWindowsInvalidated = finalHandles.Length;
        appIdentities.Remove(app.Id);
        return run;
    }

    private static async Task SetCloseButtonPreferenceAsync(
        IntPtr desktop,
        IntPtr mainWindow,
        string workspacePath,
        bool show,
        TimeSpan timeout)
    {
        var appearanceWindow = await OpenAppearanceDialogAsync(
            desktop,
            NativeMethods.DescribeWindow(mainWindow).ProcessId,
            mainWindow,
            timeout);
        var checkbox = await WaitForAutomationElementByIdAsync(
            appearanceWindow,
            "AppearanceShowTabCloseButtons",
            ControlType.CheckBox,
            timeout);
        if (!checkbox.TryGetCurrentPattern(
                TogglePattern.Pattern,
                out var patternObject) ||
            patternObject is not TogglePattern pattern)
        {
            throw new InvalidOperationException(
                "The close-button preference does not expose Toggle.");
        }

        var desired = show ? ToggleState.On : ToggleState.Off;
        if (pattern.Current.ToggleState != desired)
        {
            pattern.Toggle();
        }

        var save = await WaitForAutomationElementByIdAsync(
            appearanceWindow,
            "AppearanceSaveButton",
            ControlType.Button,
            timeout);
        InvokeAutomationElement(save);
        await WaitForConditionAsync(
            () => !NativeMethods.IsWindow(appearanceWindow),
            timeout,
            "The Appearance dialog did not close after saving close buttons.");
        await WaitForCloseButtonPreferenceAsync(
            workspacePath,
            show,
            timeout);
    }

    private static async Task WaitForCloseButtonPreferenceAsync(
        string workspacePath,
        bool expected,
        TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                var document = await new JsonWorkspaceStore(workspacePath)
                    .LoadAsync();
                if (document.ShellPreferences.ShowTabCloseButtons == expected)
                {
                    return;
                }
            }
            catch (IOException)
            {
                // Retry while the atomic workspace replacement completes.
            }
            catch (JsonException)
            {
                // Retry a transient read during replacement.
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            $"The show-close-buttons preference did not become {expected}.");
    }

    private static async Task<int> WaitForAutomationElementCountByIdAsync(
        IntPtr window,
        string automationId,
        ControlType controlType,
        int expected,
        TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        var observed = -1;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                var root = AutomationElement.FromHandle(window);
                var matches = root.FindAll(
                    TreeScope.Descendants,
                    new AndCondition(
                        new PropertyCondition(
                            AutomationElement.AutomationIdProperty,
                            automationId),
                        new PropertyCondition(
                            AutomationElement.ControlTypeProperty,
                            controlType)));
                observed = matches.Count;
                if (observed == expected)
                {
                    return observed;
                }
            }
            catch (ElementNotAvailableException)
            {
                // Retry after the tab projection recreates automation peers.
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            $"Expected {expected} '{automationId}' elements, found {observed}.");
    }

    private static AutomationElement? FindAutomationElement(
        IntPtr window,
        string name,
        ControlType controlType)
    {
        try
        {
            return AutomationElement.FromHandle(window).FindFirst(
                TreeScope.Descendants,
                new AndCondition(
                    new PropertyCondition(
                        AutomationElement.NameProperty,
                        name),
                    new PropertyCondition(
                        AutomationElement.ControlTypeProperty,
                        controlType)));
        }
        catch (ElementNotAvailableException)
        {
            return null;
        }
    }

    private static async Task<NativeWindowSnapshot>
        WaitForSingleVisibleHostedWindowAsync(
            IntPtr mainWindow,
            int applicationProcessId,
            IReadOnlySet<int> expectedProcessIds,
            TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            var visible = NativeMethods.FindHostedPuttyWindows(
                    mainWindow,
                    applicationProcessId)
                .Where(window =>
                    expectedProcessIds.Contains(window.ProcessId) &&
                    window.Visible)
                .ToArray();
            if (visible.Length == 1)
            {
                return visible[0];
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            "Tab selection did not expose exactly one terminal window.");
    }

    private static async Task InvokeTabCloseButtonAsync(
        AutomationElement tab,
        TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                var close = tab.FindFirst(
                    TreeScope.Descendants,
                    new AndCondition(
                        new PropertyCondition(
                            AutomationElement.AutomationIdProperty,
                            "SessionTabCloseButton"),
                        new PropertyCondition(
                            AutomationElement.ControlTypeProperty,
                            ControlType.Button)));
                if (close is not null && close.Current.IsEnabled)
                {
                    InvokeAutomationElement(close);
                    return;
                }
            }
            catch (ElementNotAvailableException)
            {
                // Retry if the tab peer was rebuilt after the prior prompt.
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            $"The '{tab.Current.Name}' tab did not expose its close button.");
    }

    private static async Task<IntPtr> WaitForOwnedDialogAsync(
        IntPtr desktop,
        int applicationProcessId,
        IntPtr mainWindow,
        string title,
        TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            var dialog = NativeMethods.EnumerateDesktopWindows(desktop)
                .Select(NativeMethods.DescribeWindow)
                .FirstOrDefault(window =>
                    window.ProcessId == applicationProcessId &&
                    window.Handle != mainWindow &&
                    window.Visible &&
                    window.Title == title);
            if (dialog is not null)
            {
                return dialog.Handle;
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            $"The owned '{title}' dialog did not appear.");
    }

    private static async Task InvokeDialogButtonAsync(
        IntPtr dialog,
        string name,
        TimeSpan timeout)
    {
        var button = await WaitForAutomationElementAsync(
            dialog,
            name,
            ControlType.Button,
            timeout,
            element => element.Current.IsEnabled);
        InvokeAutomationElement(button);
    }

    private static async Task CheckDoNotWarnAgainAsync(
        IntPtr dialog,
        TimeSpan timeout)
    {
        var checkbox = await WaitForAutomationElementByIdAsync(
            dialog,
            "ThemedMessageBoxOptionCheckBox",
            ControlType.CheckBox,
            timeout);
        if (!checkbox.TryGetCurrentPattern(
                TogglePattern.Pattern,
                out var patternObject) ||
            patternObject is not TogglePattern pattern)
        {
            throw new InvalidOperationException(
                "The close warning opt-out does not expose Toggle.");
        }

        if (pattern.Current.ToggleState != ToggleState.On)
        {
            pattern.Toggle();
        }
    }

    private static async Task WaitForCloseConfirmationPreferenceAsync(
        string workspacePath,
        bool expected,
        TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                var document = await new JsonWorkspaceStore(workspacePath)
                    .LoadAsync();
                if (document.Settings.ConfirmBeforeClosingSessions == expected &&
                    document.ShellPreferences.ConfirmQuitWithOpenSessions)
                {
                    return;
                }
            }
            catch (IOException)
            {
                // Retry while the atomic workspace replacement completes.
            }
            catch (JsonException)
            {
                // Retry a transient read during replacement.
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            $"The close-confirmation preference did not become {expected}.");
    }

    private static async Task WaitForOpenSessionIdsAsync(
        string workspacePath,
        IReadOnlyList<Guid> expected,
        TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                var document = await new JsonWorkspaceStore(workspacePath)
                    .LoadAsync();
                if (document.OpenSessions
                    .Select(session => session.Id)
                    .SequenceEqual(expected))
                {
                    return;
                }
            }
            catch (IOException)
            {
                // Retry while the atomic workspace replacement completes.
            }
            catch (JsonException)
            {
                // Retry a transient read during replacement.
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            "The closed tab was not removed from durable open-session state.");
    }

    private static IntPtr FindOwnedDialog(
        IntPtr desktop,
        int applicationProcessId,
        IntPtr mainWindow,
        string title) =>
        NativeMethods.EnumerateDesktopWindows(desktop)
            .Select(NativeMethods.DescribeWindow)
            .FirstOrDefault(window =>
                window.ProcessId == applicationProcessId &&
                window.Handle != mainWindow &&
                window.Visible &&
                window.Title == title)
            ?.Handle ?? IntPtr.Zero;

}
