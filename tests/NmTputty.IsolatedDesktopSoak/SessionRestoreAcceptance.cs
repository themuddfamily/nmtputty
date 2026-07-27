using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using NmTputty.Core.Models;
using NmTputty.Core.Services;

namespace NmTputty.IsolatedDesktopSoak;

internal static partial class Program
{
    private const int SessionRestoreLayoutKind = 2;

    private static readonly string[] SessionRestoreProfileNames =
    [
        "Restore Profile Alpha",
        "Restore Profile Beta",
        "Restore Profile Gamma",
    ];

    private static readonly string[] SessionRestoreTitles =
    [
        "Beta Custom",
        "Gamma Custom",
        "Alpha Custom",
    ];

    private static readonly bool[] SessionRestoreBroadcastChoices =
    [
        false,
        true,
        false,
    ];

    private static async Task<SessionRestoreEvidence>
        ExerciseSessionRestoreAsync(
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
        var profileIds = Enumerable.Range(0, SessionCount)
            .Select(_ => Guid.NewGuid())
            .ToArray();
        var sourceSessionIds = Enumerable.Range(0, SessionCount)
            .Select(_ => Guid.NewGuid())
            .ToArray();
        Guid[] sessionIds =
        [
            sourceSessionIds[1],
            sourceSessionIds[2],
            sourceSessionIds[0],
        ];
        Guid[] sessionProfileIds =
        [
            profileIds[1],
            profileIds[2],
            profileIds[0],
        ];
        var activeSessionId = sessionIds[1];
        var expectedDockLayout =
            DockLayoutFactory.Create(SessionRestoreLayoutKind, sessionIds);
        await WriteSessionRestoreWorkspaceAsync(
            appDirectory,
            puttyPath,
            port,
            profileIds,
            sessionIds,
            sessionProfileIds,
            activeSessionId,
            expectedDockLayout);

        return await RunOnDesktopStaThreadAsync(
            desktop,
            () => RunSessionRestoreLifecycleAsync(
                desktop,
                harnessDesktop,
                desktopName,
                appPath,
                appDirectory,
                profileIds,
                sessionIds,
                sessionProfileIds,
                activeSessionId,
                expectedDockLayout,
                appIdentities,
                puttyIdentities));
    }

