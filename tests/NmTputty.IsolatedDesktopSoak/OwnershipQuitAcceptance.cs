using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows.Automation;
using Microsoft.Win32;
using NmTputty.Core.Models;
using NmTputty.Core.Services;

namespace NmTputty.IsolatedDesktopSoak;

internal static partial class Program
{
    private const string OwnershipAlphaTitle = "Ownership Alpha";
    private const string OwnershipBetaTitle = "Ownership Beta";

    private static async Task<OwnershipQuitEvidence>
        ExerciseOwnershipQuitAsync(
            IntPtr desktop,
            IntPtr harnessDesktop,
            string desktopName,
            string appPath,
            string appDirectory,
            string puttyPath,
            int port,
            string aggregateTranscriptPath,
            int firstConnectionIndex,
            IDictionary<int, ProcessIdentity> appIdentities,
            IDictionary<int, ProcessIdentity> puttyIdentities)
    {
        var puttySessionName =
            $"NMTOwnership{Guid.NewGuid():N}";
        OwnershipQuitEvidence? evidence = null;
        try
        {
            CreateOwnershipPuttySession(
                puttySessionName,
                port);
            await WriteOwnershipWorkspaceAsync(
                appDirectory,
                puttyPath,
                port,
                puttySessionName);
            evidence = await RunOnDesktopStaThreadAsync(
                desktop,
                () => RunOwnershipQuitLifecycleAsync(
                    desktop,
                    harnessDesktop,
                    desktopName,
                    appPath,
                    appDirectory,
                    puttyPath,
                    puttySessionName,
                    aggregateTranscriptPath,
                    firstConnectionIndex,
                    appIdentities,
                    puttyIdentities));
            return evidence;
        }
        finally
        {
            DeleteDisposablePuttySession(puttySessionName);
            if (evidence is not null)
            {
                evidence.DisposableSessionRemoved =
                    !PuttySessionExists(puttySessionName);
            }
        }
    }

