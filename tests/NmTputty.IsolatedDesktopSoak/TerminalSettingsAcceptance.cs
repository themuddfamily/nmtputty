using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Automation;
using Microsoft.Win32;
using NmTputty.Core.Models;
using NmTputty.Core.Services;

namespace NmTputty.IsolatedDesktopSoak;

internal static partial class Program
{
    private static async Task<TerminalSettingsEvidence>
        ExerciseTerminalSettingsAsync(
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
        var sessionName = $"NMTTerminalSettings{Guid.NewGuid():N}";
        TerminalSettingsEvidence? evidence = null;
        try
        {
            CreateDisposablePuttySession(
                sessionName,
                port);
            await WriteTerminalSettingsWorkspaceAsync(
                appDirectory,
                puttyPath,
                port,
                sessionName);
            evidence = await RunOnDesktopStaThreadAsync(
                desktop,
                () => RunTerminalSettingsDiagnosticAsync(
                    desktop,
                    harnessDesktop,
                    desktopName,
                    appPath,
                    appDirectory,
                    sessionName,
                    appIdentities,
                    puttyIdentities));
            return evidence;
        }
        finally
        {
            DeleteDisposablePuttySession(sessionName);
            if (evidence is not null)
            {
                evidence.DisposableSessionRemoved =
                    !PuttySessionExists(sessionName);
            }
        }
    }

