using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows.Automation;
using Microsoft.Win32;
using NmTputty.Core.Models;
using NmTputty.Core.Services;

namespace NmTputty.IsolatedDesktopSoak;

internal static partial class Program
{
    private const string AutomationAlphaTitle = "Automation Alpha";
    private const string AutomationBetaTitle = "Automation Beta";
    private const string TargetedScript =
        "TARGET-ALPHA\r\n_SLEEP:25\r\n_KEY:Tab\r\n";
    private const string BroadcastScript =
        "BROADCAST-BOTH\r\n_SLEEP:25\r\n_KEY:Escape\r\nUNFINISHED";

    private static readonly string[] DirectKeyNames =
    [
        "Enter",
        "Escape",
        "Tab",
        "Backspace",
        "Delete",
        "Insert",
        "Up",
        "Down",
        "Left",
        "Right",
        "Home",
        "End",
        "PageUp",
        "PageDown",
        "F1",
        "F2",
        "F3",
        "F4",
        "F5",
        "F6",
        "F7",
        "F8",
        "F9",
        "F10",
        "F11",
        "F12",
    ];

    private static async Task<AutomationDeliveryEvidence>
        ExerciseAutomationDeliveryAsync(
            IntPtr desktop,
            IntPtr harnessDesktop,
            string desktopName,
            string appPath,
            string appDirectory,
            string puttyPath,
            int port,
            string aggregateTranscriptPath,
            int firstConnectionIndex,
            bool directiveDeliveryOnly,
            IDictionary<int, ProcessIdentity> appIdentities,
            IDictionary<int, ProcessIdentity> puttyIdentities)
    {
        var alphaSessionName = $"NMTAutomationAlpha{Guid.NewGuid():N}";
        var betaSessionName = $"NMTAutomationBeta{Guid.NewGuid():N}";
        AutomationDeliveryEvidence? evidence = null;
        try
        {
            CreateAutomationPuttySession(alphaSessionName, port);
            CreateAutomationPuttySession(betaSessionName, port);
            await WriteAutomationDeliveryWorkspaceAsync(
                appDirectory,
                puttyPath,
                port,
                alphaSessionName,
                betaSessionName);
            evidence = await RunOnDesktopStaThreadAsync(
                desktop,
                () => RunAutomationDeliveryLifecycleAsync(
                    desktop,
                    harnessDesktop,
                    desktopName,
                    appPath,
                    appDirectory,
                    aggregateTranscriptPath,
                    firstConnectionIndex,
                    directiveDeliveryOnly,
                    appIdentities,
                    puttyIdentities));
            return evidence;
        }
        finally
        {
            DeleteDisposablePuttySession(alphaSessionName);
            DeleteDisposablePuttySession(betaSessionName);
            if (evidence is not null)
            {
                evidence.DisposableSessionsRemoved =
                    !PuttySessionExists(alphaSessionName) &&
                    !PuttySessionExists(betaSessionName);
            }
        }
    }

    private static async Task<AutomationDeliveryEvidence>
        RunAutomationDeliveryLifecycleAsync(
            IntPtr desktop,
            IntPtr harnessDesktop,
            string desktopName,
            string appPath,
            string appDirectory,
            string aggregateTranscriptPath,
            int firstConnectionIndex,
            bool directiveDeliveryOnly,
            IDictionary<int, ProcessIdentity> appIdentities,
            IDictionary<int, ProcessIdentity> puttyIdentities)
    {
        if (NativeMethods.GetThreadDesktop(
                NativeMethods.GetCurrentThreadId()) != desktop)
        {
            throw new InvalidOperationException(
                "The automation-delivery UI Automation worker is not on " +
                "the isolated desktop.");
        }

        var alphaTranscriptPath =
            $"{aggregateTranscriptPath}.connection-{firstConnectionIndex}.bin";
        var betaTranscriptPath =
            $"{aggregateTranscriptPath}.connection-" +
            $"{firstConnectionIndex + 1}.bin";
        var workspacePath = Path.Combine(appDirectory, "nmtputty.json");
        var evidence = new AutomationDeliveryEvidence
        {
            UsedIsolatedDesktop = true,
            AlphaConnectionIndex = firstConnectionIndex,
            BetaConnectionIndex = firstConnectionIndex + 1,
            AlphaTranscriptPath = alphaTranscriptPath,
            BetaTranscriptPath = betaTranscriptPath,
            DirectKeys = directiveDeliveryOnly ? [] : DirectKeyNames,
            DirectiveDeliveryOnly = directiveDeliveryOnly,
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
                "The automation-delivery application escaped its isolated " +
                "desktop.");
        }