    private static async Task<OwnershipQuitEvidence>
        RunOwnershipQuitLifecycleAsync(
            IntPtr desktop,
            IntPtr harnessDesktop,
            string desktopName,
            string appPath,
            string appDirectory,
            string puttyPath,
            string puttySessionName,
            string aggregateTranscriptPath,
            int firstConnectionIndex,
            IDictionary<int, ProcessIdentity> appIdentities,
            IDictionary<int, ProcessIdentity> puttyIdentities)
    {
        if (NativeMethods.GetThreadDesktop(
                NativeMethods.GetCurrentThreadId()) != desktop)
        {
            throw new InvalidOperationException(
                "The ownership/quit UI Automation worker is not on " +
                "the isolated desktop.");
        }

        var externalTitle =
            $"NMT Acceptance Terminal {firstConnectionIndex}";
        var transcriptPaths = Enumerable.Range(
                firstConnectionIndex,
                4)
            .Select(index =>
                $"{aggregateTranscriptPath}.connection-{index}.bin")
            .ToArray();
        var workspacePath = Path.Combine(
            appDirectory,
            "nmtputty.json");
        var evidence = new OwnershipQuitEvidence
        {
            UsedIsolatedDesktop = true,
            ExternalConnectionIndex = firstConnectionIndex,
            InitialOwnedConnectionIndices =
            [
                firstConnectionIndex + 1,
                firstConnectionIndex + 2,
            ],
            RestartConnectionIndex = firstConnectionIndex + 3,
            ExternalTitle = externalTitle,
            TranscriptPaths = transcriptPaths,
        };

        var externalLaunch = NativeMethods.StartOnDesktop(
            puttyPath,
            Path.GetDirectoryName(puttyPath)
                ?? appDirectory,
            desktopName,
            ["-load", puttySessionName]);
        using var external =
            Process.GetProcessById(externalLaunch.ProcessId);
        _ = external.Handle;
        var externalIdentity = ProcessIdentity.Capture(external);
        puttyIdentities[external.Id] = externalIdentity;
        evidence.ExternalProcessId = external.Id;
        var externalWindow =
            await WaitForTopLevelPuttyWindowAsync(
                desktop,
                external.Id,
                externalTitle,
                LaunchTimeout);
        evidence.ExternalWindowHandle =
            NativeMethods.FormatHandle(externalWindow.Handle);
        evidence.InitialExternalWindow =
            OwnershipWindowEvidence.FromSnapshot(externalWindow);
        RequireTopLevelExternal(
            externalWindow,
            "initial standalone terminal");
        await WaitForTranscriptAsync(
            transcriptPaths[0],
            [],
            LaunchTimeout);

        var launch = NativeMethods.StartOnDesktop(
            appPath,
            appDirectory,
            desktopName);
        using var app = Process.GetProcessById(launch.ProcessId);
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
                "The ownership/quit application escaped its isolated " +
                "desktop.");
        }

        _ = await WaitForHostedPuttyAsync(
            app,
            mainWindow,
            expectedCount: 2,
            LaunchTimeout);
        var alphaWindow =
            await SelectTabAndWaitForVisibleOwnedWindowAsync(
                mainWindow,
                app.Id,
                OwnershipAlphaTitle,
                expectedOwnedCount: 2,
                LaunchTimeout);
        var betaWindow =
            await SelectTabAndWaitForVisibleOwnedWindowAsync(
                mainWindow,
                app.Id,
                OwnershipBetaTitle,
                expectedOwnedCount: 2,
                LaunchTimeout);
        if (alphaWindow.Handle == betaWindow.Handle ||
            alphaWindow.ProcessId == betaWindow.ProcessId)
        {
            throw new InvalidOperationException(
                "Alpha and Beta did not map to independent native terminals.");
        }

        _ = await SelectTabAndWaitForVisibleOwnedWindowAsync(
            mainWindow,
            app.Id,
            OwnershipAlphaTitle,
            expectedOwnedCount: 2,
            LaunchTimeout);
        var ownedWindows = new[] { alphaWindow, betaWindow };
        evidence.AlphaProcessId = alphaWindow.ProcessId;
        evidence.BetaProcessId = betaWindow.ProcessId;
        evidence.AlphaWindowHandle =
            NativeMethods.FormatHandle(alphaWindow.Handle);
        evidence.BetaWindowHandle =
            NativeMethods.FormatHandle(betaWindow.Handle);
        foreach (var window in ownedWindows)
        {
            using var process =
                Process.GetProcessById(window.ProcessId);
            puttyIdentities[window.ProcessId] =
                ProcessIdentity.Capture(process);
        }

        await WaitForTranscriptAsync(
            transcriptPaths[1],
            [],
            LaunchTimeout);
        await WaitForTranscriptAsync(
            transcriptPaths[2],
            [],
            LaunchTimeout);
        await WaitForTabStateAsync(
            mainWindow,
            [OwnershipAlphaTitle, OwnershipBetaTitle],
            OwnershipAlphaTitle,
            LaunchTimeout);

        var chooserSelection = await AttachExternalWindowAsync(
            desktop,
            app,
            mainWindow,
            externalTitle,
            external.Id,
            LaunchTimeout);
        evidence.AttachChooserSelectedTitle =
            chooserSelection.Title;
        evidence.AttachChooserSelectedProcess =
            chooserSelection.Process;
        var attached = await WaitForWindowRelationshipAsync(
            externalWindow.Handle,
            snapshot =>
                snapshot.Root == mainWindow &&
                snapshot.Parent != IntPtr.Zero &&
                (snapshot.Style & NativeMethods.WsChild) == 0,
            LaunchTimeout,
            "The external PuTTY window was not attached.");
        evidence.FirstAttachedWindow =
            OwnershipWindowEvidence.FromSnapshot(attached);
        await WaitForTabStateAsync(
            mainWindow,
            [
                OwnershipAlphaTitle,
                OwnershipBetaTitle,
                externalTitle,
            ],
            externalTitle,
            LaunchTimeout);
        await SendSelectedEnterAsync(
            desktop,
            app.Id,
            mainWindow,
            externalTitle,
            LaunchTimeout);
        await WaitForTranscriptAsync(
            transcriptPaths[0],
            [0x0D],
            LaunchTimeout);

        var detach = await OpenSessionTabActionAsync(
            desktop,
            app.Id,
            mainWindow,
            "DetachSessionTabMenuItem");
        evidence.DetachButtonName = detach.Current.Name;
        evidence.DetachButtonHelpText =
            detach.Current.HelpText;
        InvokeAutomationElement(detach);
        var firstDetached = await WaitForWindowRelationshipAsync(
            externalWindow.Handle,
            IsTopLevelExternal,
            LaunchTimeout,
            "The explicit Detach action did not restore the native window.");
        evidence.ExplicitDetachWindow =
            OwnershipWindowEvidence.FromSnapshot(firstDetached);
        evidence.SameWindowAfterExplicitDetach =
            firstDetached.Handle == externalWindow.Handle &&
            firstDetached.ProcessId == external.Id;
        await WaitForTabStateAsync(
            mainWindow,
            [OwnershipAlphaTitle, OwnershipBetaTitle],
            OwnershipBetaTitle,
            LaunchTimeout);

        await AttachExternalWindowAsync(
            desktop,
            app,
            mainWindow,
            externalTitle,
            external.Id,
            LaunchTimeout);
        _ = await WaitForWindowRelationshipAsync(
            externalWindow.Handle,
            snapshot =>
                snapshot.Root == mainWindow &&
                (snapshot.Style & NativeMethods.WsChild) == 0,
            LaunchTimeout,
            "The explicitly detached terminal could not be reattached.");
        await SendSelectedEnterAsync(
            desktop,
            app.Id,
            mainWindow,
            externalTitle,
            LaunchTimeout);
        await WaitForTranscriptAsync(
            transcriptPaths[0],
            [0x0D, 0x0D],
            LaunchTimeout);
        evidence.ConnectionSurvivedExplicitDetach = true;

        await InvokeSelectedTabCloseAsync(
            mainWindow,
            externalTitle,
            LaunchTimeout);
        var externalCloseNo = await ChooseMessageBoxAsync(
            desktop,
            app,
            mainWindow,
            "Close session",
            "MessageBoxNoButton",
            [
                externalTitle,
                "detach its external terminal window",
            ],
            LaunchTimeout);
        evidence.ExternalClosePrompt =
            externalCloseNo.Message;
        await WaitForTabStateAsync(
            mainWindow,
            [
                OwnershipAlphaTitle,
                OwnershipBetaTitle,
                externalTitle,
            ],
            externalTitle,
            LaunchTimeout);
        _ = await WaitForWindowRelationshipAsync(
            externalWindow.Handle,
            snapshot =>
                snapshot.Root == mainWindow &&
                (snapshot.Style & NativeMethods.WsChild) == 0,
            LaunchTimeout,
            "Cancelling external tab close changed its native ownership.");
        evidence.ExternalCloseCancelPreservedSession = true;

        await InvokeSelectedTabCloseAsync(
            mainWindow,
            externalTitle,
            LaunchTimeout);
        _ = await ChooseMessageBoxAsync(
            desktop,
            app,
            mainWindow,
            "Close session",
            "MessageBoxYesButton",
            [
                externalTitle,
                "detach its external terminal window",
            ],
            LaunchTimeout);
        var closeDetached = await WaitForWindowRelationshipAsync(
            externalWindow.Handle,
            IsTopLevelExternal,
            LaunchTimeout,
            "Closing the external tab did not detach its native window.");
        evidence.ExternalCloseWindow =
            OwnershipWindowEvidence.FromSnapshot(closeDetached);
        evidence.ExternalCloseDetachedWithoutEnding =
            !external.HasExited &&
            closeDetached.ProcessId == external.Id;
        await WaitForTabStateAsync(
            mainWindow,
            [OwnershipAlphaTitle, OwnershipBetaTitle],
            OwnershipBetaTitle,
            LaunchTimeout);

        await AttachExternalWindowAsync(
            desktop,
            app,
            mainWindow,
            externalTitle,
            external.Id,
            LaunchTimeout);
        _ = await WaitForWindowRelationshipAsync(
            externalWindow.Handle,
            snapshot =>
                snapshot.Root == mainWindow &&
                (snapshot.Style & NativeMethods.WsChild) == 0,
            LaunchTimeout,
            "The externally closed tab could not be reattached.");

        await InvokeSelectedTabCloseAsync(
            mainWindow,
            OwnershipAlphaTitle,
            LaunchTimeout);
        var ownedCloseNo = await ChooseMessageBoxAsync(
            desktop,
            app,
            mainWindow,
            "Close session",
            "MessageBoxNoButton",
            [
                OwnershipAlphaTitle,
                "end its terminal process",
            ],
            LaunchTimeout);
        evidence.OwnedClosePrompt = ownedCloseNo.Message;
        if (!ProcessIdentity.IsAlive(
                puttyIdentities[alphaWindow.ProcessId]) ||
            !NativeMethods.IsWindow(alphaWindow.Handle))
        {
            throw new InvalidOperationException(
                "Cancelling owned tab close changed the terminal.");
        }

        evidence.OwnedCloseCancelPreservedSession = true;
        await InvokeSelectedTabCloseAsync(
            mainWindow,
            OwnershipAlphaTitle,
            LaunchTimeout);
        _ = await ChooseMessageBoxAsync(
            desktop,
            app,
            mainWindow,
            "Close session",
            "MessageBoxYesButton",
            [
                OwnershipAlphaTitle,
                "end its terminal process",
            ],
            LaunchTimeout);
        await WaitForOwnedTerminalExitWithoutNativePromptAsync(
            desktop,
            puttyIdentities[alphaWindow.ProcessId],
            alphaWindow.Handle,
            LaunchTimeout,
            "Confirming owned tab close did not end its terminal.");
        puttyIdentities.Remove(alphaWindow.ProcessId);
        evidence.OwnedCloseHadNoNativePrompt = true;
        evidence.OwnedCloseEndedOnlySelectedProcess = true;
        await WaitForTabStateAsync(
            mainWindow,
            [OwnershipBetaTitle, externalTitle],
            OwnershipBetaTitle,
            LaunchTimeout);
        if (!ProcessIdentity.IsAlive(
                puttyIdentities[betaWindow.ProcessId]) ||
            external.HasExited)
        {
            throw new InvalidOperationException(
                "Owned tab close disturbed a sibling terminal.");
        }

        if (!NativeMethods.PostMessage(
                mainWindow,
                NativeMethods.WmClose,
                IntPtr.Zero,
                IntPtr.Zero))
        {
            throw new Win32Exception(
                System.Runtime.InteropServices.Marshal
                    .GetLastWin32Error(),
                "Could not request the ownership/quit close.");
        }

        var quitNo = await ChooseMessageBoxAsync(
            desktop,
            app,
            mainWindow,
            "Exit NMT PuTTY",
            "MessageBoxNoButton",
            [
                "2 session tab(s) open",
                "1 owned terminal process(es) will be ended",
                "1 externally attached terminal window(s) will be detached",
            ],
            LaunchTimeout);
        evidence.QuitPrompt = quitNo.Message;
        evidence.QuitNoButtonName = quitNo.ButtonName;
        if (app.HasExited ||
            !NativeMethods.IsWindow(mainWindow) ||
            !ProcessIdentity.IsAlive(
                puttyIdentities[betaWindow.ProcessId]) ||
            external.HasExited)
        {
            throw new InvalidOperationException(
                "Cancelling application quit changed a live process.");
        }

        _ = await WaitForWindowRelationshipAsync(
            externalWindow.Handle,
            snapshot =>
                snapshot.Root == mainWindow &&
                (snapshot.Style & NativeMethods.WsChild) == 0,
            LaunchTimeout,
            "Cancelling quit detached the external terminal.");
        evidence.QuitCancelPreservedAllSessions = true;

        if (!NativeMethods.PostMessage(
                mainWindow,
                NativeMethods.WmClose,
                IntPtr.Zero,
                IntPtr.Zero))
        {
            throw new Win32Exception(
                System.Runtime.InteropServices.Marshal
                    .GetLastWin32Error(),
                "Could not request the confirmed ownership/quit close.");
        }

        var quitYes = await ChooseMessageBoxAsync(
            desktop,
            app,
            mainWindow,
            "Exit NMT PuTTY",
            "MessageBoxYesButton",
            [
                "2 session tab(s) open",
                "1 owned terminal process(es) will be ended",
                "1 externally attached terminal window(s) will be detached",
            ],
            LaunchTimeout);
        evidence.QuitYesButtonName = quitYes.ButtonName;
        if (!await WaitForExitAsync(
                app,
                TimeSpan.FromSeconds(30)) ||
            app.ExitCode != 0)
        {
            throw new InvalidOperationException(
                "The confirmed ownership/quit application did not exit.");
        }

        evidence.ApplicationExitCode = app.ExitCode;
        appIdentities.Remove(app.Id);
        await WaitForConditionAsync(
            () =>
                !ProcessIdentity.IsAlive(
                    puttyIdentities[betaWindow.ProcessId]) &&
                !NativeMethods.IsWindow(betaWindow.Handle),
            LaunchTimeout,
            "Confirmed quit did not end the remaining owned terminal.");
        puttyIdentities.Remove(betaWindow.ProcessId);
        var afterQuit = await WaitForWindowRelationshipAsync(
            externalWindow.Handle,
            IsTopLevelExternal,
            LaunchTimeout,
            "Confirmed quit did not restore the external terminal.");
        evidence.AfterQuitExternalWindow =
            OwnershipWindowEvidence.FromSnapshot(afterQuit);
        evidence.QuitEndedOwnedAndPreservedExternal =
            !external.HasExited &&
            afterQuit.ProcessId == external.Id &&
            afterQuit.Handle == externalWindow.Handle;
        evidence.MainWindowInvalidated =
            !NativeMethods.IsWindow(mainWindow);

        var persisted = await new JsonWorkspaceStore(
                workspacePath)
            .LoadAsync();
        if (persisted.OpenSessions.Count != 1 ||
            persisted.OpenSessions[0].Title !=
                OwnershipBetaTitle ||
            persisted.Profiles.Count != 2 ||
            persisted.Profiles.Any(profile =>
                profile.Name == externalTitle) ||
            persisted.ActiveSessionId !=
                persisted.OpenSessions[0].Id)
        {
            throw new InvalidOperationException(
                "Quit persisted the external or closed owned session.");
        }

        evidence.PersistedTitlesAfterQuit =
            persisted.OpenSessions
                .Select(session => session.Title)
                .ToArray();
        evidence.ExternalExcludedFromWorkspace = true;

        // This process is owned by the acceptance harness, not NMT PuTTY.
        // Its WarnOnClose=1 setting is intentionally still active, so use a
        // targeted harness termination after proving NMT preserved it.
        external.Kill(entireProcessTree: true);

        if (!await WaitForExitAsync(
                external,
                TimeSpan.FromSeconds(30)))
        {
            throw new InvalidOperationException(
                "The preserved external terminal did not close on request.");
        }

        evidence.ExternalExitedAfterTargetedClose =
            !ProcessIdentity.IsAlive(externalIdentity) &&
            !NativeMethods.IsWindow(externalWindow.Handle);
        puttyIdentities.Remove(external.Id);
        await WaitForTranscriptAsync(
            transcriptPaths[0],
            [0x0D, 0x0D],
            LaunchTimeout);

        var restartLaunch = NativeMethods.StartOnDesktop(
            appPath,
            appDirectory,
            desktopName);
        using var restart =
            Process.GetProcessById(restartLaunch.ProcessId);
        _ = restart.Handle;
        appIdentities[restart.Id] =
            ProcessIdentity.Capture(restart);
        evidence.RestartApplicationProcessId = restart.Id;
        var restartWindow = await WaitForMainWindowAsync(
            desktop,
            restart,
            LaunchTimeout);
        evidence.RestartMainWindowHandle =
            NativeMethods.FormatHandle(restartWindow);
        var restartHosted = await WaitForHostedPuttyAsync(
            restart,
            restartWindow,
            expectedCount: 1,
            LaunchTimeout);
        var restartTerminal = restartHosted.Single();
        using (var process =
               Process.GetProcessById(
                   restartTerminal.ProcessId))
        {
            puttyIdentities[restartTerminal.ProcessId] =
                ProcessIdentity.Capture(process);
        }

        evidence.RestartOwnedProcessId =
            restartTerminal.ProcessId;
        evidence.RestartOwnedWindowHandle =
            NativeMethods.FormatHandle(restartTerminal.Handle);
        await WaitForTranscriptAsync(
            transcriptPaths[3],
            [],
            LaunchTimeout);
        await WaitForTabStateAsync(
            restartWindow,
            [OwnershipBetaTitle],
            OwnershipBetaTitle,
            LaunchTimeout);
        evidence.RestartRestoredOnlyOwnedBeta = true;

        if (!NativeMethods.PostMessage(
                restartWindow,
                NativeMethods.WmClose,
                IntPtr.Zero,
                IntPtr.Zero))
        {
            throw new Win32Exception(
                System.Runtime.InteropServices.Marshal
                    .GetLastWin32Error(),
                "Could not close the ownership restart.");
        }

        var restartQuit = await ChooseMessageBoxAsync(
            desktop,
            restart,
            restartWindow,
            "Exit NMT PuTTY",
            "MessageBoxYesButton",
            [
                "1 session tab(s) open",
                "1 owned terminal process(es) will be ended",
            ],
            LaunchTimeout);
        if (restartQuit.Message.Contains(
                "externally attached",
                StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "The restart quit plan retained the external session.");
        }

        evidence.RestartQuitPrompt =
            restartQuit.Message;
        if (!await WaitForExitAsync(
                restart,
                TimeSpan.FromSeconds(30)) ||
            restart.ExitCode != 0)
        {
            throw new InvalidOperationException(
                "The ownership restart did not close normally.");
        }

        evidence.RestartApplicationExitCode =
            restart.ExitCode;
        appIdentities.Remove(restart.Id);
        await WaitForConditionAsync(
            () =>
                !ProcessIdentity.IsAlive(
                    puttyIdentities[
                        restartTerminal.ProcessId]) &&
                !NativeMethods.IsWindow(
                    restartTerminal.Handle),
            LaunchTimeout,
            "The ownership restart left its terminal alive.");
        puttyIdentities.Remove(restartTerminal.ProcessId);
        evidence.RestartOwnedTerminalInvalidated = true;

        foreach (var transcriptPath in transcriptPaths.Skip(1))
        {
            await WaitForTranscriptAsync(
                transcriptPath,
                [],
                LaunchTimeout);
        }

        evidence.ExternalTranscriptHex = "0D0D";
        evidence.ExternalTranscriptSha256 =
            Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(
                    [0x0D, 0x0D]));
        return evidence;
    }

    private static void CreateOwnershipPuttySession(
        string sessionName,
        int port)
    {
        CreateDisposablePuttySession(sessionName, port);
        using var session = Registry.CurrentUser.OpenSubKey(
            $@"{PuttySessionsRegistryPath}\{sessionName}",
            writable: true)
            ?? throw new InvalidOperationException(
                "Could not reopen the disposable ownership PuTTY session.");
        session.SetValue("LocalEdit", 1, RegistryValueKind.DWord);
        session.SetValue("LocalEcho", 1, RegistryValueKind.DWord);
        session.SetValue(
            "NoRemoteWinTitle",
            0,
            RegistryValueKind.DWord);
        session.SetValue("WarnOnClose", 1, RegistryValueKind.DWord);
    }

    private static async Task WriteOwnershipWorkspaceAsync(
        string appDirectory,
        string puttyPath,
        int port,
        string puttySessionName)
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
                ConfirmBeforeClosingSessions = true,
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
                    Name = OwnershipAlphaTitle,
                    Host = "127.0.0.1",
                    Port = port,
                    Protocol = ConnectionProtocol.Raw,
                    PuttySessionName = puttySessionName,
                },
                new ConnectionProfile
                {
                    Id = betaProfileId,
                    Name = OwnershipBetaTitle,
                    Host = "127.0.0.1",
                    Port = port,
                    Protocol = ConnectionProtocol.Raw,
                    PuttySessionName = puttySessionName,
                },
            ],
            OpenProfileIds =
            [
                alphaProfileId,
                betaProfileId,
            ],
            OpenSessions =
            [
                new OpenSessionState
                {
                    Id = alphaSessionId,
                    ProfileId = alphaProfileId,
                    Title = OwnershipAlphaTitle,
                    IncludeInBroadcast = false,
                },
                new OpenSessionState
                {
                    Id = betaSessionId,
                    ProfileId = betaProfileId,
                    Title = OwnershipBetaTitle,
                    IncludeInBroadcast = false,
                },
            ],
            ActiveSessionId = alphaSessionId,
            ShellPreferences = new ShellPreferences
            {
                ShowStartPage = false,
                ShowToolbar = true,
                ShowSendBar = true,
                ShowMainMenu = true,
                ShowSessionNavigator = false,
                ShowSidebar = false,
                ShowTabCloseButtons = true,
                ConfirmQuitWithOpenSessions = true,
            },
        };
        await new JsonWorkspaceStore(
                Path.Combine(
                    appDirectory,
                    "nmtputty.json"))
            .SaveAsync(document);
    }

    private static async Task<NativeWindowSnapshot>
        WaitForTopLevelPuttyWindowAsync(
            IntPtr desktop,
            int processId,
            string title,
            TimeSpan timeout)
    {
        NativeWindowSnapshot? last = null;
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            last = NativeMethods.EnumerateDesktopWindows(desktop)
                .Select(NativeMethods.DescribeWindow)
                .FirstOrDefault(window =>
                    window.ProcessId == processId &&
                    window.ClassName.Equals(
                        "PuTTY",
                        StringComparison.OrdinalIgnoreCase));
            if (last is not null &&
                last.Title == title &&
                IsTopLevelExternal(last))
            {
                return last;
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            $"PuTTY PID {processId} did not expose the expected " +
            $"standalone '{title}' window. Last title: '{last?.Title}'.");
    }

    private static async Task
        WaitForOwnedTerminalExitWithoutNativePromptAsync(
            IntPtr desktop,
            ProcessIdentity processIdentity,
            IntPtr terminalWindow,
            TimeSpan timeout,
            string failureMessage)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            var nativePrompt = NativeMethods
                .EnumerateDesktopWindows(desktop)
                .Select(NativeMethods.DescribeWindow)
                .FirstOrDefault(window =>
                    window.ProcessId == processIdentity.ProcessId &&
                    window.ClassName.Equals(
                        "#32770",
                        StringComparison.OrdinalIgnoreCase));
            if (nativePrompt is not null)
            {
                throw new InvalidOperationException(
                    "PuTTY displayed its own close confirmation after " +
                    "NMT PuTTY had already confirmed the owned session.");
            }

            if (!ProcessIdentity.IsAlive(processIdentity) &&
                !NativeMethods.IsWindow(terminalWindow))
            {
                return;
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(failureMessage);
    }

    private static async Task<NativeWindowSnapshot>
        WaitForWindowRelationshipAsync(
            IntPtr window,
            Func<NativeWindowSnapshot, bool> predicate,
            TimeSpan timeout,
            string failureMessage)
    {
        NativeWindowSnapshot? last = null;
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (NativeMethods.IsWindow(window))
            {
                last = NativeMethods.DescribeWindow(window);
                if (predicate(last))
                {
                    return last;
                }
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            $"{failureMessage} Last relationship: " +
            $"style=0x{last?.Style:X}, " +
            $"parent={NativeMethods.FormatHandle(last?.Parent ?? IntPtr.Zero)}, " +
            $"root={NativeMethods.FormatHandle(last?.Root ?? IntPtr.Zero)}.");
    }

    private static bool IsTopLevelExternal(
        NativeWindowSnapshot snapshot) =>
        snapshot.Visible &&
        snapshot.Parent == IntPtr.Zero &&
        snapshot.Root == snapshot.Handle &&
        (snapshot.Style & NativeMethods.WsChild) == 0;

    private static void RequireTopLevelExternal(
        NativeWindowSnapshot snapshot,
        string description)
    {
        if (!IsTopLevelExternal(snapshot))
        {
            throw new InvalidOperationException(
                $"The {description} was not a visible top-level window.");
        }
    }

    private static async Task<AttachChooserSelectionEvidence>
        AttachExternalWindowAsync(
            IntPtr desktop,
            Process app,
            IntPtr mainWindow,
            string externalTitle,
            int externalProcessId,
            TimeSpan timeout)
    {
        var openChooser =
            await WaitForAutomationElementByIdAsync(
                mainWindow,
                "AttachPuttyWindowAccessButton",
                ControlType.Button,
                timeout);
        InvokeAutomationElement(openChooser);
        var chooser = await WaitForOwnedDialogAsync(
            desktop,
            app.Id,
            mainWindow,
            "Attach terminal window",
            timeout);
        var grid = await WaitForAutomationElementByIdAsync(
            chooser,
            "AttachableWindowGrid",
            ControlType.DataGrid,
            timeout);
        var title = await WaitForAutomationElementAsync(
            chooser,
            externalTitle,
            ControlType.Text,
            timeout);
        var process = await WaitForAutomationElementAsync(
            chooser,
            $"{externalProcessId} · PuTTY",
            ControlType.Text,
            timeout);
        if (!grid.TryGetCurrentPattern(
                SelectionPattern.Pattern,
                out var selectionPatternObject) ||
            selectionPatternObject is not SelectionPattern
                selectionPattern ||
            selectionPattern.Current.GetSelection().Length != 1)
        {
            throw new InvalidOperationException(
                "The attach chooser did not select exactly one window.");
        }

        var attach = await WaitForAutomationElementByIdAsync(
            chooser,
            "ConfirmAttachWindowButton",
            ControlType.Button,
            timeout);
        var selectedTitle = title.Current.Name;
        var selectedProcess = process.Current.Name;
        InvokeAutomationElement(attach);
        await WaitForConditionAsync(
            () => !NativeMethods.IsWindow(chooser),
            timeout,
            "The attach chooser did not close.");
        return new AttachChooserSelectionEvidence
        {
            Title = selectedTitle,
            Process = selectedProcess,
        };
    }

    private static async Task InvokeSelectedTabCloseAsync(
        IntPtr mainWindow,
        string title,
        TimeSpan timeout)
    {
        var tab = await WaitForAutomationElementAsync(
            mainWindow,
            title,
            ControlType.ListItem,
            timeout);
        SelectAutomationElement(tab);
        var close = await WaitForAutomationDescendantByIdAsync(
            tab,
            "SessionTabCloseButton",
            ControlType.Button,
            timeout);
        InvokeAutomationElement(close);
    }

    private static async Task SendSelectedEnterAsync(
        IntPtr desktop,
        int processId,
        IntPtr mainWindow,
        string selectedTitle,
        TimeSpan timeout)
    {
        await SendKeypadKeyAsync(desktop, processId, mainWindow, "Enter");
        await WaitForAutomationNameByIdAsync(
            mainWindow,
            "ApplicationStatusText",
            $"Sent Enter to {selectedTitle}.",
            timeout);
    }

    private static async Task<MessageBoxChoiceEvidence>
        ChooseMessageBoxAsync(
            IntPtr desktop,
            Process app,
            IntPtr mainWindow,
            string title,
            string buttonAutomationId,
            IReadOnlyList<string> messageFragments,
            TimeSpan timeout)
    {
        var dialog = await WaitForOwnedDialogAsync(
            desktop,
            app.Id,
            mainWindow,
            title,
            timeout);
        var message = await WaitForAutomationElementByIdAsync(
            dialog,
            "ThemedMessageBoxMessage",
            ControlType.Text,
            timeout);
        foreach (var fragment in messageFragments)
        {
            if (!message.Current.Name.Contains(
                    fragment,
                    StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"The '{title}' prompt did not contain '{fragment}'.");
            }
        }

        var button = await WaitForAutomationElementByIdAsync(
            dialog,
            buttonAutomationId,
            ControlType.Button,
            timeout);
        var evidence = new MessageBoxChoiceEvidence
        {
            Title = title,
            Message = message.Current.Name,
            ButtonAutomationId = button.Current.AutomationId,
            ButtonName = button.Current.Name,
        };
        InvokeAutomationElement(button);
        await WaitForConditionAsync(
            () => !NativeMethods.IsWindow(dialog),
            timeout,
            $"The '{title}' prompt did not close.");
        return evidence;
    }

    private static async Task WaitForTabStateAsync(
        IntPtr mainWindow,
        IReadOnlyList<string> expectedTitles,
        string expectedSelectedTitle,
        TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        string[] lastTitles = [];
        string lastSelected = string.Empty;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                var tabList =
                    await WaitForAutomationElementByIdAsync(
                        mainWindow,
                        "SessionTabList",
                        ControlType.List,
                        PollInterval);
                lastTitles = tabList.FindAll(
                        TreeScope.Children,
                        new PropertyCondition(
                            AutomationElement
                                .ControlTypeProperty,
                            ControlType.ListItem))
                    .Cast<AutomationElement>()
                    .Select(item => item.Current.Name)
                    .ToArray();
                lastSelected =
                    ReadSelectedAutomationItemNames(tabList)
                        .SingleOrDefault() ?? string.Empty;
                if (lastTitles.SequenceEqual(expectedTitles) &&
                    lastSelected == expectedSelectedTitle)
                {
                    return;
                }
            }
            catch (TimeoutException)
            {
                // Retry while the tab projection is rebuilt.
            }
            catch (ElementNotAvailableException)
            {
                // Retry while WPF replaces automation peers.
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            $"Session tabs were [{string.Join(", ", lastTitles)}] " +
            $"with '{lastSelected}' selected instead of " +
            $"[{string.Join(", ", expectedTitles)}] with " +
            $"'{expectedSelectedTitle}' selected.");
    }

    private static async Task<NativeWindowSnapshot>
        SelectTabAndWaitForVisibleOwnedWindowAsync(
            IntPtr mainWindow,
            int applicationProcessId,
            string title,
            int expectedOwnedCount,
            TimeSpan timeout)
    {
        var tab = await WaitForAutomationElementAsync(
            mainWindow,
            title,
            ControlType.ListItem,
            timeout);
        SelectAutomationElement(tab);
        NativeWindowSnapshot[] last = [];
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            last = NativeMethods.FindHostedPuttyWindows(
                mainWindow,
                applicationProcessId);
            if (last.Length == expectedOwnedCount &&
                last.Count(window => window.Visible) == 1)
            {
                return last.Single(window => window.Visible);
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            $"Selecting '{title}' left {last.Length} owned windows " +
            $"with {last.Count(window => window.Visible)} visible.");
    }
}

