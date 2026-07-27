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
    private const string RenameProfileName = "Rename Profile";
    private const string RenameAlphaOriginal = "Rename Alpha";
    private const string RenameAlphaChanged = "Alpha Renamed";
    private const string RenameBetaTitle = "Rename Beta";

    private static async Task<TabRenameEvidence> ExerciseTabRenameAsync(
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
        var profileId = Guid.NewGuid();
        var alphaSessionId = Guid.NewGuid();
        var betaSessionId = Guid.NewGuid();
        await WriteTabRenameWorkspaceAsync(
            appDirectory,
            puttyPath,
            port,
            profileId,
            alphaSessionId,
            betaSessionId);

        return await RunOnDesktopStaThreadAsync(
            desktop,
            () => RunTabRenameLifecycleAsync(
                desktop,
                harnessDesktop,
                desktopName,
                appPath,
                appDirectory,
                profileId,
                alphaSessionId,
                betaSessionId,
                appIdentities,
                puttyIdentities));
    }

    private static async Task<TabRenameEvidence>
        RunTabRenameLifecycleAsync(
            IntPtr desktop,
            IntPtr harnessDesktop,
            string desktopName,
            string appPath,
            string appDirectory,
            Guid profileId,
            Guid alphaSessionId,
            Guid betaSessionId,
            IDictionary<int, ProcessIdentity> appIdentities,
            IDictionary<int, ProcessIdentity> puttyIdentities)
    {
        if (NativeMethods.GetThreadDesktop(
                NativeMethods.GetCurrentThreadId()) != desktop)
        {
            throw new InvalidOperationException(
                "The tab-rename UI Automation worker is not on the " +
                "isolated desktop.");
        }

        var workspacePath = Path.Combine(appDirectory, "nmtputty.json");
        var evidence = new TabRenameEvidence
        {
            UsedIsolatedDesktop = true,
            ProfileId = profileId,
            AlphaSessionId = alphaSessionId,
            BetaSessionId = betaSessionId,
            InitialProfileName = RenameProfileName,
            InitialTitles = [RenameAlphaOriginal, RenameBetaTitle],
            ExpectedTitles = [RenameAlphaChanged, RenameBetaTitle],
        };

        var initialDocument = await new JsonWorkspaceStore(workspacePath)
            .LoadAsync();
        RequireTabRenameWorkspace(
            initialDocument,
            profileId,
            alphaSessionId,
            betaSessionId,
            RenameAlphaOriginal,
            betaSessionId,
            "initial");

        var firstRun = await RunTabRenameApplicationAsync(
            desktop,
            harnessDesktop,
            desktopName,
            appPath,
            appDirectory,
            appIdentities,
            puttyIdentities,
            "rename",
            async (app, mainWindow) =>
            {
                var alpha = await WaitForAutomationElementAsync(
                    mainWindow,
                    RenameAlphaOriginal,
                    ControlType.ListItem,
                    LaunchTimeout);
                SelectAutomationElement(alpha);

                var rename = await WaitForAutomationElementByIdAsync(
                    mainWindow,
                    "RenameSessionButton",
                    ControlType.Button,
                    LaunchTimeout);
                evidence.RenameMenuName = rename.Current.Name;
                evidence.RenameMenuHelpText = rename.Current.HelpText;
                InvokeAutomationElement(rename);

                var dialog = await WaitForOwnedDialogAsync(
                    desktop,
                    app.Id,
                    mainWindow,
                    "Rename session tab",
                    LaunchTimeout);
                evidence.DialogHandle = NativeMethods.FormatHandle(dialog);
                var titleBox = await WaitForAutomationElementByIdAsync(
                    dialog,
                    "SessionTitleTextBox",
                    ControlType.Edit,
                    LaunchTimeout);
                evidence.TitleFieldName = titleBox.Current.Name;
                evidence.TitleFieldHelpText = titleBox.Current.HelpText;
                await SetAutomationValueByIdAsync(
                    dialog,
                    "SessionTitleTextBox",
                    RenameAlphaChanged,
                    LaunchTimeout);
                var save = await WaitForAutomationElementByIdAsync(
                    dialog,
                    "SessionTitleSaveButton",
                    ControlType.Button,
                    LaunchTimeout);
                evidence.SaveButtonName = save.Current.Name;
                InvokeAutomationElement(save);

                await WaitForConditionAsync(
                    () => !NativeMethods.IsWindow(dialog),
                    LaunchTimeout,
                    "The tab-rename dialog did not close after Rename.");
                _ = await WaitForAutomationElementAsync(
                    mainWindow,
                    RenameAlphaChanged,
                    ControlType.ListItem,
                    LaunchTimeout);
                _ = await WaitForAutomationElementAsync(
                    mainWindow,
                    RenameBetaTitle,
                    ControlType.ListItem,
                    LaunchTimeout);
                await WaitForPersistedTabRenameAsync(
                    workspacePath,
                    profileId,
                    alphaSessionId,
                    betaSessionId,
                    LaunchTimeout);
                evidence.PersistedBeforeExit = true;
            });
        evidence.FirstApplicationProcessId =
            firstRun.ApplicationProcessId;
        evidence.FirstMainWindowHandle = firstRun.MainWindowHandle;
        evidence.FirstTerminalProcessIds =
            firstRun.TerminalProcessIds;
        evidence.FirstTerminalWindowHandles =
            firstRun.TerminalWindowHandles;
        evidence.FirstApplicationExitCode =
            firstRun.ApplicationExitCode;

        var afterQuit = await new JsonWorkspaceStore(workspacePath)
            .LoadAsync();
        RequireTabRenameWorkspace(
            afterQuit,
            profileId,
            alphaSessionId,
            betaSessionId,
            RenameAlphaChanged,
            alphaSessionId,
            "after quit");
        evidence.ProfileNameAfterQuit =
            afterQuit.Profiles.Single().Name;
        evidence.TitlesAfterQuit = afterQuit.OpenSessions
            .Select(session => session.Title)
            .ToArray();
        evidence.SessionIdsAfterQuit = afterQuit.OpenSessions
            .Select(session => session.Id)
            .ToArray();

        var restart = await RunTabRenameApplicationAsync(
            desktop,
            harnessDesktop,
            desktopName,
            appPath,
            appDirectory,
            appIdentities,
            puttyIdentities,
            "restart",
            async (ignoredApp, mainWindow) =>
            {
                _ = await WaitForAutomationElementAsync(
                    mainWindow,
                    RenameAlphaChanged,
                    ControlType.ListItem,
                    LaunchTimeout);
                _ = await WaitForAutomationElementAsync(
                    mainWindow,
                    RenameBetaTitle,
                    ControlType.ListItem,
                    LaunchTimeout);
                if (FindAutomationElement(
                        mainWindow,
                        RenameAlphaOriginal,
                        ControlType.ListItem) is not null)
                {
                    throw new InvalidOperationException(
                        "The original Alpha tab title returned after restart.");
                }

                evidence.RestoredAccessibleTitles = true;
            });
        evidence.RestartApplicationProcessId =
            restart.ApplicationProcessId;
        evidence.RestartMainWindowHandle = restart.MainWindowHandle;
        evidence.RestartTerminalProcessIds =
            restart.TerminalProcessIds;
        evidence.RestartTerminalWindowHandles =
            restart.TerminalWindowHandles;
        evidence.RestartApplicationExitCode =
            restart.ApplicationExitCode;
        evidence.FreshTerminalGeneration =
            !evidence.FirstTerminalProcessIds
                .Intersect(evidence.RestartTerminalProcessIds)
                .Any();

        var finalDocument = await new JsonWorkspaceStore(workspacePath)
            .LoadAsync();
        RequireTabRenameWorkspace(
            finalDocument,
            profileId,
            alphaSessionId,
            betaSessionId,
            RenameAlphaChanged,
            alphaSessionId,
            "after restart");
        evidence.FinalProfileName =
            finalDocument.Profiles.Single().Name;
        evidence.FinalTitles = finalDocument.OpenSessions
            .Select(session => session.Title)
            .ToArray();
        evidence.FinalSessionIds = finalDocument.OpenSessions
            .Select(session => session.Id)
            .ToArray();
        evidence.ProfileNameUnchanged =
            evidence.FinalProfileName == RenameProfileName;
        evidence.StableSessionIdentity =
            evidence.FinalSessionIds.SequenceEqual(
                [alphaSessionId, betaSessionId]);
        evidence.IndependentTitlesPreserved =
            evidence.FinalTitles.SequenceEqual(
                [RenameAlphaChanged, RenameBetaTitle]);
        if (!evidence.FreshTerminalGeneration ||
            !evidence.ProfileNameUnchanged ||
            !evidence.StableSessionIdentity ||
            !evidence.IndependentTitlesPreserved)
        {
            throw new InvalidOperationException(
                "The renamed tab did not preserve independent title, " +
                "profile, session-identity, and fresh-restart semantics.");
        }

        return evidence;
    }

    private static async Task<TabRenameApplicationRunEvidence>
        RunTabRenameApplicationAsync(
            IntPtr desktop,
            IntPtr harnessDesktop,
            string desktopName,
            string appPath,
            string appDirectory,
            IDictionary<int, ProcessIdentity> appIdentities,
            IDictionary<int, ProcessIdentity> puttyIdentities,
            string stage,
            Func<Process, IntPtr, Task> exercise)
    {
        var launched = NativeMethods.StartOnDesktop(
            appPath,
            appDirectory,
            desktopName);
        using var app = Process.GetProcessById(launched.ProcessId);
        appIdentities[app.Id] = ProcessIdentity.Capture(app);
        var run = new TabRenameApplicationRunEvidence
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
                $"The {stage} tab-rename application escaped its " +
                "isolated desktop.");
        }

        var hosted = await WaitForHostedPuttyAsync(
            app,
            mainWindow,
            expectedCount: 2,
            LaunchTimeout);
        run.TerminalProcessIds = hosted
            .Select(window => window.ProcessId)
            .Order()
            .ToArray();
        run.TerminalWindowHandles = hosted
            .Select(window => NativeMethods.FormatHandle(window.Handle))
            .ToArray();
        foreach (var processId in run.TerminalProcessIds)
        {
            using var process = Process.GetProcessById(processId);
            puttyIdentities[processId] = ProcessIdentity.Capture(process);
        }

        await exercise(app, mainWindow);
        var terminalIdentities = run.TerminalProcessIds
            .Select(processId => puttyIdentities[processId])
            .ToArray();
        var terminalHandles = hosted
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
                $"Could not close the {stage} tab-rename application.");
        }

        if (!await WaitForExitAsync(app, TimeSpan.FromSeconds(30)) ||
            app.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"The {stage} tab-rename application did not close " +
                "normally.");
        }

        run.ApplicationExitCode = app.ExitCode;
        await WaitForConditionAsync(
            () => terminalIdentities.All(identity =>
                !ProcessIdentity.IsAlive(identity)),
            LaunchTimeout,
            $"A {stage} tab-rename terminal process survived app exit.");
        await WaitForConditionAsync(
            () => terminalHandles.All(handle =>
                !NativeMethods.IsWindow(handle)),
            LaunchTimeout,
            $"A {stage} tab-rename terminal HWND survived app exit.");
        foreach (var processId in run.TerminalProcessIds)
        {
            puttyIdentities.Remove(processId);
        }

        appIdentities.Remove(app.Id);
        return run;
    }

    private static async Task WriteTabRenameWorkspaceAsync(
        string appDirectory,
        string puttyPath,
        int port,
        Guid profileId,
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
                ConfirmBeforeClosingSessions = false,
                CloseTabsOnNormalExit = false,
                CloseTabsOnUnexpectedExit = false,
                FollowTerminalWindowTitle = false,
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
                    Name = RenameProfileName,
                    Host = "127.0.0.1",
                    Protocol = ConnectionProtocol.Raw,
                    Port = port,
                },
            ],
            OpenProfileIds = [profileId, profileId],
            OpenSessions =
            [
                new OpenSessionState
                {
                    Id = alphaSessionId,
                    ProfileId = profileId,
                    Title = RenameAlphaOriginal,
                },
                new OpenSessionState
                {
                    Id = betaSessionId,
                    ProfileId = profileId,
                    Title = RenameBetaTitle,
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
                ConfirmQuitWithOpenSessions = false,
            },
        };
        await new JsonWorkspaceStore(
                Path.Combine(appDirectory, "nmtputty.json"))
            .SaveAsync(document);
    }

    private static async Task WaitForPersistedTabRenameAsync(
        string workspacePath,
        Guid profileId,
        Guid alphaSessionId,
        Guid betaSessionId,
        TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                var document = await new JsonWorkspaceStore(workspacePath)
                    .LoadAsync();
                if (TabRenameWorkspaceMatches(
                        document,
                        profileId,
                        alphaSessionId,
                        betaSessionId,
                        RenameAlphaChanged,
                        alphaSessionId))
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
            "The renamed tab title was not persisted before app exit.");
    }

    private static void RequireTabRenameWorkspace(
        WorkspaceDocument document,
        Guid profileId,
        Guid alphaSessionId,
        Guid betaSessionId,
        string alphaTitle,
        Guid activeSessionId,
        string stage)
    {
        if (!TabRenameWorkspaceMatches(
                document,
                profileId,
                alphaSessionId,
                betaSessionId,
                alphaTitle,
                activeSessionId))
        {
            throw new InvalidOperationException(
                $"The tab-rename workspace was inconsistent {stage}.");
        }
    }

    private static bool TabRenameWorkspaceMatches(
        WorkspaceDocument document,
        Guid profileId,
        Guid alphaSessionId,
        Guid betaSessionId,
        string alphaTitle,
        Guid activeSessionId)
    {
        return document.Profiles.Count == 1 &&
               document.Profiles[0].Id == profileId &&
               document.Profiles[0].Name == RenameProfileName &&
               document.OpenSessions
                   .Select(session => session.Id)
                   .SequenceEqual([alphaSessionId, betaSessionId]) &&
               document.OpenSessions.All(session =>
                   session.ProfileId == profileId) &&
               document.OpenSessions
                   .Select(session => session.Title)
                   .SequenceEqual([alphaTitle, RenameBetaTitle]) &&
               document.ActiveSessionId == activeSessionId;
    }
}

