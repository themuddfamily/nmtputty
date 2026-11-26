using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows.Automation;
using NmTputty.Core.Models;
using NmTputty.Core.Services;

namespace NmTputty.IsolatedDesktopSoak;

internal static partial class Program
{
    private const string RetryExhaustionTitle = "Retry Exhaustion";
    private const int RetryExhaustionMaximumAttempts = 3;

    private static async Task<RetryExhaustionEvidence>
        ExerciseRetryExhaustionAsync(
            IntPtr desktop,
            IntPtr harnessDesktop,
            string desktopName,
            string appPath,
            string appDirectory,
            string failureFixturePath,
            IDictionary<int, ProcessIdentity> appIdentities,
            IDictionary<int, ProcessIdentity> puttyIdentities)
    {
        var stagedFixturePath = StageRetryFailureFixture(
            appDirectory,
            failureFixturePath);
        var fixtureLogPath = Path.Combine(
            appDirectory,
            "retry-exhaustion-fixture.log");
        var fixtureStatePath = Path.Combine(
            appDirectory,
            "retry-exhaustion-fixture.state");
        File.Delete(fixtureLogPath);
        File.Delete(fixtureStatePath);
        await WriteRetryExhaustionWorkspaceAsync(
            appDirectory,
            stagedFixturePath,
            fixtureLogPath,
            fixtureStatePath);

        var evidence = new RetryExhaustionEvidence
        {
            UsedIsolatedDesktop = true,
            FixtureExecutable = stagedFixturePath,
            FixtureExecutableLength =
                new FileInfo(stagedFixturePath).Length,
            FixtureExecutableSha256 =
                await ComputeSha256Async(stagedFixturePath),
            FixtureLogPath = fixtureLogPath,
            FixtureStatePath = fixtureStatePath,
            ConfiguredMaximumAttempts =
                RetryExhaustionMaximumAttempts,
            ConfiguredInitialDelayMilliseconds = 250,
            GlobalReconnectEnabled = true,
        };

        var launched = NativeMethods.StartOnDesktop(
            appPath,
            appDirectory,
            desktopName);
        using var app = Process.GetProcessById(launched.ProcessId);
        _ = app.Handle;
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
                "The reconnect-exhaustion application escaped its isolated " +
                "desktop.");
        }

        var initialWindow = (await WaitForHostedPuttyAsync(
                app,
                mainWindow,
                expectedCount: 1,
                LaunchTimeout))
            .Single();
        evidence.InitialHostedWindow =
            NativeWindowEvidence.From(initialWindow);
        if (!string.Equals(
                initialWindow.ClassName,
                "PuTTY",
                StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "The initial retry fixture did not expose the exact PuTTY " +
                "window class.");
        }

        using (var initialProcess =
               Process.GetProcessById(initialWindow.ProcessId))
        {
            var initialIdentity =
                ProcessIdentity.Capture(initialProcess);
            puttyIdentities[initialProcess.Id] =
                initialIdentity;
            evidence.InitialProcessId = initialProcess.Id;
            evidence.InitialWindowHandle =
                NativeMethods.FormatHandle(initialWindow.Handle);
            await WaitForRetryFixtureLogAsync(
                fixtureLogPath,
                entries =>
                    entries.Count(entry =>
                        entry.EventName == "started") == 1 &&
                    entries.Any(entry =>
                        entry.ProcessId == initialProcess.Id &&
                        entry.EventName == "invocation" &&
                        entry.DetailInt("index") == 1) &&
                    entries.Any(entry =>
                        entry.ProcessId == initialProcess.Id &&
                        entry.EventName == "window" &&
                        entry.Details.Contains(
                            "class=PuTTY",
                            StringComparison.Ordinal)),
                LaunchTimeout,
                "The initial retry fixture did not log its hosted generation.");

            var initialTab = await WaitForRetryTabStateAsync(
                mainWindow,
                expectedStatus: "Connected",
                expectedHelpText: "Active terminal session. Connected",
                expectedApplicationStatusFragment: null,
                LaunchTimeout);
            evidence.InitialTabStatus = initialTab.ItemStatus;
            evidence.InitialTabHelpText = initialTab.HelpText;

            KillOwnedProcess(
                initialIdentity,
                entireProcessTree: true);
            await WaitForConditionAsync(
                () => !ProcessIdentity.IsAlive(initialIdentity),
                LaunchTimeout,
                "The initial retry fixture process survived fault injection.");
            await WaitForConditionAsync(
                () => !NativeMethods.IsWindow(initialWindow.Handle),
                LaunchTimeout,
                "The initial retry fixture HWND survived fault injection.");
            puttyIdentities.Remove(initialProcess.Id);
            evidence.InitialProcessInvalidated = true;
            evidence.InitialWindowInvalidated = true;
        }

        var exhaustedEntries = await WaitForRetryFixtureLogAsync(
            fixtureLogPath,
            entries =>
                entries.Count(entry =>
                    entry.EventName == "started") == 4 &&
                entries.Count(entry =>
                    entry.EventName == "invocation") == 4 &&
                entries.Count(entry =>
                    entry.EventName == "exiting" &&
                    entry.DetailInt("code") == 23) == 3,
            TimeSpan.FromSeconds(30),
            "Automatic reconnect did not consume exactly three failed " +
            "fixture generations.");
        var exhaustedStarts = exhaustedEntries
            .Where(entry => entry.EventName == "started")
            .ToArray();
        var invocationIndices = exhaustedEntries
            .Where(entry => entry.EventName == "invocation")
            .Select(entry => entry.DetailInt("index"))
            .ToArray();
        var expectedInvocationIndices = new[] { 1, 2, 3, 4 };
        if (!invocationIndices.SequenceEqual(expectedInvocationIndices))
        {
            throw new InvalidOperationException(
                "Reconnect generations were not consumed in the expected " +
                $"order. Actual: [{string.Join(", ", invocationIndices)}].");
        }

        evidence.ExhaustionInvocationIndices = invocationIndices;
        evidence.FailedAttemptProcessIds = exhaustedStarts
            .Skip(1)
            .Select(entry => entry.ProcessId)
            .ToArray();
        if (evidence.FailedAttemptProcessIds.Distinct().Count() !=
            RetryExhaustionMaximumAttempts)
        {
            throw new InvalidOperationException(
                "Reconnect exhaustion did not launch three distinct failed " +
                "processes.");
        }

        await WaitForConditionAsync(
            () => evidence.FailedAttemptProcessIds.All(
                processId => !IsProcessIdAlive(processId)),
            LaunchTimeout,
            "A failed reconnect process survived retry exhaustion.");
        evidence.FailedAttemptsExited = true;
        await WaitForConditionAsync(
            () => NativeMethods.FindHostedPuttyWindows(
                    mainWindow,
                    app.Id)
                .Length == 0,
            LaunchTimeout,
            "Retry exhaustion left a hosted terminal window.");
        evidence.NoHostedWindowAfterExhaustion = true;

        var failedTab = await WaitForRetryTabStateAsync(
            mainWindow,
            expectedStatus: "The terminal window could not be found.",
            expectedHelpText:
                "Failed terminal session. " +
                "The terminal window could not be found.",
            expectedApplicationStatusFragment:
                "The terminal window could not be found.",
            LaunchTimeout);
        evidence.FailedTabStatus = failedTab.ItemStatus;
        evidence.FailedTabHelpText = failedTab.HelpText;
        evidence.FailedApplicationStatus =
            failedTab.ApplicationStatus;
        evidence.RetryButtonAutomationId =
            failedTab.RetryButtonAutomationId;
        evidence.RetryButtonName = failedTab.RetryButtonName;
        evidence.RetryButtonHelpText =
            failedTab.RetryButtonHelpText;

        var exhaustedCounter = await ReadRetryFixtureCounterAsync(
            fixtureStatePath);
        if (exhaustedCounter != 4)
        {
            throw new InvalidOperationException(
                $"The exhausted fixture counter was {exhaustedCounter} " +
                "instead of 4.");
        }

        evidence.ExhaustedStateCounter = exhaustedCounter;
        await File.WriteAllTextAsync(
            fixtureStatePath,
            "0");
        var retryButton = await WaitForAutomationElementByIdAsync(
            mainWindow,
            "RetryFailedSessionButton",
            ControlType.Button,
            LaunchTimeout);
        InvokeAutomationElement(retryButton);

        var recoveredEntries = await WaitForRetryFixtureLogAsync(
            fixtureLogPath,
            entries =>
                entries.Count(entry =>
                    entry.EventName == "started") == 5 &&
                entries.Count(entry =>
                    entry.EventName == "invocation") == 5 &&
                entries
                    .Where(entry => entry.EventName == "invocation")
                    .Last()
                    .DetailInt("index") == 1 &&
                entries
                    .Where(entry => entry.EventName == "window")
                    .Count() == 2,
            LaunchTimeout,
            "The explicit Retry action did not start a recoverable generation.");
        var recoveredProcessId = recoveredEntries
            .Where(entry => entry.EventName == "started")
            .Last()
            .ProcessId;
        var recoveredWindow = (await WaitForHostedPuttyAsync(
                app,
                mainWindow,
                expectedCount: 1,
                LaunchTimeout,
                windows => windows.Single().ProcessId ==
                    recoveredProcessId))
            .Single();
        if (recoveredProcessId == evidence.InitialProcessId ||
            evidence.FailedAttemptProcessIds.Contains(
                recoveredProcessId))
        {
            throw new InvalidOperationException(
                "The recovered retry generation reused a retired process ID.");
        }

        using (var recoveredProcess =
               Process.GetProcessById(recoveredProcessId))
        {
            var recoveredIdentity =
                ProcessIdentity.Capture(recoveredProcess);
            puttyIdentities[recoveredProcess.Id] =
                recoveredIdentity;
            evidence.RecoveredProcessId =
                recoveredProcess.Id;
            evidence.RecoveredWindowHandle =
                NativeMethods.FormatHandle(recoveredWindow.Handle);
            evidence.RecoveredHostedWindow =
                NativeWindowEvidence.From(recoveredWindow);
            var recoveredTab = await WaitForRetryTabStateAsync(
                mainWindow,
                expectedStatus: "Connected",
                expectedHelpText: "Active terminal session. Connected",
                expectedApplicationStatusFragment: null,
                LaunchTimeout);
            evidence.RecoveredTabStatus =
                recoveredTab.ItemStatus;
            evidence.RecoveredTabHelpText =
                recoveredTab.HelpText;

            var recoveredCounter =
                await ReadRetryFixtureCounterAsync(
                    fixtureStatePath);
            if (recoveredCounter != 1)
            {
                throw new InvalidOperationException(
                    $"The recovered fixture counter was {recoveredCounter} " +
                    "instead of 1.");
            }

            evidence.RecoveredStateCounter = recoveredCounter;
            if (!NativeMethods.PostMessage(
                    mainWindow,
                    NativeMethods.WmClose,
                    IntPtr.Zero,
                    IntPtr.Zero))
            {
                throw new Win32Exception(
                    System.Runtime.InteropServices.Marshal
                        .GetLastWin32Error(),
                    "Could not close the reconnect-exhaustion application.");
            }

            if (!await WaitForExitAsync(
                    app,
                    TimeSpan.FromSeconds(30)) ||
                app.ExitCode != 0)
            {
                throw new InvalidOperationException(
                    "The reconnect-exhaustion application did not close " +
                    "normally.");
            }

            evidence.ApplicationExitCode = app.ExitCode;
            appIdentities.Remove(app.Id);
            await WaitForConditionAsync(
                () =>
                    !ProcessIdentity.IsAlive(recoveredIdentity) &&
                    !NativeMethods.IsWindow(recoveredWindow.Handle),
                LaunchTimeout,
                "The recovered fixture generation survived application " +
                "shutdown.");
            puttyIdentities.Remove(recoveredProcess.Id);
            evidence.RecoveredProcessInvalidated = true;
            evidence.RecoveredWindowInvalidated = true;
        }

        var finalEntries = await WaitForRetryFixtureLogAsync(
            fixtureLogPath,
            entries =>
                entries.Count(entry =>
                    entry.EventName == "started") == 5 &&
                entries.Any(entry =>
                    entry.ProcessId == evidence.RecoveredProcessId &&
                    entry.EventName == "exiting" &&
                    entry.DetailInt("code") == 0),
            LaunchTimeout,
            "The recovered fixture did not record normal shutdown.");
        evidence.AllFixtureProcessIds = finalEntries
            .Where(entry => entry.EventName == "started")
            .Select(entry => entry.ProcessId)
            .ToArray();
        await WaitForConditionAsync(
            () => evidence.AllFixtureProcessIds.All(
                processId => !IsProcessIdAlive(processId)),
            LaunchTimeout,
            "A reconnect-exhaustion fixture process survived the scenario.");
        evidence.AllFixtureProcessesExited = true;
        evidence.MainWindowInvalidated =
            !NativeMethods.IsWindow(mainWindow);
        if (!evidence.MainWindowInvalidated)
        {
            throw new InvalidOperationException(
                "The reconnect-exhaustion main HWND survived normal shutdown.");
        }

        return evidence;
    }

    private static string StageRetryFailureFixture(
        string appDirectory,
        string failureFixturePath)
    {
        var sourceDirectory = Path.GetDirectoryName(
                Path.GetFullPath(failureFixturePath))
            ?? throw new InvalidOperationException(
                "The failure fixture directory is unavailable.");
        var destinationDirectory = Path.Combine(
            appDirectory,
            "retry-failure-fixture");
        if (Directory.Exists(destinationDirectory))
        {
            throw new InvalidOperationException(
                "The retry failure fixture staging directory already exists.");
        }

        Directory.CreateDirectory(destinationDirectory);
        foreach (var sourcePath in Directory.EnumerateFiles(
                     sourceDirectory,
                     "*",
                     SearchOption.AllDirectories))
        {
            var relativePath = Path.GetRelativePath(
                sourceDirectory,
                sourcePath);
            var destinationPath = Path.Combine(
                destinationDirectory,
                relativePath);
            Directory.CreateDirectory(
                Path.GetDirectoryName(destinationPath)!);
            File.Copy(
                sourcePath,
                destinationPath,
                overwrite: false);
        }

        var stagedPath = Path.Combine(
            destinationDirectory,
            Path.GetFileName(failureFixturePath));
        if (!File.Exists(stagedPath))
        {
            throw new FileNotFoundException(
                "The staged reconnect failure fixture is missing.",
                stagedPath);
        }

        return stagedPath;
    }

    private static async Task WriteRetryExhaustionWorkspaceAsync(
        string appDirectory,
        string failureFixturePath,
        string fixtureLogPath,
        string fixtureStatePath)
    {
        var profileId = Guid.NewGuid();
        var sessionId = Guid.NewGuid();
        var document = new WorkspaceDocument
        {
            Settings = new WorkspaceSettings
            {
                PuttyPath = failureFixturePath,
                Theme = "Dark",
                RestoreOpenSessions = true,
                ConfirmBeforeClosingSessions = false,
                CloseTabsOnNormalExit = false,
                CloseTabsOnUnexpectedExit = false,
                FollowTerminalWindowTitle = false,
                ReconnectMaxAttempts =
                    RetryExhaustionMaximumAttempts,
                ReconnectInitialDelaySeconds = 0.25,
                GlobalAutoReconnect = true,
                GlobalReconnectIntervalSeconds = 0.25,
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
                    Name = RetryExhaustionTitle,
                    Host = "retry-fixture",
                    Port = 1,
                    Protocol = ConnectionProtocol.Raw,
                    ExtraArguments =
                        "--fixture-mode=reconnect-exhaustion " +
                        $"--fixture-log=\"{fixtureLogPath}\" " +
                        $"--fixture-state=\"{fixtureStatePath}\"",
                    AutoReconnect = false,
                },
            ],
            OpenProfileIds = [profileId],
            OpenSessions =
            [
                new OpenSessionState
                {
                    Id = sessionId,
                    ProfileId = profileId,
                    Title = RetryExhaustionTitle,
                    IncludeInBroadcast = false,
                },
            ],
            ActiveSessionId = sessionId,
            DockLayout = TerminalDockLayoutNode.Leaf(sessionId),
            ShellPreferences = new ShellPreferences
            {
                ShowStartPage = false,
                ShowToolbar = true,
                ShowMainMenu = true,
                ShowSessionNavigator = false,
                ShowSidebar = false,
                ShowTabCloseButtons = true,
                ConfirmQuitWithOpenSessions = false,
            },
        };
        await new JsonWorkspaceStore(
                Path.Combine(
                    appDirectory,
                    "nmtputty.json"))
            .SaveAsync(document);
    }

    private static async Task<RetryTabAutomationEvidence>
        WaitForRetryTabStateAsync(
            IntPtr mainWindow,
            string expectedStatus,
            string expectedHelpText,
            string? expectedApplicationStatusFragment,
            TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        RetryTabAutomationEvidence? last = null;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                var root = AutomationElement.FromHandle(mainWindow);
                var tab = root.FindFirst(
                    TreeScope.Descendants,
                    new AndCondition(
                        new PropertyCondition(
                            AutomationElement.NameProperty,
                            RetryExhaustionTitle),
                        new PropertyCondition(
                            AutomationElement.ControlTypeProperty,
                            ControlType.ListItem)));
                var status = root.FindFirst(
                    TreeScope.Descendants,
                    new PropertyCondition(
                        AutomationElement.AutomationIdProperty,
                        "ApplicationStatusText"));
                var retry = root.FindFirst(
                    TreeScope.Descendants,
                    new PropertyCondition(
                        AutomationElement.AutomationIdProperty,
                        "RetryFailedSessionButton"));
                if (tab is not null && status is not null)
                {
                    last = new RetryTabAutomationEvidence
                    {
                        ItemStatus = tab.Current.ItemStatus,
                        HelpText = tab.Current.HelpText,
                        ApplicationStatus = status.Current.Name,
                        RetryButtonAutomationId =
                            retry?.Current.AutomationId ?? string.Empty,
                        RetryButtonName =
                            retry?.Current.Name ?? string.Empty,
                        RetryButtonHelpText =
                            retry?.Current.HelpText ?? string.Empty,
                        RetryButtonEnabled =
                            retry?.Current.IsEnabled ?? false,
                    };
                    var applicationStatusMatches =
                        expectedApplicationStatusFragment is null ||
                        last.ApplicationStatus.Contains(
                            expectedApplicationStatusFragment,
                            StringComparison.Ordinal);
                    var retryMatches =
                        expectedApplicationStatusFragment is null ||
                        (last.RetryButtonAutomationId ==
                            "RetryFailedSessionButton" &&
                         last.RetryButtonName == "Retry session" &&
                         last.RetryButtonHelpText ==
                            "Start this failed terminal session again." &&
                         last.RetryButtonEnabled);
                    if (last.ItemStatus == expectedStatus &&
                        last.HelpText.StartsWith(expectedHelpText, StringComparison.Ordinal) &&
                        applicationStatusMatches &&
                        retryMatches)
                    {
                        return last;
                    }
                }
            }
            catch (ElementNotAvailableException)
            {
                // The tab or failure view was being rebuilt; retry its peer.
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            $"The retry tab did not reach status '{expectedStatus}' and " +
            $"help text '{expectedHelpText}'. Last status: " +
            $"'{last?.ItemStatus}', help: '{last?.HelpText}', application: " +
            $"'{last?.ApplicationStatus}'.");
    }

    private static async Task<RetryFixtureLogEntry[]>
        WaitForRetryFixtureLogAsync(
            string path,
            Func<RetryFixtureLogEntry[], bool> condition,
            TimeSpan timeout,
            string failure)
    {
        var deadline = DateTime.UtcNow + timeout;
        RetryFixtureLogEntry[] last = [];
        while (DateTime.UtcNow < deadline)
        {
            last = ReadRetryFixtureLog(path);
            if (condition(last))
            {
                return last;
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            $"{failure} Last log: " +
            $"[{string.Join(", ", last.Select(entry => entry.RawLine))}].");
    }

    private static RetryFixtureLogEntry[] ReadRetryFixtureLog(
        string path)
    {
        if (!File.Exists(path))
        {
            return [];
        }

        try
        {
            return File.ReadAllLines(path)
                .Where(line => !string.IsNullOrWhiteSpace(line))
                .Select(RetryFixtureLogEntry.Parse)
                .ToArray();
        }
        catch (IOException)
        {
            return [];
        }
    }

    private static async Task<int> ReadRetryFixtureCounterAsync(
        string path)
    {
        var text = (await File.ReadAllTextAsync(path)).Trim();
        return int.Parse(
            text,
            NumberStyles.None,
            CultureInfo.InvariantCulture);
    }

    private static bool IsProcessIdAlive(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        catch (Win32Exception)
        {
            return false;
        }
    }
}