internal sealed class OwnershipQuitEvidence
{
    public bool UsedIsolatedDesktop { get; set; }

    public bool FoundOnIsolatedDesktop { get; set; }

    public bool FoundOnHarnessDesktop { get; set; }

    public int ApplicationProcessId { get; set; }

    public string MainWindowHandle { get; set; } = string.Empty;

    public int ExternalConnectionIndex { get; set; }

    public int[] InitialOwnedConnectionIndices { get; set; } = [];

    public int RestartConnectionIndex { get; set; }

    public string[] TranscriptPaths { get; set; } = [];

    public string ExternalTitle { get; set; } = string.Empty;

    public int ExternalProcessId { get; set; }

    public string ExternalWindowHandle { get; set; } = string.Empty;

    public int AlphaProcessId { get; set; }

    public int BetaProcessId { get; set; }

    public string AlphaWindowHandle { get; set; } = string.Empty;

    public string BetaWindowHandle { get; set; } = string.Empty;

    public string AttachChooserSelectedTitle { get; set; } = string.Empty;

    public string AttachChooserSelectedProcess { get; set; } = string.Empty;

    public string DetachButtonName { get; set; } = string.Empty;

    public string DetachButtonHelpText { get; set; } = string.Empty;

    public OwnershipWindowEvidence InitialExternalWindow { get; set; } =
        new();