    private static async Task<TerminalSettingsEvidence>
        RunTerminalSettingsDiagnosticAsync(
            IntPtr desktop,
            IntPtr harnessDesktop,
            string desktopName,
            string appPath,
            string appDirectory,
            string sessionName,
            IDictionary<int, ProcessIdentity> appIdentities,
            IDictionary<int, ProcessIdentity> puttyIdentities)
    {
        if (NativeMethods.GetThreadDesktop(
                NativeMethods.GetCurrentThreadId()) != desktop)
        {
            throw new InvalidOperationException(
                "The terminal-settings UI Automation worker is not on the " +
                "isolated desktop.");
        }

        var evidence = new TerminalSettingsEvidence
        {
            UsedIsolatedDesktop = true,
            DisposableSessionName = sessionName,
        };
        var launched = NativeMethods.StartOnDesktop(
            appPath,
            appDirectory,
            desktopName);
        using var app = Process.GetProcessById(launched.ProcessId);
        appIdentities[app.Id] = ProcessIdentity.Capture(app);
        evidence.ApplicationProcessId = app.Id;
        var mainWindow = await WaitForMainWindowAsync(
            desktop,
            app,
            LaunchTimeout);
        evidence.MainWindowHandle = NativeMethods.FormatHandle(mainWindow);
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
                "The terminal-settings application escaped its isolated desktop.");
        }

        var hosted = await WaitForHostedPuttyAsync(
            app,
            mainWindow,
            expectedCount: 1,
            LaunchTimeout);
        var terminal = hosted.Single();
        evidence.TerminalProcessId = terminal.ProcessId;
        evidence.TerminalWindowHandle =
            NativeMethods.FormatHandle(terminal.Handle);
        using (var process = Process.GetProcessById(terminal.ProcessId))
        {
            puttyIdentities[process.Id] = ProcessIdentity.Capture(process);
        }

        var settingsButton = await WaitForEnabledAutomationElementByIdAsync(
            mainWindow,
            "TerminalSettingsButton",
            ControlType.Button,
            LaunchTimeout);
        evidence.ActionName = settingsButton.Current.Name;
        evidence.ActionHelpText = settingsButton.Current.HelpText;
        evidence.ActionWasEnabled = settingsButton.Current.IsEnabled;
        if (!evidence.ActionWasEnabled ||
            !string.Equals(
                evidence.ActionName,
                "Change selected terminal settings",
                StringComparison.Ordinal) ||
            !string.Equals(
                evidence.ActionHelpText,
                "Open the selected terminal's native settings dialog.",
                StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "The direct terminal-settings action is not enabled or " +
                "accessible.");
        }

        InvokeAutomationElement(settingsButton);
        var dialog = await WaitForTerminalSettingsDialogAsync(
            desktop,
            terminal.ProcessId,
            terminal.Handle,
            LaunchTimeout);
        evidence.Dialog = NativeWindowEvidence.From(dialog);
        evidence.AutomationElementCount =
            CountBoundedAutomationElements(dialog.Handle);

        await SelectTerminalSettingsCategoryAsync(
            dialog.Handle,
            "Appearance",
            LaunchTimeout);
        evidence.AppearanceAutomationElementCount =
            CountBoundedAutomationElements(dialog.Handle);

        var changeFont = await WaitForAutomationDescendantByIdAsync(
            AutomationElement.FromHandle(dialog.Handle),
            "1051",
            ControlType.Button,
            LaunchTimeout);
        InvokeNativeButton(changeFont);
        var fontDialog = await WaitForSecondaryTerminalDialogAsync(
            desktop,
            terminal.ProcessId,
            terminal.Handle,
            dialog.Handle,
            LaunchTimeout);
        evidence.FontDialog = NativeWindowEvidence.From(fontDialog);
        evidence.FontAutomationElementCount =
            CountBoundedAutomationElements(fontDialog.Handle);

        await SelectNativeComboItemAsync(
            fontDialog.Handle,
            "Consolas",
            "1136",
            controlId: 1136,
            LaunchTimeout);
        await SelectNativeComboItemAsync(
            fontDialog.Handle,
            "12",
            "1138",
            controlId: 1138,
            LaunchTimeout);
        var confirmFont = await WaitForAutomationDescendantByIdAsync(
            AutomationElement.FromHandle(fontDialog.Handle),
            "1",
            ControlType.Button,
            LaunchTimeout);
        InvokeNativeButton(confirmFont);

        await WaitForConditionAsync(
            () => !NativeMethods.IsWindow(fontDialog.Handle),
            LaunchTimeout,
            "PuTTY's font dialog did not accept the selected font.");
        evidence.AppliedFontDescription =
            await WaitForAutomationNameByIdAsync(
                dialog.Handle,
                "1050",
                ControlType.Text,
                value =>
                    value.Contains(
                        "Consolas",
                        StringComparison.OrdinalIgnoreCase) &&
                    value.Contains(
                        "12-point",
                        StringComparison.OrdinalIgnoreCase),
                LaunchTimeout);

        await SelectTerminalSettingsCategoryAsync(
            dialog.Handle,
            "Colours",
            LaunchTimeout);
        await SelectTerminalSettingsListItemAsync(
            dialog.Handle,
            "Default Background",
            LaunchTimeout);
        var colourList = await WaitForAutomationDescendantByIdAsync(
            AutomationElement.FromHandle(dialog.Handle),
            "1055",
            ControlType.List,
            LaunchTimeout);
        NotifyNativeSelectionChanged(
            dialog.Handle,
            colourList,
            controlId: 1055);
        await Task.Delay(TimeSpan.FromMilliseconds(200));
        evidence.InitialBackgroundColour = await ReadColourValuesAsync(
            dialog.Handle,
            LaunchTimeout);
        await SetAutomationValueByIdAsync(
            dialog.Handle,
            "1058",
            "18",
            LaunchTimeout);
        await SetAutomationValueByIdAsync(
            dialog.Handle,
            "1060",
            "24",
            LaunchTimeout);
        await SetAutomationValueByIdAsync(
            dialog.Handle,
            "1062",
            "32",
            LaunchTimeout);
        var modifyColour = await WaitForAutomationDescendantByIdAsync(
            AutomationElement.FromHandle(dialog.Handle),
            "1063",
            ControlType.Button,
            LaunchTimeout);
        InvokeNativeButton(modifyColour);
        var colourDialog = await WaitForSecondaryTerminalDialogAsync(
            desktop,
            terminal.ProcessId,
            terminal.Handle,
            dialog.Handle,
            LaunchTimeout);
        evidence.ColourDialog = NativeWindowEvidence.From(colourDialog);
        evidence.ColourDialogValues =
        [
            await ReadAutomationValueByIdAsync(
                colourDialog.Handle,
                "706",
                LaunchTimeout),
            await ReadAutomationValueByIdAsync(
                colourDialog.Handle,
                "707",
                LaunchTimeout),
            await ReadAutomationValueByIdAsync(
                colourDialog.Handle,
                "708",
                LaunchTimeout),
        ];
        if (!evidence.ColourDialogValues
                .SequenceEqual(["18", "24", "32"]))
        {
            throw new InvalidOperationException(
                "The Windows Colour dialog did not receive PuTTY's requested " +
                "background colour.");
        }

        var confirmColour = await WaitForAutomationDescendantByIdAsync(
            AutomationElement.FromHandle(colourDialog.Handle),
            "1",
            ControlType.Button,
            LaunchTimeout);
        InvokeNativeButton(confirmColour);
        await WaitForConditionAsync(
            () => !NativeMethods.IsWindow(colourDialog.Handle),
            LaunchTimeout,
            "The Windows Colour dialog did not accept the selected colour.");
        evidence.AppliedBackgroundColour = await WaitForColourValuesAsync(
            dialog.Handle,
            ["18", "24", "32"],
            LaunchTimeout);
        evidence.ColourAutomationElementCount =
            CountBoundedAutomationElements(dialog.Handle);

        var apply = await WaitForAutomationDescendantByIdAsync(
            AutomationElement.FromHandle(dialog.Handle),
            "1009",
            ControlType.Button,
            LaunchTimeout);
        InvokeNativeButton(apply);

        await WaitForConditionAsync(
            () => !NativeMethods.IsWindow(dialog.Handle),
            LaunchTimeout,
            "PuTTY did not apply and close the terminal settings dialog.");
        evidence.ApplyClosedDialog = true;
        evidence.DialogClosed = true;

        settingsButton = await WaitForEnabledAutomationElementByIdAsync(
            mainWindow,
            "TerminalSettingsButton",
            ControlType.Button,
            LaunchTimeout);
        InvokeAutomationElement(settingsButton);
        var reopenedDialog = await WaitForTerminalSettingsDialogAsync(
            desktop,
            terminal.ProcessId,
            terminal.Handle,
            LaunchTimeout);
        evidence.ReopenedDialog = NativeWindowEvidence.From(reopenedDialog);
        await SelectTerminalSettingsCategoryAsync(
            reopenedDialog.Handle,
            "Appearance",
            LaunchTimeout);
        evidence.ReopenedFontDescription =
            await WaitForAutomationNameByIdAsync(
                reopenedDialog.Handle,
                "1050",
                ControlType.Text,
                value =>
                    value.Contains(
                        "Consolas",
                        StringComparison.OrdinalIgnoreCase) &&
                    value.Contains(
                        "12-point",
                        StringComparison.OrdinalIgnoreCase),
                LaunchTimeout);
        await SelectTerminalSettingsCategoryAsync(
            reopenedDialog.Handle,
            "Colours",
            LaunchTimeout);
        await SelectTerminalSettingsListItemAsync(
            reopenedDialog.Handle,
            "Default Background",
            LaunchTimeout);
        colourList = await WaitForAutomationDescendantByIdAsync(
            AutomationElement.FromHandle(reopenedDialog.Handle),
            "1055",
            ControlType.List,
            LaunchTimeout);
        NotifyNativeSelectionChanged(
            reopenedDialog.Handle,
            colourList,
            controlId: 1055);
        evidence.ReopenedBackgroundColour =
            await WaitForColourValuesAsync(
                reopenedDialog.Handle,
                ["18", "24", "32"],
                LaunchTimeout);
        evidence.LiveSettingsSurvivedReopen =
            string.Equals(
                evidence.AppliedFontDescription,
                evidence.ReopenedFontDescription,
                StringComparison.Ordinal) &&
            evidence.ReopenedBackgroundColour
                .SequenceEqual(["18", "24", "32"]);
        if (!evidence.LiveSettingsSurvivedReopen)
        {
            throw new InvalidOperationException(
                "The applied PuTTY font or colour did not survive reopening " +
                "terminal settings.");
        }

        await SelectTerminalSettingsCategoryAsync(
            reopenedDialog.Handle,
            "Session",
            LaunchTimeout);
        evidence.SessionNameBeforeSave =
            await ReadAutomationValueByIdAsync(
                reopenedDialog.Handle,
                "1044",
                LaunchTimeout);
        await SetAutomationValueByIdAsync(
            reopenedDialog.Handle,
            "1044",
            sessionName,
            LaunchTimeout);
        var saveSession = await WaitForAutomationDescendantByIdAsync(
            AutomationElement.FromHandle(reopenedDialog.Handle),
            "1047",
            ControlType.Button,
            LaunchTimeout);
        InvokeNativeButton(saveSession);
        var persistedSettings =
            await WaitForPersistedTerminalSettingsAsync(
                sessionName,
                LaunchTimeout);
        evidence.PersistedFont = persistedSettings.Font;
        evidence.PersistedFontHeight = persistedSettings.FontHeight;
        evidence.PersistedBackgroundColour =
            persistedSettings.BackgroundColour;
        evidence.SavedSessionPersisted =
            string.Equals(
                evidence.PersistedFont,
                "Consolas",
                StringComparison.OrdinalIgnoreCase) &&
            evidence.PersistedFontHeight == 12 &&
            string.Equals(
                evidence.PersistedBackgroundColour,
                "18,24,32",
                StringComparison.Ordinal);
        if (!evidence.SavedSessionPersisted)
        {
            throw new InvalidOperationException(
                "PuTTY did not persist the requested font and colour to the " +
                "disposable saved session.");
        }

        if (!NativeMethods.PostMessage(
                reopenedDialog.Handle,
                NativeMethods.WmClose,
                IntPtr.Zero,
                IntPtr.Zero))
        {
            throw new Win32Exception(
                System.Runtime.InteropServices.Marshal.GetLastWin32Error(),
                "Could not close the reopened terminal settings dialog.");
        }

        await WaitForConditionAsync(
            () => !NativeMethods.IsWindow(reopenedDialog.Handle),
            LaunchTimeout,
            "The reopened terminal settings dialog did not close.");

        var finalWindows = NativeMethods.FindHostedPuttyWindows(
            mainWindow,
            app.Id);
        evidence.TerminalProcessAndWindowPreserved =
            finalWindows.Length == 1 &&
            finalWindows[0].ProcessId == terminal.ProcessId &&
            finalWindows[0].Handle == terminal.Handle;
        if (!evidence.TerminalProcessAndWindowPreserved)
        {
            throw new InvalidOperationException(
                "Opening and closing settings replaced the terminal process " +
                "or HWND.");
        }

        var terminalIdentity = puttyIdentities[terminal.ProcessId];
        if (!NativeMethods.PostMessage(
                mainWindow,
                NativeMethods.WmClose,
                IntPtr.Zero,
                IntPtr.Zero))
        {
            throw new Win32Exception(
                System.Runtime.InteropServices.Marshal.GetLastWin32Error(),
                "Could not close the terminal-settings application.");
        }

        evidence.ApplicationExitedNormally = await WaitForExitAsync(
            app,
            TimeSpan.FromSeconds(30));
        evidence.ApplicationExitCode = evidence.ApplicationExitedNormally
            ? app.ExitCode
            : null;
        if (!evidence.ApplicationExitedNormally || app.ExitCode != 0)
        {
            throw new InvalidOperationException(
                "The terminal-settings application did not close normally.");
        }

        await WaitForConditionAsync(
            () => !ProcessIdentity.IsAlive(terminalIdentity),
            LaunchTimeout,
            "The terminal-settings PuTTY process survived application exit.");
        await WaitForConditionAsync(
            () => !NativeMethods.IsWindow(terminal.Handle),
            LaunchTimeout,
            "The terminal-settings PuTTY HWND survived application exit.");
        puttyIdentities.Remove(terminal.ProcessId);
        appIdentities.Remove(app.Id);
        await VerifyTerminalSettingsAfterRestartAsync(
            desktop,
            harnessDesktop,
            desktopName,
            appPath,
            appDirectory,
            evidence,
            appIdentities,
            puttyIdentities);
        return evidence;
    }

    private static async Task VerifyTerminalSettingsAfterRestartAsync(
        IntPtr desktop,
        IntPtr harnessDesktop,
        string desktopName,
        string appPath,
        string appDirectory,
        TerminalSettingsEvidence evidence,
        IDictionary<int, ProcessIdentity> appIdentities,
        IDictionary<int, ProcessIdentity> puttyIdentities)
    {
        var launched = NativeMethods.StartOnDesktop(
            appPath,
            appDirectory,
            desktopName);
        using var app = Process.GetProcessById(launched.ProcessId);
        appIdentities[app.Id] = ProcessIdentity.Capture(app);
        evidence.RestartApplicationProcessId = app.Id;
        var mainWindow = await WaitForMainWindowAsync(
            desktop,
            app,
            LaunchTimeout);
        evidence.RestartMainWindowHandle =
            NativeMethods.FormatHandle(mainWindow);
        if (!NativeMethods.EnumerateDesktopWindows(desktop)
                .Contains(mainWindow) ||
            NativeMethods.EnumerateDesktopWindows(harnessDesktop)
                .Contains(mainWindow))
        {
            throw new InvalidOperationException(
                "The restarted terminal-settings application escaped its " +
                "isolated desktop.");
        }

        var hosted = await WaitForHostedPuttyAsync(
            app,
            mainWindow,
            expectedCount: 1,
            LaunchTimeout);
        var terminal = hosted.Single();
        evidence.RestartTerminalProcessId = terminal.ProcessId;
        evidence.RestartTerminalWindowHandle =
            NativeMethods.FormatHandle(terminal.Handle);
        evidence.FreshTerminalProcessOnRestart =
            terminal.ProcessId != evidence.TerminalProcessId;
        if (!evidence.FreshTerminalProcessOnRestart)
        {
            throw new InvalidOperationException(
                "The fresh application restart reused the prior PuTTY process.");
        }

        ProcessIdentity terminalIdentity;
        using (var process = Process.GetProcessById(terminal.ProcessId))
        {
            terminalIdentity = ProcessIdentity.Capture(process);
            puttyIdentities[process.Id] = terminalIdentity;
        }

        var settingsButton = await WaitForEnabledAutomationElementByIdAsync(
            mainWindow,
            "TerminalSettingsButton",
            ControlType.Button,
            LaunchTimeout);
        InvokeAutomationElement(settingsButton);
        var dialog = await WaitForTerminalSettingsDialogAsync(
            desktop,
            terminal.ProcessId,
            terminal.Handle,
            LaunchTimeout);
        evidence.RestartDialog = NativeWindowEvidence.From(dialog);
        await SelectTerminalSettingsCategoryAsync(
            dialog.Handle,
            "Appearance",
            LaunchTimeout);
        evidence.RestartFontDescription =
            await WaitForAutomationNameByIdAsync(
                dialog.Handle,
                "1050",
                ControlType.Text,
                value =>
                    value.Contains(
                        "Consolas",
                        StringComparison.OrdinalIgnoreCase) &&
                    value.Contains(
                        "12-point",
                        StringComparison.OrdinalIgnoreCase),
                LaunchTimeout);
        await SelectTerminalSettingsCategoryAsync(
            dialog.Handle,
            "Colours",
            LaunchTimeout);
        await SelectTerminalSettingsListItemAsync(
            dialog.Handle,
            "Default Background",
            LaunchTimeout);
        var colourList = await WaitForAutomationDescendantByIdAsync(
            AutomationElement.FromHandle(dialog.Handle),
            "1055",
            ControlType.List,
            LaunchTimeout);
        NotifyNativeSelectionChanged(
            dialog.Handle,
            colourList,
            controlId: 1055);
        evidence.RestartBackgroundColour =
            await WaitForColourValuesAsync(
                dialog.Handle,
                ["18", "24", "32"],
                LaunchTimeout);
        evidence.SettingsSurvivedFreshProcessRestart =
            evidence.RestartBackgroundColour
                .SequenceEqual(["18", "24", "32"]) &&
            evidence.RestartFontDescription.Contains(
                "Consolas",
                StringComparison.OrdinalIgnoreCase) &&
            evidence.RestartFontDescription.Contains(
                "12-point",
                StringComparison.OrdinalIgnoreCase);
        if (!evidence.SettingsSurvivedFreshProcessRestart)
        {
            throw new InvalidOperationException(
                "The saved PuTTY font or colour did not survive a fresh " +
                "application and terminal restart.");
        }

        if (!NativeMethods.PostMessage(
                dialog.Handle,
                NativeMethods.WmClose,
                IntPtr.Zero,
                IntPtr.Zero))
        {
            throw new Win32Exception(
                System.Runtime.InteropServices.Marshal.GetLastWin32Error(),
                "Could not close the restarted terminal settings dialog.");
        }

        await WaitForConditionAsync(
            () => !NativeMethods.IsWindow(dialog.Handle),
            LaunchTimeout,
            "The restarted terminal settings dialog did not close.");
        if (!NativeMethods.PostMessage(
                mainWindow,
                NativeMethods.WmClose,
                IntPtr.Zero,
                IntPtr.Zero))
        {
            throw new Win32Exception(
                System.Runtime.InteropServices.Marshal.GetLastWin32Error(),
                "Could not close the restarted terminal-settings application.");
        }

        evidence.RestartApplicationExitedNormally = await WaitForExitAsync(
            app,
            TimeSpan.FromSeconds(30));
        evidence.RestartApplicationExitCode =
            evidence.RestartApplicationExitedNormally
                ? app.ExitCode
                : null;
        if (!evidence.RestartApplicationExitedNormally ||
            app.ExitCode != 0)
        {
            throw new InvalidOperationException(
                "The restarted terminal-settings application did not close " +
                "normally.");
        }

        await WaitForConditionAsync(
            () => !ProcessIdentity.IsAlive(terminalIdentity),
            LaunchTimeout,
            "The restarted PuTTY process survived application exit.");
        await WaitForConditionAsync(
            () => !NativeMethods.IsWindow(terminal.Handle),
            LaunchTimeout,
            "The restarted PuTTY HWND survived application exit.");
        puttyIdentities.Remove(terminal.ProcessId);
        appIdentities.Remove(app.Id);
    }

    private static async Task<NativeWindowSnapshot>
        WaitForTerminalSettingsDialogAsync(
            IntPtr desktop,
            int terminalProcessId,
            IntPtr terminalWindow,
            TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            var candidates = NativeMethods.EnumerateDesktopWindows(desktop)
                .Select(NativeMethods.DescribeWindow)
                .Where(window =>
                    window.ProcessId == terminalProcessId &&
                    window.Handle != terminalWindow &&
                    window.Visible)
                .ToArray();
            if (candidates.Length == 1)
            {
                return candidates[0];
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            "PuTTY's terminal settings dialog did not appear.");
    }

    private static async Task<NativeWindowSnapshot>
        WaitForSecondaryTerminalDialogAsync(
            IntPtr desktop,
            int terminalProcessId,
            IntPtr terminalWindow,
            IntPtr settingsDialog,
            TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            var candidates = NativeMethods.EnumerateDesktopWindows(desktop)
                .Select(NativeMethods.DescribeWindow)
                .Where(window =>
                    window.ProcessId == terminalProcessId &&
                    window.Handle != terminalWindow &&
                    window.Handle != settingsDialog &&
                    window.Visible)
                .ToArray();
            if (candidates.Length == 1)
            {
                return candidates[0];
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            "PuTTY's secondary terminal-settings dialog did not appear.");
    }

    private static int CountBoundedAutomationElements(IntPtr window)
    {
        var root = AutomationElement.FromHandle(window);
        var elements = root.FindAll(
            TreeScope.Subtree,
            Condition.TrueCondition);
        if (elements.Count is <= 0 or > 512)
        {
            throw new InvalidOperationException(
                $"The terminal settings dialog exposed {elements.Count} " +
                "automation elements outside the accepted bound.");
        }

        return elements.Count;
    }

    private static async Task SelectTerminalSettingsCategoryAsync(
        IntPtr dialog,
        string category,
        TimeSpan timeout)
    {
        var root = AutomationElement.FromHandle(dialog);
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            var item = root.FindFirst(
                TreeScope.Descendants,
                new AndCondition(
                    new PropertyCondition(
                        AutomationElement.NameProperty,
                        category),
                    new PropertyCondition(
                        AutomationElement.ControlTypeProperty,
                        ControlType.TreeItem)));
            if (item is not null)
            {
                SelectAutomationElement(item);
                if (IsAutomationSelectionItemSelected(item))
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(200));
                    return;
                }
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            $"PuTTY's '{category}' settings category was not selected.");
    }

    private static async Task SelectTerminalSettingsListItemAsync(
        IntPtr dialog,
        string itemName,
        TimeSpan timeout)
    {
        var root = AutomationElement.FromHandle(dialog);
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            var item = root.FindFirst(
                TreeScope.Descendants,
                new AndCondition(
                    new PropertyCondition(
                        AutomationElement.NameProperty,
                        itemName),
                    new PropertyCondition(
                        AutomationElement.ControlTypeProperty,
                        ControlType.ListItem)));
            if (item is not null)
            {
                SelectAutomationElement(item);
                if (IsAutomationSelectionItemSelected(item))
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(200));
                    return;
                }
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            $"PuTTY's '{itemName}' settings list item was not selected.");
    }

    private static async Task SelectNativeComboItemAsync(
        IntPtr dialog,
        string itemName,
        string comboAutomationId,
        int controlId,
        TimeSpan timeout)
    {
        var root = AutomationElement.FromHandle(dialog);
        var item = await WaitForAutomationElementAsync(
            dialog,
            itemName,
            ControlType.ListItem,
            timeout);
        SelectAutomationElement(item);
        var combo = await WaitForAutomationDescendantByIdAsync(
            root,
            comboAutomationId,
            ControlType.ComboBox,
            timeout);
        NotifyNativeSelectionChanged(
            dialog,
            combo,
            controlId);
        await WaitForAutomationValueAsync(
            combo,
            itemName,
            timeout);
    }

    private static async Task WaitForAutomationValueAsync(
        AutomationElement element,
        string expected,
        TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (element.TryGetCurrentPattern(
                    ValuePattern.Pattern,
                    out var valueObject) &&
                valueObject is ValuePattern valuePattern &&
                string.Equals(
                    valuePattern.Current.Value,
                    expected,
                    StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            $"The native value remained different from '{expected}'.");
    }

    private static async Task<string> WaitForAutomationNameByIdAsync(
        IntPtr dialog,
        string automationId,
        ControlType controlType,
        Func<string, bool> predicate,
        TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        var observed = string.Empty;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                var element = AutomationElement.FromHandle(dialog).FindFirst(
                    TreeScope.Descendants,
                    new AndCondition(
                        new PropertyCondition(
                            AutomationElement.AutomationIdProperty,
                            automationId),
                        new PropertyCondition(
                            AutomationElement.ControlTypeProperty,
                            controlType)));
                if (element is not null)
                {
                    observed = element.Current.Name;
                    if (predicate(observed))
                    {
                        return observed;
                    }
                }
            }
            catch (ElementNotAvailableException)
            {
                // Retry while PuTTY rebuilds the selected category.
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            $"The native label '{automationId}' remained '{observed}'.");
    }

    private static async Task SetAutomationValueByIdAsync(
        IntPtr dialog,
        string automationId,
        string value,
        TimeSpan timeout)
    {
        var element = await WaitForAutomationDescendantByIdAsync(
            AutomationElement.FromHandle(dialog),
            automationId,
            ControlType.Edit,
            timeout);
        if (!element.TryGetCurrentPattern(
                ValuePattern.Pattern,
                out var valueObject) ||
            valueObject is not ValuePattern valuePattern ||
            valuePattern.Current.IsReadOnly)
        {
            throw new InvalidOperationException(
                $"The native edit '{automationId}' is not writable.");
        }

        RunBoundedAutomationCall(() => valuePattern.SetValue(value));
        await WaitForAutomationValueAsync(
            element,
            value,
            timeout);
    }

    private static async Task<string[]> ReadColourValuesAsync(
        IntPtr dialog,
        TimeSpan timeout)
    {
        var values = new List<string>(3);
        foreach (var automationId in new[] { "1058", "1060", "1062" })
        {
            var element = await WaitForAutomationDescendantByIdAsync(
                AutomationElement.FromHandle(dialog),
                automationId,
                ControlType.Edit,
                timeout);
            if (!element.TryGetCurrentPattern(
                    ValuePattern.Pattern,
                    out var valueObject) ||
                valueObject is not ValuePattern valuePattern)
            {
                throw new InvalidOperationException(
                    $"The native colour edit '{automationId}' has no value.");
            }

            values.Add(valuePattern.Current.Value);
        }

        return values.ToArray();
    }

    private static async Task<string> ReadAutomationValueByIdAsync(
        IntPtr dialog,
        string automationId,
        TimeSpan timeout)
    {
        var element = await WaitForAutomationDescendantByIdAsync(
            AutomationElement.FromHandle(dialog),
            automationId,
            ControlType.Edit,
            timeout);
        if (!element.TryGetCurrentPattern(
                ValuePattern.Pattern,
                out var valueObject) ||
            valueObject is not ValuePattern valuePattern)
        {
            throw new InvalidOperationException(
                $"The native edit '{automationId}' has no value.");
        }

        return valuePattern.Current.Value;
    }

    private static async Task<string[]> WaitForColourValuesAsync(
        IntPtr dialog,
        IReadOnlyList<string> expected,
        TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        string[] observed = [];
        while (DateTime.UtcNow < deadline)
        {
            observed = await ReadColourValuesAsync(
                dialog,
                timeout);
            if (observed.SequenceEqual(
                    expected,
                    StringComparer.Ordinal))
            {
                return observed;
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            $"The native colour remained '{string.Join(",", observed)}' " +
            $"instead of '{string.Join(",", expected)}'.");
    }

    private static async Task<AutomationElement>
        WaitForEnabledAutomationElementByIdAsync(
            IntPtr window,
            string automationId,
            ControlType controlType,
            TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                var element = AutomationElement.FromHandle(window).FindFirst(
                    TreeScope.Descendants,
                    new AndCondition(
                        new PropertyCondition(
                            AutomationElement.AutomationIdProperty,
                            automationId),
                        new PropertyCondition(
                            AutomationElement.ControlTypeProperty,
                            controlType),
                        new PropertyCondition(
                            AutomationElement.IsEnabledProperty,
                            true)));
                if (element is not null)
                {
                    return element;
                }
            }
            catch (ElementNotAvailableException)
            {
                // Retry while the session header is rebuilding.
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            $"The enabled accessible element '{automationId}' did not appear.");
    }

    private static void InvokeNativeButton(AutomationElement element)
    {
        var nativeHandle = new IntPtr(element.Current.NativeWindowHandle);
        if (nativeHandle == IntPtr.Zero ||
            !NativeMethods.IsWindow(nativeHandle))
        {
            throw new InvalidOperationException(
                $"The native button '{element.Current.Name}' has no valid HWND.");
        }

        if (!int.TryParse(
                element.Current.AutomationId,
                System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture,
                out var controlId) ||
            controlId is <= 0 or > ushort.MaxValue)
        {
            throw new InvalidOperationException(
                $"The native button '{element.Current.Name}' has no numeric " +
                "control ID.");
        }

        var parent = NativeMethods.DescribeWindow(nativeHandle).Parent;
        if (parent == IntPtr.Zero ||
            !NativeMethods.IsWindow(parent))
        {
            throw new InvalidOperationException(
                $"The native button '{element.Current.Name}' has no valid parent.");
        }

        const uint windowCommand = 0x0111;
        const int buttonClicked = 0;
        var parameter = new IntPtr(
            (buttonClicked << 16) |
            (controlId & 0xFFFF));
        if (!NativeMethods.PostMessage(
                parent,
                windowCommand,
                parameter,
                nativeHandle))
        {
            throw new Win32Exception(
                System.Runtime.InteropServices.Marshal.GetLastWin32Error(),
                $"Could not invoke the native button '{element.Current.Name}'.");
        }
    }

    private static void NotifyNativeSelectionChanged(
        IntPtr parent,
        AutomationElement control,
        int controlId)
    {
        var nativeHandle = new IntPtr(control.Current.NativeWindowHandle);
        if (nativeHandle == IntPtr.Zero ||
            !NativeMethods.IsWindow(nativeHandle))
        {
            throw new InvalidOperationException(
                $"The native control '{control.Current.Name}' has no valid HWND.");
        }

        const uint windowCommand = 0x0111;
        const int selectionChanged = 1;
        var parameter = new IntPtr(
            (selectionChanged << 16) |
            (controlId & 0xFFFF));
        if (!NativeMethods.PostMessage(
                parent,
                windowCommand,
                parameter,
                nativeHandle))
        {
            throw new Win32Exception(
                System.Runtime.InteropServices.Marshal.GetLastWin32Error(),
                $"Could not notify '{control.Current.Name}' selection.");
        }
    }

    private const string PuttySessionsRegistryPath =
        @"Software\SimonTatham\PuTTY\Sessions";

    private static void CreateDisposablePuttySession(
        string sessionName,
        int port)
    {
        using var sessions = Registry.CurrentUser.CreateSubKey(
            PuttySessionsRegistryPath,
            writable: true)
            ?? throw new InvalidOperationException(
                "Could not open PuTTY's saved-session registry key.");
        using (var existing = sessions.OpenSubKey(sessionName))
        {
            if (existing is not null)
            {
                throw new InvalidOperationException(
                    "The disposable PuTTY session name already exists.");
            }
        }

        using var target = sessions.CreateSubKey(
            sessionName,
            writable: true)
            ?? throw new InvalidOperationException(
                "Could not create the disposable PuTTY saved session.");
        using var defaults = sessions.OpenSubKey(
            "Default%20Settings",
            writable: false);
        if (defaults is not null)
        {
            foreach (var valueName in defaults.GetValueNames())
            {
                var value = defaults.GetValue(
                    valueName,
                    null,
                    RegistryValueOptions.DoNotExpandEnvironmentNames);
                if (value is not null)
                {
                    target.SetValue(
                        valueName,
                        value,
                        defaults.GetValueKind(valueName));
                }
            }
        }

        target.SetValue(
            "HostName",
            "127.0.0.1",
            RegistryValueKind.String);
        target.SetValue(
            "Protocol",
            "raw",
            RegistryValueKind.String);
        target.SetValue(
            "PortNumber",
            port,
            RegistryValueKind.DWord);
        target.SetValue(
            "CloseOnExit",
            2,
            RegistryValueKind.DWord);
    }

    private static void DeleteDisposablePuttySession(string sessionName)
    {
        using var sessions = Registry.CurrentUser.OpenSubKey(
            PuttySessionsRegistryPath,
            writable: true);
        sessions?.DeleteSubKeyTree(
            sessionName,
            throwOnMissingSubKey: false);
    }

    private static bool PuttySessionExists(string sessionName)
    {
        using var sessions = Registry.CurrentUser.OpenSubKey(
            PuttySessionsRegistryPath,
            writable: false);
        using var session = sessions?.OpenSubKey(
            sessionName,
            writable: false);
        return session is not null;
    }

    private static async Task<PersistedTerminalSettings>
        WaitForPersistedTerminalSettingsAsync(
            string sessionName,
            TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        PersistedTerminalSettings observed = new();
        while (DateTime.UtcNow < deadline)
        {
            using var session = Registry.CurrentUser.OpenSubKey(
                $@"{PuttySessionsRegistryPath}\{sessionName}",
                writable: false);
            if (session is not null)
            {
                observed = new PersistedTerminalSettings(
                    Convert.ToString(
                        session.GetValue("Font"),
                        System.Globalization.CultureInfo.InvariantCulture)
                    ?? string.Empty,
                    Convert.ToInt32(
                        session.GetValue("FontHeight", 0),
                        System.Globalization.CultureInfo.InvariantCulture),
                    Convert.ToString(
                        session.GetValue("Colour2"),
                        System.Globalization.CultureInfo.InvariantCulture)
                    ?? string.Empty);
                if (string.Equals(
                        observed.Font,
                        "Consolas",
                        StringComparison.OrdinalIgnoreCase) &&
                    observed.FontHeight == 12 &&
                    string.Equals(
                        observed.BackgroundColour,
                        "18,24,32",
                        StringComparison.Ordinal))
                {
                    return observed;
                }
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            $"The disposable PuTTY session retained font '{observed.Font}', " +
            $"height {observed.FontHeight}, and colour " +
            $"'{observed.BackgroundColour}'.");
    }

    private static async Task WriteTerminalSettingsWorkspaceAsync(
        string appDirectory,
        string puttyPath,
        int port,
        string sessionName)
    {
        var profileId = Guid.NewGuid();
        var sessionId = Guid.NewGuid();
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
                ShowServerTree = false,
            },
            Profiles =
            [
                new ConnectionProfile
                {
                    Id = profileId,
                    Name = "Terminal settings acceptance",
                    Host = "127.0.0.1",
                    Protocol = ConnectionProtocol.Raw,
                    Port = port,
                    PuttySessionName = sessionName,
                },
            ],
            OpenProfileIds = [profileId],
            OpenSessions =
            [
                new OpenSessionState
                {
                    Id = sessionId,
                    ProfileId = profileId,
                    Title = "Terminal settings acceptance",
                },
            ],
            ActiveSessionId = sessionId,
            ShellPreferences = new ShellPreferences
            {
                ShowStartPage = false,
                ShowToolbar = false,
                ShowMainMenu = true,
                ShowSessionNavigator = false,
                ShowSidebar = false,
                ConfirmQuitWithOpenSessions = false,
            },
        };
        await new JsonWorkspaceStore(
                Path.Combine(appDirectory, "nmtputty.json"))
            .SaveAsync(document);
    }

    private sealed record PersistedTerminalSettings(
        string Font = "",
        int FontHeight = 0,
        string BackgroundColour = "");
}