internal sealed class TabRenameEvidence
{
    public bool UsedIsolatedDesktop { get; set; }

    public Guid ProfileId { get; set; }

    public Guid AlphaSessionId { get; set; }

    public Guid BetaSessionId { get; set; }

    public string InitialProfileName { get; set; } = string.Empty;

    public string[] InitialTitles { get; set; } = [];

    public string[] ExpectedTitles { get; set; } = [];

    public string RenameMenuName { get; set; } = string.Empty;

    public string RenameMenuHelpText { get; set; } = string.Empty;

    public string DialogHandle { get; set; } = string.Empty;

    public string TitleFieldName { get; set; } = string.Empty;

    public string TitleFieldHelpText { get; set; } = string.Empty;

    public string SaveButtonName { get; set; } = string.Empty;

    public bool PersistedBeforeExit { get; set; }

    public int FirstApplicationProcessId { get; set; }

    public string FirstMainWindowHandle { get; set; } = string.Empty;

    public int[] FirstTerminalProcessIds { get; set; } = [];

    public string[] FirstTerminalWindowHandles { get; set; } = [];

    public int? FirstApplicationExitCode { get; set; }

    public string ProfileNameAfterQuit { get; set; } = string.Empty;

    public string[] TitlesAfterQuit { get; set; } = [];