    public OwnershipWindowEvidence FirstAttachedWindow { get; set; } =
        new();

    public OwnershipWindowEvidence ExplicitDetachWindow { get; set; } =
        new();

    public OwnershipWindowEvidence ExternalCloseWindow { get; set; } =
        new();

    public OwnershipWindowEvidence AfterQuitExternalWindow { get; set; } =
        new();

    public bool SameWindowAfterExplicitDetach { get; set; }

    public bool ConnectionSurvivedExplicitDetach { get; set; }

    public string ExternalClosePrompt { get; set; } = string.Empty;

    public bool ExternalCloseCancelPreservedSession { get; set; }

    public bool ExternalCloseDetachedWithoutEnding { get; set; }

    public string OwnedClosePrompt { get; set; } = string.Empty;

    public bool OwnedCloseCancelPreservedSession { get; set; }

    public bool OwnedCloseHadNoNativePrompt { get; set; }

    public bool OwnedCloseEndedOnlySelectedProcess { get; set; }

    public string QuitPrompt { get; set; } = string.Empty;

    public string QuitNoButtonName { get; set; } = string.Empty;

    public string QuitYesButtonName { get; set; } = string.Empty;

    public bool QuitCancelPreservedAllSessions { get; set; }

    public bool QuitEndedOwnedAndPreservedExternal { get; set; }