        var hosted = await WaitForHostedPuttyAsync(
            app,
            mainWindow,
            expectedCount: 2,
            LaunchTimeout);
        var ordered = hosted
            .OrderBy(window => window.ProcessId)
            .ThenBy(window => window.Handle.ToInt64())
            .ToArray();
        evidence.TerminalProcessIds = ordered
            .Select(window => window.ProcessId)
            .ToArray();
        evidence.TerminalWindowHandles = ordered
            .Select(window => NativeMethods.FormatHandle(window.Handle))
            .ToArray();
        foreach (var processId in evidence.TerminalProcessIds)
        {
            using var process = Process.GetProcessById(processId);
            puttyIdentities[processId] =
                ProcessIdentity.Capture(process);
        }

        await WaitForTranscriptAsync(
            alphaTranscriptPath,
            [],
            LaunchTimeout);
        await WaitForTranscriptAsync(
            betaTranscriptPath,
            [],
            LaunchTimeout);
        var alphaTab = await WaitForAutomationElementAsync(
            mainWindow,
            AutomationAlphaTitle,
            ControlType.ListItem,
            LaunchTimeout);
        SelectAutomationElement(alphaTab);
        var sendScript = await WaitForAutomationElementByIdAsync(
            mainWindow,
            "SendScriptAccessButton",
            ControlType.Button,
            LaunchTimeout);
        evidence.SendScriptButtonName = sendScript.Current.Name;
        evidence.SendScriptButtonHelpText =
            sendScript.Current.HelpText;
        InvokeAutomationElement(sendScript);

        var scriptWindow = await WaitForOwnedDialogAsync(
            desktop,
            app.Id,
            mainWindow,
            "Send script",
            LaunchTimeout);
        evidence.SendScriptWindowHandle =
            NativeMethods.FormatHandle(scriptWindow);
        var scriptText = await WaitForAutomationElementByIdAsync(
            scriptWindow,
            "SendScriptTextBox",
            ControlType.Edit,
            LaunchTimeout);
        evidence.ScriptTextName = scriptText.Current.Name;
        evidence.ScriptTextHelpText = scriptText.Current.HelpText;
        var alphaTarget = await WaitForAutomationElementAsync(
            scriptWindow,
            AutomationAlphaTitle,
            ControlType.CheckBox,
            LaunchTimeout);
        var betaTarget = await WaitForAutomationElementAsync(
            scriptWindow,
            AutomationBetaTitle,
            ControlType.CheckBox,
            LaunchTimeout);
        RequireToggleState(alphaTarget, ToggleState.On, "Alpha target");
        RequireToggleState(betaTarget, ToggleState.Off, "Beta target");

        await SetAutomationValueByIdAsync(
            scriptWindow,
            "SendScriptTextBox",
            TargetedScript,
            LaunchTimeout);
        await InvokeSendScriptAndWaitAsync(
            scriptWindow,
            "Completed 1 session(s).",
            LaunchTimeout);
        var expectedTargetedAlpha =
            Encoding.ASCII.GetBytes("TARGET-ALPHA\r\t");
        await WaitForTranscriptAsync(
            alphaTranscriptPath,
            expectedTargetedAlpha,
            LaunchTimeout);
        await WaitForTranscriptAsync(
            betaTranscriptPath,
            [],
            LaunchTimeout);
        evidence.TargetedAlphaBytes =
            expectedTargetedAlpha.Length;
        evidence.BetaExcludedFromTargetedSend = true;
        evidence.SelectedDirectiveDeliveryVerified = true;