internal sealed class RetryExhaustionEvidence
{
    public bool GlobalReconnectEnabled { get; set; }
    public bool UsedIsolatedDesktop { get; set; }

    public bool FoundOnIsolatedDesktop { get; set; }

    public bool FoundOnHarnessDesktop { get; set; }

    public int ApplicationProcessId { get; set; }

    public string MainWindowHandle { get; set; } = string.Empty;

    public string FixtureExecutable { get; set; } = string.Empty;

    public long FixtureExecutableLength { get; set; }

    public string FixtureExecutableSha256 { get; set; } = string.Empty;

    public string FixtureLogPath { get; set; } = string.Empty;

    public string FixtureStatePath { get; set; } = string.Empty;

    public int ConfiguredMaximumAttempts { get; set; }

    public int ConfiguredInitialDelayMilliseconds { get; set; }

    public int InitialProcessId { get; set; }

    public string InitialWindowHandle { get; set; } = string.Empty;

    public NativeWindowEvidence InitialHostedWindow { get; set; } = new();

    public string InitialTabStatus { get; set; } = string.Empty;

    public string InitialTabHelpText { get; set; } = string.Empty;

    public bool InitialProcessInvalidated { get; set; }

    public bool InitialWindowInvalidated { get; set; }

    public int[] ExhaustionInvocationIndices { get; set; } = [];