    public int ApplicationExitCode { get; set; }

    public bool MainWindowInvalidated { get; set; }

    public string[] PersistedTitlesAfterQuit { get; set; } = [];

    public bool ExternalExcludedFromWorkspace { get; set; }

    public bool ExternalExitedAfterTargetedClose { get; set; }

    public int RestartApplicationProcessId { get; set; }

    public string RestartMainWindowHandle { get; set; } = string.Empty;

    public int RestartOwnedProcessId { get; set; }

    public string RestartOwnedWindowHandle { get; set; } = string.Empty;

    public bool RestartRestoredOnlyOwnedBeta { get; set; }

    public string RestartQuitPrompt { get; set; } = string.Empty;

    public int RestartApplicationExitCode { get; set; }

    public bool RestartOwnedTerminalInvalidated { get; set; }

    public string ExternalTranscriptHex { get; set; } = string.Empty;

    public string ExternalTranscriptSha256 { get; set; } = string.Empty;

    public bool DisposableSessionRemoved { get; set; }
}

internal sealed class OwnershipWindowEvidence
{
    public string Handle { get; set; } = string.Empty;

    public int ProcessId { get; set; }

    public string Title { get; set; } = string.Empty;

    public bool Visible { get; set; }

    public string Style { get; set; } = string.Empty;

    public string Parent { get; set; } = string.Empty;

    public string Root { get; set; } = string.Empty;

    public static OwnershipWindowEvidence FromSnapshot(
        NativeWindowSnapshot snapshot) =>
        new()
        {
            Handle = NativeMethods.FormatHandle(snapshot.Handle),
            ProcessId = snapshot.ProcessId,
            Title = snapshot.Title,
            Visible = snapshot.Visible,
            Style = $"0x{snapshot.Style:X}",
            Parent = NativeMethods.FormatHandle(snapshot.Parent),
            Root = NativeMethods.FormatHandle(snapshot.Root),
        };
}

internal sealed class AttachChooserSelectionEvidence
{
    public string Title { get; set; } = string.Empty;

    public string Process { get; set; } = string.Empty;
}

internal sealed class MessageBoxChoiceEvidence
{
    public string Title { get; set; } = string.Empty;

    public string Message { get; set; } = string.Empty;

    public string ButtonAutomationId { get; set; } = string.Empty;

    public string ButtonName { get; set; } = string.Empty;
}