    public Guid[] SessionIdsAfterQuit { get; set; } = [];

    public int RestartApplicationProcessId { get; set; }

    public string RestartMainWindowHandle { get; set; } = string.Empty;

    public int[] RestartTerminalProcessIds { get; set; } = [];

    public string[] RestartTerminalWindowHandles { get; set; } = [];

    public int? RestartApplicationExitCode { get; set; }

    public bool RestoredAccessibleTitles { get; set; }

    public bool FreshTerminalGeneration { get; set; }

    public string FinalProfileName { get; set; } = string.Empty;

    public string[] FinalTitles { get; set; } = [];

    public Guid[] FinalSessionIds { get; set; } = [];

    public bool ProfileNameUnchanged { get; set; }

    public bool StableSessionIdentity { get; set; }

    public bool IndependentTitlesPreserved { get; set; }
}

internal sealed class TabRenameApplicationRunEvidence
{
    public string Stage { get; set; } = string.Empty;

    public int ApplicationProcessId { get; set; }

    public string MainWindowHandle { get; set; } = string.Empty;

    public bool FoundOnIsolatedDesktop { get; set; }

    public bool FoundOnHarnessDesktop { get; set; }

    public int[] TerminalProcessIds { get; set; } = [];

    public string[] TerminalWindowHandles { get; set; } = [];

    public int? ApplicationExitCode { get; set; }
}