    public int[] FailedAttemptProcessIds { get; set; } = [];

    public bool FailedAttemptsExited { get; set; }

    public bool NoHostedWindowAfterExhaustion { get; set; }

    public int ExhaustedStateCounter { get; set; }

    public string FailedTabStatus { get; set; } = string.Empty;

    public string FailedTabHelpText { get; set; } = string.Empty;

    public string FailedApplicationStatus { get; set; } = string.Empty;

    public string RetryButtonAutomationId { get; set; } = string.Empty;

    public string RetryButtonName { get; set; } = string.Empty;

    public string RetryButtonHelpText { get; set; } = string.Empty;

    public int RecoveredProcessId { get; set; }

    public string RecoveredWindowHandle { get; set; } = string.Empty;

    public NativeWindowEvidence RecoveredHostedWindow { get; set; } = new();

    public string RecoveredTabStatus { get; set; } = string.Empty;

    public string RecoveredTabHelpText { get; set; } = string.Empty;

    public int RecoveredStateCounter { get; set; }

    public int ApplicationExitCode { get; set; }

    public bool RecoveredProcessInvalidated { get; set; }

    public bool RecoveredWindowInvalidated { get; set; }

    public int[] AllFixtureProcessIds { get; set; } = [];

    public bool AllFixtureProcessesExited { get; set; }

