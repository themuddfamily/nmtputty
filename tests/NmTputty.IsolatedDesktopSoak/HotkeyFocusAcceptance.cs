using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows.Automation;
using System.Windows.Threading;
using NmTputty.Core.Models;
using NmTputty.Core.Services;

namespace NmTputty.IsolatedDesktopSoak;

internal static partial class Program
{
    private const string InitialFocusBinding = "Ctrl+F12";
    private const string UpdatedFocusBinding = "Ctrl+F11";

    private static async Task<HotkeyFocusEvidence>
        ExerciseHotkeyFocusAsync(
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
        var profileIds = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var sessionIds = new[] { Guid.NewGuid(), Guid.NewGuid() };
        await WriteHotkeyFocusWorkspaceAsync(
            appDirectory,
            puttyPath,
            port,
            profileIds,
            sessionIds);

        var evidence = new HotkeyFocusEvidence
        {
            InitialBinding = InitialFocusBinding,
            UpdatedBinding = UpdatedFocusBinding,
            UsedIsolatedDesktop = true,
        };
        var initialRun = await RunOnDesktopStaThreadAsync(
            desktop,
            () => RunHotkeyFocusApplicationAsync(
                desktop,
                harnessDesktop,
                desktopName,
                appPath,
                appDirectory,
                appIdentities,
                puttyIdentities,
                "configure-and-focus",
                configureBinding: true));
        evidence.Runs.Add(initialRun);
        evidence.PersistedBinding = await WaitForHotkeyBindingAsync(
            Path.Combine(appDirectory, "nmtputty.json"),
            UpdatedFocusBinding,
            LaunchTimeout);

        var restartRun = await RunOnDesktopStaThreadAsync(
            desktop,
            () => RunHotkeyFocusApplicationAsync(
                desktop,
                harnessDesktop,
                desktopName,
                appPath,
                appDirectory,
                appIdentities,
                puttyIdentities,
                "restart-and-focus",
                configureBinding: false));
        evidence.Runs.Add(restartRun);
        evidence.FreshTerminalProcessesOnRestart = !initialRun
            .TerminalProcessIds
            .Intersect(restartRun.TerminalProcessIds)
            .Any();
        if (!evidence.FreshTerminalProcessesOnRestart)
        {
            throw new InvalidOperationException(
                "The hotkey-focus restart reused a PuTTY process.");
        }

        evidence.OwnedTerminalLaunchStayedHidden = evidence.Runs.All(run =>
            run.OwnedTerminalStayedHiddenUntilEmbedded);
        evidence.ChangedOnlyIsolatedDesktopFocus =
            evidence.Runs.All(run =>
                run.NativeTerminalClickRestoredFocus &&
                run.SearchLostFocusAfterTerminalClick &&
                run.SelectedTabRestoredFocus &&
                run.SelectedTerminalReceivedFocus &&
                run.ProcessIdsPreserved &&
                run.WindowHandlesPreserved);
        return evidence;
    }