    private static async Task<SessionRestoreEvidence>
        RunSessionRestoreLifecycleAsync(
            IntPtr desktop,
            IntPtr harnessDesktop,
            string desktopName,
            string appPath,
            string appDirectory,
            Guid[] profileIds,
            Guid[] sessionIds,
            Guid[] sessionProfileIds,
            Guid activeSessionId,
            TerminalDockLayoutNode expectedDockLayout,
            IDictionary<int, ProcessIdentity> appIdentities,
            IDictionary<int, ProcessIdentity> puttyIdentities)
    {
        if (NativeMethods.GetThreadDesktop(
                NativeMethods.GetCurrentThreadId()) != desktop)
        {
            throw new InvalidOperationException(
                "The session-restore UI Automation worker is not on the " +
                "isolated desktop.");
        }

        var workspacePath = Path.Combine(appDirectory, "nmtputty.json");
        var expectedRatios =
            DockLayoutFactory.Ratios(SessionRestoreLayoutKind);
        var evidence = new SessionRestoreEvidence
        {
            UsedIsolatedDesktop = true,
            ProfileIds = profileIds,
            SessionIds = sessionIds,
            SessionProfileIds = sessionProfileIds,
            Titles = SessionRestoreTitles,
            BroadcastChoices = SessionRestoreBroadcastChoices,
            ActiveSessionId = activeSessionId,
            Layout = DockLayoutFactory.Name(SessionRestoreLayoutKind),
            ExpectedRootRatio = expectedRatios.Root,
            ExpectedNestedRatio = expectedRatios.Nested,
        };
        var initial = await new JsonWorkspaceStore(workspacePath)
            .LoadAsync();
        RequireSessionRestoreWorkspace(
            initial,
            profileIds,
            sessionIds,
            sessionProfileIds,
            activeSessionId,
            expectedDockLayout,
            "initial");

        evidence.FirstRun = await RunSessionRestoreApplicationAsync(
            desktop,
            harnessDesktop,
            desktopName,
            appPath,
            appDirectory,
            workspacePath,
            profileIds,
            sessionIds,
            sessionProfileIds,
            activeSessionId,
            expectedDockLayout,
            appIdentities,
            puttyIdentities,
            "initial restore");
        evidence.AfterFirstQuit = CaptureSessionRestoreWorkspaceEvidence(
            await new JsonWorkspaceStore(workspacePath).LoadAsync(),
            profileIds,
            sessionIds,
            sessionProfileIds,
            activeSessionId,
            expectedDockLayout,
            "after first quit");

        evidence.RestartRun = await RunSessionRestoreApplicationAsync(
            desktop,
            harnessDesktop,
            desktopName,
            appPath,
            appDirectory,
            workspacePath,
            profileIds,
            sessionIds,
            sessionProfileIds,
            activeSessionId,
            expectedDockLayout,
            appIdentities,
            puttyIdentities,
            "fresh restart");
        evidence.FinalWorkspace = CaptureSessionRestoreWorkspaceEvidence(
            await new JsonWorkspaceStore(workspacePath).LoadAsync(),
            profileIds,
            sessionIds,
            sessionProfileIds,
            activeSessionId,
            expectedDockLayout,
            "after fresh restart");

        evidence.FreshApplicationGeneration =
            evidence.FirstRun.ApplicationProcessId !=
            evidence.RestartRun.ApplicationProcessId;
        evidence.FreshTerminalGeneration =
            !evidence.FirstRun.TerminalProcessIds
                .Intersect(evidence.RestartRun.TerminalProcessIds)
                .Any();
        evidence.StableIdentityTitleOrder =
            evidence.AfterFirstQuit.SessionIds.SequenceEqual(sessionIds) &&
            evidence.AfterFirstQuit.Titles.SequenceEqual(
                SessionRestoreTitles) &&
            evidence.FinalWorkspace.SessionIds.SequenceEqual(sessionIds) &&
            evidence.FinalWorkspace.Titles.SequenceEqual(
                SessionRestoreTitles);
        evidence.StableActiveSelection =
            evidence.FirstRun.SelectedTitle ==
            SessionRestoreTitles[1] &&
            evidence.RestartRun.SelectedTitle ==
            SessionRestoreTitles[1] &&
            evidence.FinalWorkspace.ActiveSessionId == activeSessionId;
        evidence.StableBroadcastChoices =
            evidence.FinalWorkspace.BroadcastChoices.SequenceEqual(
                SessionRestoreBroadcastChoices);
        evidence.StableDockLayout =
            evidence.FirstRun.RenderedRootRatio is { } firstRoot &&
            evidence.FirstRun.RenderedNestedRatio is { } firstNested &&
            evidence.RestartRun.RenderedRootRatio is { } restartRoot &&
            evidence.RestartRun.RenderedNestedRatio is { } restartNested &&
            Math.Abs(firstRoot - expectedRatios.Root) <= 0.04 &&
            Math.Abs(firstNested - expectedRatios.Nested) <= 0.04 &&
            Math.Abs(restartRoot - expectedRatios.Root) <= 0.04 &&
            Math.Abs(restartNested - expectedRatios.Nested) <= 0.04 &&
            evidence.FinalWorkspace.DockLayoutMatches;
        if (!evidence.FreshApplicationGeneration ||
            !evidence.FreshTerminalGeneration ||
            !evidence.StableIdentityTitleOrder ||
            !evidence.StableActiveSelection ||
            !evidence.StableBroadcastChoices ||
            !evidence.StableDockLayout)
        {
            throw new InvalidOperationException(
                "The complete session-state contract did not survive a " +
                "fresh application and terminal restart.");
        }

        return evidence;
    }