        SetAutomationToggleState(betaTarget, ToggleState.On);
        await WaitForAutomationNameByIdAsync(
            scriptWindow,
            "SendScriptStatusText",
            "Script targets saved.",
            LaunchTimeout);
        await WaitForBroadcastChoicesAsync(
            workspacePath,
            [true, true],
            LaunchTimeout);
        await SetAutomationValueByIdAsync(
            scriptWindow,
            "SendScriptTextBox",
            BroadcastScript,
            LaunchTimeout);
        await InvokeSendScriptAndWaitAsync(
            scriptWindow,
            "Completed 2 session(s).",
            LaunchTimeout);
        var expectedBroadcast =
            Encoding.ASCII.GetBytes(
                "BROADCAST-BOTH\r\u001bUNFINISHED");
        var expectedAlphaBeforeKeys = expectedTargetedAlpha
            .Concat(expectedBroadcast)
            .ToArray();
        await WaitForTranscriptAsync(
            alphaTranscriptPath,
            expectedAlphaBeforeKeys,
            LaunchTimeout);
        await WaitForTranscriptAsync(
            betaTranscriptPath,
            expectedBroadcast,
            LaunchTimeout);
        evidence.BroadcastAlphaBytes =
            expectedAlphaBeforeKeys.Length;
        evidence.BroadcastBetaBytes =
            expectedBroadcast.Length;
        evidence.BroadcastDirectiveDeliveryVerified = true;
        evidence.UnfinishedLineHadNoSyntheticEnter = true;

        if (!NativeMethods.PostMessage(
                scriptWindow,
                NativeMethods.WmClose,
                IntPtr.Zero,
                IntPtr.Zero))
        {
            throw new Win32Exception(
                Marshal.GetLastWin32Error(),
                "Could not close the Send Script window.");
        }

        await WaitForConditionAsync(
            () => !NativeMethods.IsWindow(scriptWindow),
            LaunchTimeout,
            "The Send Script window did not close.");
        if (!directiveDeliveryOnly)
        {
            var betaTab = await WaitForAutomationElementAsync(
                mainWindow,
                AutomationBetaTitle,
                ControlType.ListItem,
                LaunchTimeout);
            SelectAutomationElement(betaTab);
            var keySelector = await WaitForAutomationElementByIdAsync(
                mainWindow,
                "SendKeySelector",
                ControlType.ComboBox,
                LaunchTimeout);
            evidence.KeySelectorName = keySelector.Current.Name;
            evidence.KeySelectorHelpText = keySelector.Current.HelpText;
            var sendKey = await WaitForAutomationElementByIdAsync(
                mainWindow,
                "SendSelectedKeyButton",
                ControlType.Button,
                LaunchTimeout);
            evidence.SendKeyButtonName = sendKey.Current.Name;
            evidence.SendKeyButtonHelpText = sendKey.Current.HelpText;
            foreach (var keyName in DirectKeyNames)
            {
                await SelectAutomationComboItemAsync(
                    mainWindow,
                    app.Id,
                    "SendKeySelector",
                    keyName,
                    LaunchTimeout);
                sendKey = await WaitForAutomationElementByIdAsync(
                    mainWindow,
                    "SendSelectedKeyButton",
                    ControlType.Button,
                    LaunchTimeout);
                InvokeAutomationElement(sendKey);
                await WaitForAutomationNameByIdAsync(
                    mainWindow,
                    "ApplicationStatusText",
                    $"Sent {keyName} to {AutomationBetaTitle}.",
                    LaunchTimeout);
            }
        }