    private static async Task<HotkeyFocusRunEvidence>
        RunHotkeyFocusApplicationAsync(
            IntPtr desktop,
            IntPtr harnessDesktop,
            string desktopName,
            string appPath,
            string appDirectory,
            IDictionary<int, ProcessIdentity> appIdentities,
            IDictionary<int, ProcessIdentity> puttyIdentities,
            string stage,
            bool configureBinding)
    {
        if (NativeMethods.GetThreadDesktop(
                NativeMethods.GetCurrentThreadId()) != desktop)
        {
            throw new InvalidOperationException(
                "The UI Automation worker is not assigned to the isolated desktop.");
        }

        var run = new HotkeyFocusRunEvidence
        {
            Stage = stage,
        };
        var launched = NativeMethods.StartOnDesktop(
            appPath,
            appDirectory,
            desktopName);
        using var startupMonitorCancellation =
            new CancellationTokenSource(LaunchTimeout);
        var startupMonitor = MonitorVisibleTopLevelPuttyAsync(
            desktop,
            startupMonitorCancellation.Token);
        using var app = Process.GetProcessById(launched.ProcessId);
        appIdentities[app.Id] = ProcessIdentity.Capture(app);
        run.ApplicationProcessId = app.Id;
        var mainWindow = await WaitForMainWindowAsync(
            desktop,
            app,
            LaunchTimeout);
        run.MainWindowHandle = NativeMethods.FormatHandle(mainWindow);
        if (!NativeMethods.EnumerateDesktopWindows(desktop)
                .Contains(mainWindow) ||
            NativeMethods.EnumerateDesktopWindows(harnessDesktop)
                .Contains(mainWindow))
        {
            throw new InvalidOperationException(
                "The hotkey-focus application escaped its isolated desktop.");
        }

        var hostedWindows = await WaitForHostedPuttyAsync(
            app,
            mainWindow,
            expectedCount: 2,
            LaunchTimeout,
            windows => windows.Count(window => window.Visible) == 1);
        startupMonitorCancellation.Cancel();
        var visibleTopLevelPutty = await startupMonitor;
        run.OwnedTerminalStayedHiddenUntilEmbedded =
            visibleTopLevelPutty is null;
        run.VisibleTopLevelTerminalBeforeEmbedding = visibleTopLevelPutty is null
            ? string.Empty
            : NativeMethods.FormatHandle(visibleTopLevelPutty.Handle);
        if (visibleTopLevelPutty is not null)
        {
            throw new InvalidOperationException(
                "An owned PuTTY top-level window became visible before NMT " +
                "embedded it.");
        }

        var selectedTerminal = hostedWindows.Single(window => window.Visible);
        run.TerminalProcessIds = hostedWindows
            .Select(window => window.ProcessId)
            .Order()
            .ToArray();
        run.TerminalWindowHandles = hostedWindows
            .Select(window => NativeMethods.FormatHandle(window.Handle))
            .Order(StringComparer.Ordinal)
            .ToArray();
        run.SelectedTerminalHandle =
            NativeMethods.FormatHandle(selectedTerminal.Handle);
        foreach (var processId in run.TerminalProcessIds)
        {
            using var process = Process.GetProcessById(processId);
            puttyIdentities[processId] = ProcessIdentity.Capture(process);
        }

        var observedBinding = await OpenAndReadHotkeyBindingAsync(
            desktop,
            app.Id,
            mainWindow,
            configureBinding
                ? InitialFocusBinding
                : UpdatedFocusBinding,
            configureBinding ? UpdatedFocusBinding : null,
            LaunchTimeout);
        if (!string.Equals(
                observedBinding,
                configureBinding
                    ? InitialFocusBinding
                    : UpdatedFocusBinding,
                StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"The hotkey editor exposed '{observedBinding}' instead of " +
                "the persisted focus binding.");
        }

        var search = await WaitForAutomationElementByIdAsync(
            mainWindow,
            "ServerSearchTextBox",
            ControlType.Edit,
            LaunchTimeout);
        search.SetFocus();
        await WaitForConditionAsync(
            () => NativeMethods
                    .DescribeGuiThreadFocus(mainWindow)
                    .FocusWindow == mainWindow &&
                search.Current.HasKeyboardFocus,
            LaunchTimeout,
            "The search box did not own both native and WPF keyboard focus " +
            "before the terminal-click regression.");
        if (selectedTerminal.Parent == IntPtr.Zero ||
            NativeMethods.SendMessageTimeout(
                selectedTerminal.Parent,
                NativeMethods.WmParentNotify,
                new IntPtr(NativeMethods.WmLeftButtonDown),
                IntPtr.Zero,
                NativeMethods.SmtoAbortIfHung,
                5_000,
                out _) == IntPtr.Zero)
        {
            throw new Win32Exception(
                System.Runtime.InteropServices.Marshal.GetLastWin32Error(),
                "Could not deliver the native terminal child-click " +
                "notification.");
        }

        await WaitForConditionAsync(
            () => HasSharedTerminalFocus(
                    mainWindow,
                    selectedTerminal.Handle) &&
                !search.Current.HasKeyboardFocus,
            LaunchTimeout,
            "Clicking the embedded terminal did not remove WPF focus from " +
            "the server search box and transfer keyboard input to PuTTY.");
        var shellFocusAfterNativeClick =
            NativeMethods.DescribeGuiThreadFocus(mainWindow);
        run.ShellFocusAfterNativeTerminalClick = NativeMethods.FormatHandle(
            shellFocusAfterNativeClick.FocusWindow);
        run.NativeTerminalClickRestoredFocus =
            shellFocusAfterNativeClick.FocusWindow == selectedTerminal.Handle;
        run.SearchLostFocusAfterTerminalClick =
            !search.Current.HasKeyboardFocus;

        search.SetFocus();
        await WaitForConditionAsync(
            () => NativeMethods
                .DescribeGuiThreadFocus(mainWindow)
                .FocusWindow == mainWindow,
            LaunchTimeout,
            "The WPF shell did not receive keyboard focus before the command.");
        NativeMethods.ClearKeyboardFocus(selectedTerminal.Handle);
        await WaitForConditionAsync(
            () => NativeMethods
                .DescribeGuiThreadFocus(selectedTerminal.Handle)
                .FocusWindow != selectedTerminal.Handle,
            LaunchTimeout,
            "The isolated PuTTY focus state could not be cleared for the tab test.");
        var focusBeforeTab = NativeMethods.DescribeGuiThreadFocus(
            selectedTerminal.Handle);
        run.FocusBeforeSelectedTab =
            NativeMethods.FormatHandle(focusBeforeTab.FocusWindow);

        var sessionTabs = await WaitForAutomationElementByIdAsync(
            mainWindow,
            "SessionTabList",
            ControlType.List,
            LaunchTimeout);
        var tabItems = sessionTabs.FindAll(
            TreeScope.Descendants,
            new PropertyCondition(
                AutomationElement.ControlTypeProperty,
                ControlType.ListItem));
        var selectedTab = tabItems
            .Cast<AutomationElement>()
            .Single(item =>
                item.TryGetCurrentPattern(
                    SelectionItemPattern.Pattern,
                    out var selectionPattern) &&
                selectionPattern is SelectionItemPattern selection &&
                selection.Current.IsSelected);
        run.SelectedTabName = selectedTab.Current.Name;
        selectedTab.SetFocus();
        await WaitForConditionAsync(
            () => HasSharedTerminalFocus(
                mainWindow,
                selectedTerminal.Handle),
            LaunchTimeout,
            "Focusing the already-selected session tab did not return " +
            "the shell's keyboard input queue to its embedded PuTTY HWND.");
        var shellFocusAfterTab = NativeMethods.DescribeGuiThreadFocus(
            mainWindow);
        var focusAfterTab = NativeMethods.DescribeGuiThreadFocus(
            selectedTerminal.Handle);
        run.ShellFocusAfterSelectedTab =
            NativeMethods.FormatHandle(shellFocusAfterTab.FocusWindow);
        run.FocusAfterSelectedTab =
            NativeMethods.FormatHandle(focusAfterTab.FocusWindow);
        run.SelectedTabRestoredFocus =
            shellFocusAfterTab.FocusWindow == selectedTerminal.Handle &&
            focusAfterTab.FocusWindow == selectedTerminal.Handle;

        search.SetFocus();
        await WaitForConditionAsync(
            () => NativeMethods
                .DescribeGuiThreadFocus(mainWindow)
                .FocusWindow == mainWindow,
            LaunchTimeout,
            "The WPF shell did not receive keyboard focus before the " +
            "explicit focus command.");
        NativeMethods.ClearKeyboardFocus(selectedTerminal.Handle);
        await WaitForConditionAsync(
            () => NativeMethods
                .DescribeGuiThreadFocus(selectedTerminal.Handle)
                .FocusWindow != selectedTerminal.Handle,
            LaunchTimeout,
            "The isolated PuTTY focus state could not be cleared for the " +
            "explicit command test.");
        var focusBefore = NativeMethods.DescribeGuiThreadFocus(
            selectedTerminal.Handle);
        run.FocusBeforeCommand =
            NativeMethods.FormatHandle(focusBefore.FocusWindow);

        var focusButton = await WaitForAutomationElementByIdAsync(
            mainWindow,
            "FocusTerminalAccessButton",
            ControlType.Button,
            LaunchTimeout);
        if (!string.Equals(
                focusButton.Current.HelpText,
                "Toggle keyboard focus between the application and selected connected terminal.",
                StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "The Focus terminal action lacks its accessible help text.");
        }

        InvokeAutomationElement(focusButton);
        await WaitForConditionAsync(
            () => HasSharedTerminalFocus(
                mainWindow,
                selectedTerminal.Handle),
            LaunchTimeout,
            "The selected embedded PuTTY HWND did not receive the shell's " +
            "keyboard input queue.");
        var shellFocusAfter = NativeMethods.DescribeGuiThreadFocus(mainWindow);
        var focusAfter = NativeMethods.DescribeGuiThreadFocus(
            selectedTerminal.Handle);
        run.ShellFocusAfterCommand =
            NativeMethods.FormatHandle(shellFocusAfter.FocusWindow);
        run.FocusAfterCommand =
            NativeMethods.FormatHandle(focusAfter.FocusWindow);
        run.SelectedTerminalReceivedFocus =
            shellFocusAfter.FocusWindow == selectedTerminal.Handle &&
            focusAfter.FocusWindow == selectedTerminal.Handle;

        InvokeAutomationElement(focusButton);
        try
        {
            await WaitForConditionAsync(() => NativeMethods.DescribeGuiThreadFocus(mainWindow).FocusWindow == mainWindow && search.Current.HasKeyboardFocus,
                LaunchTimeout, "The focus toggle did not restore the remembered server search control.");
        }
        catch (TimeoutException exception)
        {
            var focused = AutomationElement.FromHandle(mainWindow).FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.HasKeyboardFocusProperty, true));
            var nativeFocus = NativeMethods.DescribeGuiThreadFocus(mainWindow);
            throw new InvalidOperationException($"Focus toggle restoration failed: shell {NativeMethods.FormatHandle(mainWindow)}, terminal {NativeMethods.FormatHandle(selectedTerminal.Handle)}, active {NativeMethods.FormatHandle(nativeFocus.ActiveWindow)}, native focus {NativeMethods.FormatHandle(nativeFocus.FocusWindow)}, WPF focus '{focused?.Current.Name}', search focused {search.Current.HasKeyboardFocus}.", exception);
        }
        run.FocusToggleRestoredApplication = true;
        InvokeAutomationElement(focusButton);
        await WaitForConditionAsync(() => HasSharedTerminalFocus(mainWindow, selectedTerminal.Handle), LaunchTimeout,
            "The focus toggle did not return to the selected native terminal.");
        run.FocusToggleReturnedTerminal = true;

        var finalWindows = NativeMethods.FindHostedPuttyWindows(
            mainWindow,
            app.Id);
        run.ProcessIdsPreserved = finalWindows
            .Select(window => window.ProcessId)
            .ToHashSet()
            .SetEquals(run.TerminalProcessIds);
        run.WindowHandlesPreserved = finalWindows
            .Select(window => NativeMethods.FormatHandle(window.Handle))
            .ToHashSet(StringComparer.Ordinal)
            .SetEquals(run.TerminalWindowHandles);
        if (!run.ProcessIdsPreserved || !run.WindowHandlesPreserved)
        {
            throw new InvalidOperationException(
                "Configuring or focusing a hotkey replaced a PuTTY process or HWND.");
        }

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
                System.Runtime.InteropServices.Marshal.GetLastWin32Error(),
                "Could not close the hotkey-focus application.");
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
                "The hotkey-focus application did not close normally.");
        }

        await WaitForConditionAsync(
            () => finalIdentities.All(identity =>
                !ProcessIdentity.IsAlive(identity)),
            LaunchTimeout,
            "A hotkey-focus PuTTY process survived application exit.");
        await WaitForConditionAsync(
            () => finalHandles.All(handle =>
                !NativeMethods.IsWindow(handle)),
            LaunchTimeout,
            "A hotkey-focus PuTTY HWND survived application exit.");
        run.FinalHostedWindowsInvalidated = finalHandles.Length;
        appIdentities.Remove(app.Id);
        return run;
    }

    private static bool HasSharedTerminalFocus(
        IntPtr mainWindow,
        IntPtr terminalWindow)
    {
        var shell = NativeMethods.DescribeGuiThreadFocus(mainWindow);
        var terminal = NativeMethods.DescribeGuiThreadFocus(terminalWindow);
        return shell.FocusWindow == terminalWindow &&
            terminal.FocusWindow == terminalWindow &&
            terminal.ActiveWindow == terminalWindow;
    }

    private static Task<NativeWindowSnapshot?>
        MonitorVisibleTopLevelPuttyAsync(
            IntPtr desktop,
            CancellationToken cancellationToken) =>
        Task.Run(
            async () =>
            {
                try
                {
                    while (true)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var visibleTopLevelPutty = NativeMethods
                            .EnumerateDesktopWindows(desktop)
                            .Select(NativeMethods.DescribeWindow)
                            .FirstOrDefault(window =>
                                window.Visible &&
                                window.ClassName.Equals(
                                    "PuTTY",
                                    StringComparison.OrdinalIgnoreCase));
                        if (visibleTopLevelPutty is not null)
                        {
                            return visibleTopLevelPutty;
                        }

                        await Task.Delay(1, cancellationToken);
                    }
                }
                catch (OperationCanceledException)
                {
                    return null;
                }
            },
            CancellationToken.None);

    private static async Task<string> OpenAndReadHotkeyBindingAsync(
        IntPtr desktop,
        int applicationProcessId,
        IntPtr mainWindow,
        string expectedBinding,
        string? replacementBinding,
        TimeSpan timeout)
    {
        var hotkeysButton = await WaitForAutomationElementByIdAsync(
            mainWindow,
            "HotkeysAccessButton",
            ControlType.Button,
            timeout);
        InvokeAutomationElement(hotkeysButton);
        var dialog = await WaitForOwnedDialogAsync(
            desktop,
            applicationProcessId,
            mainWindow,
            "Settings",
            timeout);
        var editor = await WaitForAutomationElementByIdAsync(
            dialog,
            "HotkeyEditorFocusTerminal",
            ControlType.Edit,
            timeout);
        if (!editor.TryGetCurrentPattern(
                ValuePattern.Pattern,
                out var valuePatternObject) ||
            valuePatternObject is not ValuePattern valuePattern)
        {
            throw new InvalidOperationException(
                "The terminal-focus binding editor does not expose Value.");
        }

        var observed = valuePattern.Current.Value;
        if (!string.Equals(
                observed,
                expectedBinding,
                StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"The hotkey editor exposed '{observed}'; expected " +
                $"'{expectedBinding}'.");
        }

        if (replacementBinding is not null)
        {
            valuePattern.SetValue(replacementBinding);
            var save = await WaitForAutomationElementByIdAsync(
                dialog,
                "SettingsSaveButton",
                ControlType.Button,
                timeout);
            InvokeAutomationElement(save);
        }
        else
        {
            var cancel = await WaitForAutomationElementByIdAsync(
                dialog,
                "SettingsCancelButton",
                ControlType.Button,
                timeout);
            InvokeAutomationElement(cancel);
        }

        await WaitForConditionAsync(
            () => !NativeMethods.IsWindow(dialog),
            timeout,
            "The Hotkeys dialog did not close.");
        return observed;
    }

    private static async Task<AutomationElement>
        WaitForAutomationDescendantByIdAsync(
            AutomationElement root,
            string automationId,
            ControlType controlType,
            TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                var element = root.FindFirst(
                    TreeScope.Subtree,
                    new AndCondition(
                        new PropertyCondition(
                            AutomationElement.AutomationIdProperty,
                            automationId),
                        new PropertyCondition(
                            AutomationElement.ControlTypeProperty,
                            controlType)));
                if (element is not null)
                {
                    return element;
                }
            }
            catch (ElementNotAvailableException)
            {
                // Retry while WPF creates the popup automation subtree.
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            $"The accessible descendant '{automationId}' did not appear.");
    }

    private static async Task<string> WaitForHotkeyBindingAsync(
        string workspacePath,
        string expectedBinding,
        TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        var observed = string.Empty;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                var document = await new JsonWorkspaceStore(workspacePath)
                    .LoadAsync();
                observed = document.Settings.Hotkeys.GetValueOrDefault(
                    HotkeyAction.FocusTerminal,
                    string.Empty);
                if (string.Equals(
                        observed,
                        expectedBinding,
                        StringComparison.Ordinal))
                {
                    return observed;
                }
            }
            catch (IOException)
            {
                // Retry during the atomic workspace replacement.
            }
            catch (JsonException)
            {
                // Retry a transient read while persistence settles.
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            $"The terminal-focus binding remained '{observed}' instead of " +
            $"'{expectedBinding}'.");
    }

    private static async Task WriteHotkeyFocusWorkspaceAsync(
        string appDirectory,
        string puttyPath,
        int port,
        IReadOnlyList<Guid> profileIds,
        IReadOnlyList<Guid> sessionIds)
    {
        var hotkeys = HotkeyDefaults.Create();
        hotkeys[HotkeyAction.FocusTerminal] = InitialFocusBinding;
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
                TerminalLayout = TerminalLayoutMode.Single,
                WindowWidth = 1240,
                WindowHeight = 780,
                ShowServerTree = true,
                Hotkeys = hotkeys,
            },
            Profiles =
            [
                new ConnectionProfile
                {
                    Id = profileIds[0],
                    Name = "Focus Alpha",
                    Host = "127.0.0.1",
                    Protocol = ConnectionProtocol.Raw,
                    Port = port,
                },
                new ConnectionProfile
                {
                    Id = profileIds[1],
                    Name = "Focus Beta",
                    Host = "127.0.0.1",
                    Protocol = ConnectionProtocol.Raw,
                    Port = port,
                },
            ],
            OpenProfileIds = [profileIds[0], profileIds[1]],
            OpenSessions =
            [
                new OpenSessionState
                {
                    Id = sessionIds[0],
                    ProfileId = profileIds[0],
                    Title = "Focus Alpha",
                },
                new OpenSessionState
                {
                    Id = sessionIds[1],
                    ProfileId = profileIds[1],
                    Title = "Focus Beta",
                },
            ],
            ActiveSessionId = sessionIds[1],
            ShellPreferences = new ShellPreferences
            {
                ShowStartPage = false,
                ShowToolbar = false,
                ShowMainMenu = true,
                ShowSessionNavigator = false,
                ShowSidebar = true,
                SidebarPlacement = SidebarPlacement.Left,
                ConfirmQuitWithOpenSessions = false,
            },
        };
        await new JsonWorkspaceStore(
                Path.Combine(appDirectory, "nmtputty.json"))
            .SaveAsync(document);
    }

    // The existing helper name is retained for the other acceptance cases.
    // UIA runs on an MTA without a WPF dispatcher window of its own.
    private static async Task<T> RunOnDesktopStaThreadAsync<T>(
        IntPtr desktop,
        Func<Task<T>> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                if (!NativeMethods.SetThreadDesktop(desktop))
                    throw new Win32Exception(System.Runtime.InteropServices.Marshal.GetLastWin32Error(),
                        "Could not assign the UI Automation worker to the isolated desktop.");
                T? result = default;
                Exception? failure = null;
                using (var context = new AutomationWorkerContext())
                {
                    SynchronizationContext.SetSynchronizationContext(context);
                    context.Post(async _ =>
                    {
                        try { result = await action(); }
                        catch (Exception exception) { failure = exception; }
                        finally { context.Complete(); }
                    }, null);
                    context.Run();
                    SynchronizationContext.SetSynchronizationContext(null);
                }

                if (failure is not null)
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
                completion.TrySetResult(result!);
            }
            catch (Exception exception) { completion.TrySetException(exception); }
        })
        { IsBackground = true, Name = $"NMT PuTTY isolated UIA {Guid.NewGuid():N}" };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
        try { return await completion.Task; }
        finally
        {
            if (!thread.Join(TimeSpan.FromSeconds(10)))
                throw new TimeoutException("The isolated UI Automation worker did not stop.");
        }
    }

    private sealed class AutomationWorkerContext : SynchronizationContext, IDisposable
    {
        private readonly System.Collections.Concurrent.BlockingCollection<Action> _work = new();
        private readonly int _threadId = Environment.CurrentManagedThreadId;
        public override SynchronizationContext CreateCopy() => this;
        public override void Post(SendOrPostCallback callback, object? state) => _work.Add(() => callback(state));
        public override void Send(SendOrPostCallback callback, object? state)
        {
            if (Environment.CurrentManagedThreadId == _threadId) { callback(state); return; }
            using var finished = new ManualResetEventSlim();
            Exception? failure = null;
            Post(_ =>
            {
                try { callback(state); }
                catch (Exception exception) { failure = exception; }
                finally { finished.Set(); }
            }, null);
            finished.Wait();
            if (failure is not null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }
        public void Run() { foreach (var action in _work.GetConsumingEnumerable()) action(); }
        public void Complete() => _work.CompleteAdding();
        public void Dispose() => _work.Dispose();
    }
}