    private static async Task<SessionRestoreRunEvidence>
        RunSessionRestoreApplicationAsync(
            IntPtr desktop,
            IntPtr harnessDesktop,
            string desktopName,
            string appPath,
            string appDirectory,
            string workspacePath,
            Guid[] profileIds,
            Guid[] sessionIds,
            Guid[] sessionProfileIds,
            Guid activeSessionId,
            TerminalDockLayoutNode expectedDockLayout,
            IDictionary<int, ProcessIdentity> appIdentities,
            IDictionary<int, ProcessIdentity> puttyIdentities,
            string stage)
    {
        var launched = NativeMethods.StartOnDesktop(
            appPath,
            appDirectory,
            desktopName);
        using var app = Process.GetProcessById(launched.ProcessId);
        appIdentities[app.Id] = ProcessIdentity.Capture(app);
        var run = new SessionRestoreRunEvidence
        {
            Stage = stage,
            ApplicationProcessId = app.Id,
        };
        var mainWindow = await WaitForMainWindowAsync(
            desktop,
            app,
            LaunchTimeout);
        run.MainWindowHandle = NativeMethods.FormatHandle(mainWindow);
        run.FoundOnIsolatedDesktop =
            NativeMethods.EnumerateDesktopWindows(desktop)
                .Contains(mainWindow);
        run.FoundOnHarnessDesktop =
            NativeMethods.EnumerateDesktopWindows(harnessDesktop)
                .Contains(mainWindow);
        if (!run.FoundOnIsolatedDesktop || run.FoundOnHarnessDesktop)
        {
            throw new InvalidOperationException(
                $"The {stage} session-restore application escaped its " +
                "isolated desktop.");
        }

        var hosted = await WaitForHostedPuttyAsync(
            app,
            mainWindow,
            SessionCount,
            LaunchTimeout);
        var ordered = hosted
            .OrderBy(window =>
                ParseFixtureConnectionIndex(window.Title))
            .ThenBy(window => window.ProcessId)
            .ToArray();
        var slotPids = ordered
            .Select(window => window.ProcessId)
            .ToArray();
        foreach (var processId in slotPids)
        {
            using var process = Process.GetProcessById(processId);
            puttyIdentities[processId] =
                ProcessIdentity.Capture(process);
        }

        var expectedRatios =
            DockLayoutFactory.Ratios(SessionRestoreLayoutKind);
        var rendered = await WaitForRenderedLayoutAsync(
            app,
            mainWindow,
            slotPids,
            SessionRestoreLayoutKind,
            LaunchTimeout,
            expectedRatios);
        var renderedRatios = ValidateRenderedLayout(
            mainWindow,
            rendered,
            slotPids,
            SessionRestoreLayoutKind,
            expectedRatios);
        run.TerminalProcessIds = slotPids;
        run.TerminalWindowHandles = rendered
            .Select(window => NativeMethods.FormatHandle(window.Handle))
            .ToArray();
        run.RenderedRootRatio = renderedRatios.Root;
        run.RenderedNestedRatio = renderedRatios.Nested;

        var tabList = await WaitForAutomationElementByIdAsync(
            mainWindow,
            "SessionTabList",
            ControlType.List,
            LaunchTimeout);
        run.TabListName = tabList.Current.Name;
        run.TabListHelpText = tabList.Current.HelpText;
        var tabItems = tabList.FindAll(
                TreeScope.Children,
                new PropertyCondition(
                    AutomationElement.ControlTypeProperty,
                    ControlType.ListItem))
            .Cast<AutomationElement>()
            .ToArray();
        run.VisibleTitleOrder = tabItems
            .Select(item => item.Current.Name)
            .ToArray();
        run.SelectedTitle = ReadSelectedAutomationItemNames(tabList)
            .SingleOrDefault() ?? string.Empty;
        if (!run.VisibleTitleOrder.SequenceEqual(SessionRestoreTitles) ||
            run.SelectedTitle != SessionRestoreTitles[1])
        {
            throw new InvalidOperationException(
                $"The {stage} accessible tab order or active selection " +
                "did not match the persisted session state.");
        }

        run.LiveWorkspace = CaptureSessionRestoreWorkspaceEvidence(
            await new JsonWorkspaceStore(workspacePath).LoadAsync(),
            profileIds,
            sessionIds,
            sessionProfileIds,
            activeSessionId,
            expectedDockLayout,
            $"during {stage}");
        var terminalIdentities = slotPids
            .Select(processId => puttyIdentities[processId])
            .ToArray();
        var terminalHandles = rendered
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
                $"Could not close the {stage} session-restore application.");
        }

        if (!await WaitForExitAsync(app, TimeSpan.FromSeconds(30)) ||
            app.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"The {stage} session-restore application did not close " +
                "normally.");
        }

        run.ApplicationExitCode = app.ExitCode;
        await WaitForConditionAsync(
            () => terminalIdentities.All(identity =>
                !ProcessIdentity.IsAlive(identity)),
            LaunchTimeout,
            $"A {stage} session-restore terminal process survived app exit.");
        await WaitForConditionAsync(
            () => terminalHandles.All(handle =>
                !NativeMethods.IsWindow(handle)),
            LaunchTimeout,
            $"A {stage} session-restore terminal HWND survived app exit.");
        run.InvalidatedTerminalProcessCount =
            terminalIdentities.Length;
        run.InvalidatedTerminalWindowCount =
            terminalHandles.Length;
        foreach (var processId in slotPids)
        {
            puttyIdentities.Remove(processId);
        }

        appIdentities.Remove(app.Id);
        return run;
    }

    private static async Task WriteSessionRestoreWorkspaceAsync(
        string appDirectory,
        string puttyPath,
        int port,
        Guid[] profileIds,
        Guid[] sessionIds,
        Guid[] sessionProfileIds,
        Guid activeSessionId,
        TerminalDockLayoutNode dockLayout)
    {
        var profiles = profileIds
            .Select((id, index) => new ConnectionProfile
            {
                Id = id,
                Name = SessionRestoreProfileNames[index],
                Host = "127.0.0.1",
                Protocol = ConnectionProtocol.Raw,
                Port = port,
            })
            .ToList();
        var sessions = sessionIds
            .Select((id, index) => new OpenSessionState
            {
                Id = id,
                ProfileId = sessionProfileIds[index],
                Title = SessionRestoreTitles[index],
                IncludeInBroadcast =
                    SessionRestoreBroadcastChoices[index],
            })
            .ToList();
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
                WindowWidth = 1280,
                WindowHeight = 800,
                ShowServerTree = false,
            },
            Profiles = profiles,
            OpenProfileIds = sessionProfileIds.ToList(),
            OpenSessions = sessions,
            ActiveSessionId = activeSessionId,
            DockLayout = dockLayout.Copy(),
            ShellPreferences = new ShellPreferences
            {
                ShowStartPage = false,
                ShowToolbar = false,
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

    private static SessionRestoreWorkspaceEvidence
        CaptureSessionRestoreWorkspaceEvidence(
            WorkspaceDocument document,
            Guid[] profileIds,
            Guid[] sessionIds,
            Guid[] sessionProfileIds,
            Guid activeSessionId,
            TerminalDockLayoutNode expectedDockLayout,
            string stage)
    {
        RequireSessionRestoreWorkspace(
            document,
            profileIds,
            sessionIds,
            sessionProfileIds,
            activeSessionId,
            expectedDockLayout,
            stage);
        var ratios = DockLayoutFactory.ReadRatios(
            document.DockLayout,
            SessionRestoreLayoutKind);
        return new SessionRestoreWorkspaceEvidence
        {
            Stage = stage,
            ProfileIds = document.Profiles
                .Select(profile => profile.Id)
                .ToArray(),
            SessionIds = document.OpenSessions
                .Select(session => session.Id)
                .ToArray(),
            SessionProfileIds = document.OpenSessions
                .Select(session => session.ProfileId)
                .ToArray(),
            Titles = document.OpenSessions
                .Select(session => session.Title)
                .ToArray(),
            BroadcastChoices = document.OpenSessions
                .Select(session => session.IncludeInBroadcast)
                .ToArray(),
            ActiveSessionId = document.ActiveSessionId,
            TerminalLayout = document.Settings.TerminalLayout.ToString(),
            RootRatio = ratios.Root,
            NestedRatio = ratios.Nested,
            DockLayoutMatches = true,
        };
    }

    private static void RequireSessionRestoreWorkspace(
        WorkspaceDocument document,
        Guid[] profileIds,
        Guid[] sessionIds,
        Guid[] sessionProfileIds,
        Guid activeSessionId,
        TerminalDockLayoutNode expectedDockLayout,
        string stage)
    {
        if (!document.Profiles
                .Select(profile => profile.Id)
                .SequenceEqual(profileIds) ||
            !document.OpenProfileIds.SequenceEqual(sessionProfileIds) ||
            !document.OpenSessions
                .Select(session => session.Id)
                .SequenceEqual(sessionIds) ||
            !document.OpenSessions
                .Select(session => session.ProfileId)
                .SequenceEqual(sessionProfileIds) ||
            !document.OpenSessions
                .Select(session => session.Title)
                .SequenceEqual(SessionRestoreTitles) ||
            !document.OpenSessions
                .Select(session => session.IncludeInBroadcast)
                .SequenceEqual(SessionRestoreBroadcastChoices) ||
            document.ActiveSessionId != activeSessionId ||
            document.Settings.TerminalLayout !=
            TerminalLayoutMode.Docked ||
            !DockLayoutsEqual(
                document.DockLayout,
                expectedDockLayout))
        {
            throw new InvalidOperationException(
                $"The complete persisted session state was inconsistent " +
                $"{stage}.");
        }
    }

}