        evidence.DirectKeyMatrixSkipped =
            directiveDeliveryOnly;
        var expectedKeyBytes = directiveDeliveryOnly
            ? []
            : BuildExpectedDirectKeyBytes();
        var expectedBetaFinal = expectedBroadcast
            .Concat(expectedKeyBytes)
            .ToArray();
        await WaitForTranscriptAsync(
            betaTranscriptPath,
            expectedBetaFinal,
            LaunchTimeout);
        await WaitForTranscriptAsync(
            alphaTranscriptPath,
            expectedAlphaBeforeKeys,
            LaunchTimeout);
        evidence.DirectKeyBytes = expectedKeyBytes.Length;
        evidence.KeysReachedOnlySelectedBeta =
            !directiveDeliveryOnly;
        evidence.AlphaTranscriptHex =
            Convert.ToHexString(expectedAlphaBeforeKeys);
        evidence.BetaTranscriptHex =
            Convert.ToHexString(expectedBetaFinal);
        evidence.AlphaTranscriptSha256 =
            Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(
                    expectedAlphaBeforeKeys));
        evidence.BetaTranscriptSha256 =
            Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(
                    expectedBetaFinal));

        var terminalIdentities = evidence.TerminalProcessIds
            .Select(processId => puttyIdentities[processId])
            .ToArray();
        var terminalHandles = ordered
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
                "Could not close the automation-delivery application.");
        }

        if (!await WaitForExitAsync(app, TimeSpan.FromSeconds(30)) ||
            app.ExitCode != 0)
        {
            throw new InvalidOperationException(
                "The automation-delivery application did not close normally.");
        }

        evidence.ApplicationExitCode = app.ExitCode;
        await WaitForConditionAsync(
            () => terminalIdentities.All(identity =>
                !ProcessIdentity.IsAlive(identity)),
            LaunchTimeout,
            "An automation-delivery terminal process survived app exit.");
        await WaitForConditionAsync(
            () => terminalHandles.All(handle =>
                !NativeMethods.IsWindow(handle)),
            LaunchTimeout,
            "An automation-delivery terminal HWND survived app exit.");
        evidence.InvalidatedTerminalProcessCount =
            terminalIdentities.Length;
        evidence.InvalidatedTerminalWindowCount =
            terminalHandles.Length;
        foreach (var processId in evidence.TerminalProcessIds)
        {
            puttyIdentities.Remove(processId);
        }

        appIdentities.Remove(app.Id);
        return evidence;
    }

    private static void CreateAutomationPuttySession(
        string sessionName,
        int port)
    {
        CreateDisposablePuttySession(sessionName, port);
        using var session = Registry.CurrentUser.OpenSubKey(
            $@"{PuttySessionsRegistryPath}\{sessionName}",
            writable: true)
            ?? throw new InvalidOperationException(
                "Could not reopen the disposable automation PuTTY session.");
        session.SetValue("LocalEdit", 1, RegistryValueKind.DWord);
        session.SetValue("LocalEcho", 1, RegistryValueKind.DWord);
        session.SetValue(
            "BackspaceIsDelete",
            1,
            RegistryValueKind.DWord);
        session.SetValue(
            "LinuxFunctionKeys",
            0,
            RegistryValueKind.DWord);
        session.SetValue(
            "NoApplicationCursors",
            1,
            RegistryValueKind.DWord);
        session.SetValue(
            "NoApplicationKeys",
            1,
            RegistryValueKind.DWord);
        session.SetValue(
            "NoRemoteWinTitle",
            0,
            RegistryValueKind.DWord);
        session.SetValue("RXVTHomeEnd", 0, RegistryValueKind.DWord);
    }

    private static async Task WriteAutomationDeliveryWorkspaceAsync(
        string appDirectory,
        string puttyPath,
        int port,
        string alphaSessionName,
        string betaSessionName)
    {
        var alphaProfileId = Guid.NewGuid();
        var betaProfileId = Guid.NewGuid();
        var alphaSessionId = Guid.NewGuid();
        var betaSessionId = Guid.NewGuid();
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
                WindowWidth = 1280,
                WindowHeight = 800,
                ShowServerTree = false,
            },
            Profiles =
            [
                new ConnectionProfile
                {
                    Id = alphaProfileId,
                    Name = AutomationAlphaTitle,
                    Host = "127.0.0.1",
                    Port = port,
                    Protocol = ConnectionProtocol.Raw,
                    PuttySessionName = alphaSessionName,
                },
                new ConnectionProfile
                {
                    Id = betaProfileId,
                    Name = AutomationBetaTitle,
                    Host = "127.0.0.1",
                    Port = port,
                    Protocol = ConnectionProtocol.Raw,
                    PuttySessionName = betaSessionName,
                },
            ],
            OpenProfileIds = [alphaProfileId, betaProfileId],
            OpenSessions =
            [
                new OpenSessionState
                {
                    Id = alphaSessionId,
                    ProfileId = alphaProfileId,
                    Title = AutomationAlphaTitle,
                    IncludeInBroadcast = true,
                },
                new OpenSessionState
                {
                    Id = betaSessionId,
                    ProfileId = betaProfileId,
                    Title = AutomationBetaTitle,
                    IncludeInBroadcast = false,
                },
            ],
            ActiveSessionId = alphaSessionId,
            ShellPreferences = new ShellPreferences
            {
                ShowStartPage = false,
                ShowToolbar = true,
                ShowMainMenu = true,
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

    private static async Task InvokeSendScriptAndWaitAsync(
        IntPtr scriptWindow,
        string expectedStatus,
        TimeSpan timeout)
    {
        var send = await WaitForAutomationElementByIdAsync(
            scriptWindow,
            "SendScriptSendButton",
            ControlType.Button,
            timeout);
        InvokeAutomationElement(send);
        await WaitForAutomationNameByIdAsync(
            scriptWindow,
            "SendScriptStatusText",
            expectedStatus,
            timeout);
    }

    private static void RequireToggleState(
        AutomationElement element,
        ToggleState expected,
        string description)
    {
        if (!element.TryGetCurrentPattern(
                TogglePattern.Pattern,
                out var patternObject) ||
            patternObject is not TogglePattern pattern ||
            pattern.Current.ToggleState != expected)
        {
            throw new InvalidOperationException(
                $"The {description} did not expose {expected}.");
        }
    }

    private static void SetAutomationToggleState(
        AutomationElement element,
        ToggleState expected)
    {
        if (!element.TryGetCurrentPattern(
                TogglePattern.Pattern,
                out var patternObject) ||
            patternObject is not TogglePattern pattern)
        {
            throw new InvalidOperationException(
                $"'{element.Current.Name}' does not expose Toggle.");
        }

        if (pattern.Current.ToggleState != expected)
        {
            pattern.Toggle();
        }
    }

    private static async Task WaitForBroadcastChoicesAsync(
        string workspacePath,
        IReadOnlyList<bool> expected,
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
                    .Select(session => session.IncludeInBroadcast)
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
                // Retry a transient read during atomic replacement.
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            "The script-target choices were not persisted.");
    }

    private static async Task SelectAutomationComboItemAsync(
        IntPtr mainWindow,
        int applicationProcessId,
        string comboAutomationId,
        string itemName,
        TimeSpan timeout)
    {
        var combo = await WaitForAutomationElementByIdAsync(
            mainWindow,
            comboAutomationId,
            ControlType.ComboBox,
            timeout);
        if (!combo.TryGetCurrentPattern(
                ExpandCollapsePattern.Pattern,
                out var patternObject) ||
            patternObject is not ExpandCollapsePattern expand)
        {
            throw new InvalidOperationException(
                $"The '{combo.Current.Name}' selector does not expose " +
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
                AutomationElement? item = null;
                if (combo.TryGetCurrentPattern(
                        ItemContainerPattern.Pattern,
                        out var containerPatternObject) &&
                    containerPatternObject is ItemContainerPattern
                        containerPattern)
                {
                    item = containerPattern.FindItemByProperty(
                        null,
                        AutomationElement.NameProperty,
                        itemName);
                }

                item ??= combo.FindFirst(
                    TreeScope.Descendants,
                    condition);
                item ??= AutomationElement.RootElement.FindFirst(
                    TreeScope.Descendants,
                    condition);
                if (item is not null)
                {
                    SelectAutomationElement(item);
                    combo = await WaitForAutomationElementByIdAsync(
                        mainWindow,
                        comboAutomationId,
                        ControlType.ComboBox,
                        timeout);
                    if (ReadSelectedAutomationItemNames(combo)
                        .SequenceEqual(
                            [itemName],
                            StringComparer.Ordinal))
                    {
                        if (combo.TryGetCurrentPattern(
                                ExpandCollapsePattern.Pattern,
                                out patternObject) &&
                            patternObject is ExpandCollapsePattern
                                currentExpand &&
                            currentExpand.Current.ExpandCollapseState ==
                                ExpandCollapseState.Expanded)
                        {
                            currentExpand.Collapse();
                        }

                        return;
                    }
                }
            }
            catch (ElementNotAvailableException)
            {
                // Retry while WPF recreates the combo popup peer.
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            $"The special key '{itemName}' was not selected.");
    }

    private static async Task WaitForAutomationNameByIdAsync(
        IntPtr window,
        string automationId,
        string expectedName,
        TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        string? lastName = null;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                var element = await WaitForAutomationElementByIdAsync(
                    window,
                    automationId,
                    ControlType.Text,
                    PollInterval);
                lastName = element.Current.Name;
                if (lastName == expectedName)
                {
                    return;
                }
            }
            catch (TimeoutException)
            {
                // Retry until the outer bounded deadline.
            }
            catch (ElementNotAvailableException)
            {
                // Retry while WPF refreshes the status peer.
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            $"The accessible status '{automationId}' was '{lastName}' " +
            $"instead of '{expectedName}'.");
    }

    private static async Task WaitForTranscriptAsync(
        string path,
        IReadOnlyList<byte> expected,
        TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        byte[] last = [];
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                if (File.Exists(path))
                {
                    await using var stream = new FileStream(
                        path,
                        FileMode.Open,
                        FileAccess.Read,
                        FileShare.ReadWrite | FileShare.Delete,
                        bufferSize: 4096,
                        FileOptions.Asynchronous |
                        FileOptions.SequentialScan);
                    using var copy = new MemoryStream();
                    await stream.CopyToAsync(copy);
                    last = copy.ToArray();
                    if (last.SequenceEqual(expected))
                    {
                        return;
                    }
                }
            }
            catch (IOException)
            {
                // Retry while the fixture flushes its per-connection stream.
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            $"Transcript '{Path.GetFileName(path)}' was " +
            $"{Convert.ToHexString(last)} instead of " +
            $"{Convert.ToHexString(expected.ToArray())}.");
    }

    private static byte[] BuildExpectedDirectKeyBytes()
    {
        var bytes = new List<byte>();
        Append("\r");
        bytes.Add(0x1B);
        Append("\t");
        bytes.Add(0x7F);
        Append("\u001b[3~");
        Append("\u001b[2~");
        Append("\u001b[A");
        Append("\u001b[B");
        Append("\u001b[D");
        Append("\u001b[C");
        Append("\u001b[1~");
        Append("\u001b[4~");
        Append("\u001b[5~");
        Append("\u001b[6~");
        Append("\u001b[11~");
        Append("\u001b[12~");
        Append("\u001b[13~");
        Append("\u001b[14~");
        Append("\u001b[15~");
        Append("\u001b[17~");
        Append("\u001b[18~");
        Append("\u001b[19~");
        Append("\u001b[20~");
        Append("\u001b[21~");
        Append("\u001b[23~");
        Append("\u001b[24~");
        return bytes.ToArray();

        void Append(string value)
        {
            bytes.AddRange(Encoding.ASCII.GetBytes(value));
        }
    }
}