internal sealed class TerminalSettingsEvidence
{
    public string DisposableSessionName { get; set; } = string.Empty;

    public bool DisposableSessionRemoved { get; set; }

    public bool UsedIsolatedDesktop { get; set; }

    public int ApplicationProcessId { get; set; }

    public string MainWindowHandle { get; set; } = string.Empty;

    public bool FoundOnIsolatedDesktop { get; set; }

    public bool FoundOnHarnessDesktop { get; set; }

    public int TerminalProcessId { get; set; }

    public string TerminalWindowHandle { get; set; } = string.Empty;

    public string ActionName { get; set; } = string.Empty;

    public string ActionHelpText { get; set; } = string.Empty;

    public bool ActionWasEnabled { get; set; }

    public NativeWindowEvidence Dialog { get; set; } = new();

    public int AutomationElementCount { get; set; }

    public int AppearanceAutomationElementCount { get; set; }

    public NativeWindowEvidence FontDialog { get; set; } = new();

    public int FontAutomationElementCount { get; set; }

    public string AppliedFontDescription { get; set; } = string.Empty;

    public string[] InitialBackgroundColour { get; set; } = [];

    public string[] AppliedBackgroundColour { get; set; } = [];

    public NativeWindowEvidence ColourDialog { get; set; } = new();