internal sealed class SessionRestoreEvidence
{
    public bool UsedIsolatedDesktop { get; set; }

    public Guid[] ProfileIds { get; set; } = [];

    public Guid[] SessionIds { get; set; } = [];

    public Guid[] SessionProfileIds { get; set; } = [];

    public string[] Titles { get; set; } = [];

    public bool[] BroadcastChoices { get; set; } = [];

    public Guid ActiveSessionId { get; set; }

    public string Layout { get; set; } = string.Empty;

    public double ExpectedRootRatio { get; set; }

    public double ExpectedNestedRatio { get; set; }

    public SessionRestoreRunEvidence FirstRun { get; set; } = new();

    public SessionRestoreWorkspaceEvidence AfterFirstQuit { get; set; } =
        new();

    public SessionRestoreRunEvidence RestartRun { get; set; } = new();

    public SessionRestoreWorkspaceEvidence FinalWorkspace { get; set; } =
        new();

    public bool FreshApplicationGeneration { get; set; }

    public bool FreshTerminalGeneration { get; set; }

    public bool StableIdentityTitleOrder { get; set; }

    public bool StableActiveSelection { get; set; }

    public bool StableBroadcastChoices { get; set; }

    public bool StableDockLayout { get; set; }
}

internal sealed class SessionRestoreRunEvidence
{
    public string Stage { get; set; } = string.Empty;