    public bool MainWindowInvalidated { get; set; }
}

internal sealed class RetryTabAutomationEvidence
{
    public string ItemStatus { get; set; } = string.Empty;

    public string HelpText { get; set; } = string.Empty;

    public string ApplicationStatus { get; set; } = string.Empty;

    public string RetryButtonAutomationId { get; set; } = string.Empty;

    public string RetryButtonName { get; set; } = string.Empty;

    public string RetryButtonHelpText { get; set; } = string.Empty;

    public bool RetryButtonEnabled { get; set; }
}

internal sealed record RetryFixtureLogEntry(
    string RawLine,
    int ProcessId,
    string Mode,
    string EventName,
    string Details)
{
    public static RetryFixtureLogEntry Parse(string line)
    {
        var fields = line.Split('|', 5);
        if (fields.Length < 4 ||
            !int.TryParse(
                fields[1],
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var processId))
        {
            throw new InvalidDataException(
                $"Invalid reconnect fixture log line: {line}");
        }

        return new RetryFixtureLogEntry(
            line,
            processId,
            fields[2],
            fields[3],
            fields.Length == 5 ? fields[4] : string.Empty);
    }

    public int DetailInt(string name)
    {
        foreach (var pair in Details.Split(
                     ';',
                     StringSplitOptions.RemoveEmptyEntries |
                     StringSplitOptions.TrimEntries))
        {
            var separator = pair.IndexOf('=');
            if (separator <= 0 ||
                !pair.AsSpan(0, separator).Equals(
                    name,
                    StringComparison.Ordinal))
            {
                continue;
            }

            if (int.TryParse(
                    pair.AsSpan(separator + 1),
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out var value))
            {
                return value;
            }
        }

        return int.MinValue;
    }
}