internal sealed class AutomationDeliveryEvidence
{
    public bool UsedIsolatedDesktop { get; set; }

    public int ApplicationProcessId { get; set; }

    public string MainWindowHandle { get; set; } = string.Empty;

    public bool FoundOnIsolatedDesktop { get; set; }

    public bool FoundOnHarnessDesktop { get; set; }

    public int AlphaConnectionIndex { get; set; }

    public int BetaConnectionIndex { get; set; }

    public string AlphaTranscriptPath { get; set; } = string.Empty;

    public string BetaTranscriptPath { get; set; } = string.Empty;

    public int[] TerminalProcessIds { get; set; } = [];

    public string[] TerminalWindowHandles { get; set; } = [];

    public string SendScriptButtonName { get; set; } = string.Empty;

    public string SendScriptButtonHelpText { get; set; } = string.Empty;

    public string SendScriptWindowHandle { get; set; } = string.Empty;

    public string ScriptTextName { get; set; } = string.Empty;

    public string ScriptTextHelpText { get; set; } = string.Empty;

    public int TargetedAlphaBytes { get; set; }

    public bool BetaExcludedFromTargetedSend { get; set; }

    public bool SelectedDirectiveDeliveryVerified { get; set; }

    public int BroadcastAlphaBytes { get; set; }