    public int ApplicationProcessId { get; set; }

    public string MainWindowHandle { get; set; } = string.Empty;

    public bool FoundOnIsolatedDesktop { get; set; }

    public bool FoundOnHarnessDesktop { get; set; }

    public string TabListName { get; set; } = string.Empty;

    public string TabListHelpText { get; set; } = string.Empty;

    public string[] VisibleTitleOrder { get; set; } = [];

    public string SelectedTitle { get; set; } = string.Empty;

    public int[] TerminalProcessIds { get; set; } = [];

    public string[] TerminalWindowHandles { get; set; } = [];

    public double? RenderedRootRatio { get; set; }

    public double? RenderedNestedRatio { get; set; }

    public SessionRestoreWorkspaceEvidence LiveWorkspace { get; set; } =
        new();

    public int? ApplicationExitCode { get; set; }

    public int InvalidatedTerminalProcessCount { get; set; }

    public int InvalidatedTerminalWindowCount { get; set; }
}

internal sealed class SessionRestoreWorkspaceEvidence
{
    public string Stage { get; set; } = string.Empty;

    public Guid[] ProfileIds { get; set; } = [];

    public Guid[] SessionIds { get; set; } = [];

    public Guid[] SessionProfileIds { get; set; } = [];

    public string[] Titles { get; set; } = [];

    public bool[] BroadcastChoices { get; set; } = [];

    public Guid? ActiveSessionId { get; set; }

    public string TerminalLayout { get; set; } = string.Empty;

    public double RootRatio { get; set; }

    public double NestedRatio { get; set; }

    public bool DockLayoutMatches { get; set; }
}