    public string[] ColourDialogValues { get; set; } = [];

    public int ColourAutomationElementCount { get; set; }

    public bool DialogClosed { get; set; }

    public bool ApplyClosedDialog { get; set; }

    public NativeWindowEvidence ReopenedDialog { get; set; } = new();

    public string ReopenedFontDescription { get; set; } = string.Empty;

    public string[] ReopenedBackgroundColour { get; set; } = [];

    public bool LiveSettingsSurvivedReopen { get; set; }

    public string SessionNameBeforeSave { get; set; } = string.Empty;

    public string PersistedFont { get; set; } = string.Empty;

    public int PersistedFontHeight { get; set; }

    public string PersistedBackgroundColour { get; set; } = string.Empty;

    public bool SavedSessionPersisted { get; set; }

    public bool TerminalProcessAndWindowPreserved { get; set; }

    public bool ApplicationExitedNormally { get; set; }

    public int? ApplicationExitCode { get; set; }

    public int RestartApplicationProcessId { get; set; }

    public string RestartMainWindowHandle { get; set; } = string.Empty;

    public int RestartTerminalProcessId { get; set; }

    public string RestartTerminalWindowHandle { get; set; } = string.Empty;

    public bool FreshTerminalProcessOnRestart { get; set; }

    public NativeWindowEvidence RestartDialog { get; set; } = new();

    public string RestartFontDescription { get; set; } = string.Empty;

    public string[] RestartBackgroundColour { get; set; } = [];

    public bool SettingsSurvivedFreshProcessRestart { get; set; }

    public bool RestartApplicationExitedNormally { get; set; }

    public int? RestartApplicationExitCode { get; set; }
}