    public int BroadcastBetaBytes { get; set; }

    public bool BroadcastDirectiveDeliveryVerified { get; set; }

    public bool UnfinishedLineHadNoSyntheticEnter { get; set; }

    public string KeySelectorName { get; set; } = string.Empty;

    public string KeySelectorHelpText { get; set; } = string.Empty;

    public string SendKeyButtonName { get; set; } = string.Empty;

    public string SendKeyButtonHelpText { get; set; } = string.Empty;

    public string[] DirectKeys { get; set; } = [];

    public bool DirectiveDeliveryOnly { get; set; }

    public bool DirectKeyMatrixSkipped { get; set; }

    public int DirectKeyBytes { get; set; }

    public bool KeysReachedOnlySelectedBeta { get; set; }

    public string AlphaTranscriptHex { get; set; } = string.Empty;

    public string BetaTranscriptHex { get; set; } = string.Empty;

    public string AlphaTranscriptSha256 { get; set; } = string.Empty;

    public string BetaTranscriptSha256 { get; set; } = string.Empty;

    public int? ApplicationExitCode { get; set; }

    public int InvalidatedTerminalProcessCount { get; set; }

    public int InvalidatedTerminalWindowCount { get; set; }

    public bool DisposableSessionsRemoved { get; set; }
}
