using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using NmTputty.App.Interop;
using NmTputty.App.Services;
using NmTputty.App.ViewModels;
using NmTputty.Core.Automation;
using NmTputty.Core.Commands;
using NmTputty.Core.Lifecycle;
using NmTputty.Core.Models;
using NmTputty.Core.Services;
using NmTputty.Core.Sources;
using NmTputty.Core.Terminal;

namespace NmTputty.App;

// Workspace persistence: saving, window placement, open-session capture and
// shutdown.
public partial class MainWindow
{
    private async Task<bool> SaveWorkspaceAsync()
    {
        // Every caller must hold _workspaceTransactions across its mutation,
        // this save, and any rollback. Tree commits acquire the same gate in
        // WorkspaceTreeCommitService.
        var previousShellPreferences = _document.ShellPreferences;

        try
        {
            CaptureExpandedFolders();
            await _store.SaveAsync(_document);
            StatusText.Text = "Saved";
            return true;
        }
        catch (Exception exception)
        {
            _document.ShellPreferences = previousShellPreferences;
            ShowWorkspaceSaveFailure(exception);
            return false;
        }
    }

    private async Task<bool> CommitImportedTreeAsync(
        WorkspaceDocument replacement)
    {
        try
        {
            await _treeCommit.CommitAsync(
                _document,
                replacement,
                CreateExpandedFolderPreferences(
                    replacement.Folders,
                    sourcePreferences: replacement.ShellPreferences));
            StatusText.Text = "Saved";
            return true;
        }
        catch (Exception exception)
        {
            ShowWorkspaceSaveFailure(exception);
            return false;
        }
    }

    private async Task<bool> AppendTreeAsync(
        IEnumerable<ConnectionFolder> folders,
        IEnumerable<ConnectionProfile> profiles)
    {
        var addedFolders = folders.ToArray();
        var addedProfiles = profiles.ToArray();
        try
        {
            await _treeCommit.AppendAsync(
                _document,
                addedFolders,
                addedProfiles,
                CreateExpandedFolderPreferences(
                    _document.Folders.Concat(addedFolders)));
            StatusText.Text = "Saved";
            return true;
        }
        catch (Exception exception)
        {
            ShowWorkspaceSaveFailure(exception);
            return false;
        }
    }

    private async Task<bool> RemoveTreeAsync(
        IEnumerable<Guid> folderIds,
        IEnumerable<Guid> profileIds,
        IEnumerable<Guid>? pendingCredentialDeletionProfileIds = null)
    {
        var removedFolderIds = folderIds.ToHashSet();
        var removedProfileIds = profileIds.ToArray();
        try
        {
            await _treeCommit.RemoveAsync(
                _document,
                removedFolderIds,
                removedProfileIds,
                CreateExpandedFolderPreferences(
                    _document.Folders.Where(
                        folder => !removedFolderIds.Contains(folder.Id))),
                pendingCredentialDeletionProfileIds);
            StatusText.Text = "Saved";
            return true;
        }
        catch (Exception exception)
        {
            ShowWorkspaceSaveFailure(exception);
            return false;
        }
    }

    private async Task<bool> UpdateSavedProfileAsync(
        Guid profileId,
        ConnectionProfile configuration)
    {
        try
        {
            await _treeCommit.UpdateProfileAsync(
                _document,
                profileId,
                configuration,
                CreateExpandedFolderPreferences(_document.Folders));
            StatusText.Text = "Saved";
            return true;
        }
        catch (Exception exception)
        {
            ShowWorkspaceSaveFailure(exception);
            return false;
        }
    }

    private async Task<bool> UpdateSavedFolderAsync(
        Guid folderId,
        string name,
        FolderColorTag color)
    {
        try
        {
            await _treeCommit.UpdateFolderAsync(
                _document,
                folderId,
                name,
                color,
                CreateExpandedFolderPreferences(_document.Folders));
            StatusText.Text = "Saved";
            return true;
        }
        catch (Exception exception)
        {
            ShowWorkspaceSaveFailure(exception);
            return false;
        }
    }

    private void ShowWorkspaceSaveFailure(Exception exception)
    {
        AppMessageBox.Show(
            this,
            $"Could not save the workspace.\n\n{exception.Message}",
            "Save failed",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
    }

    private void ApplyWindowPlacement()
    {
        Width = Math.Clamp(_document.Settings.WindowWidth, MinWidth, 10_000);
        Height = Math.Clamp(_document.Settings.WindowHeight, MinHeight, 10_000);
        _lastNonMinimizedState = _document.Settings.IsWindowMaximized
            ? WindowState.Maximized
            : WindowState.Normal;

        if (_document.Settings.WindowLeft is not double left ||
            _document.Settings.WindowTop is not double top)
        {
            return;
        }

        var proposed = new Rect(left, top, Width, Height);
        var virtualScreen = new Rect(
            SystemParameters.VirtualScreenLeft,
            SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth,
            SystemParameters.VirtualScreenHeight);
        proposed.Intersect(virtualScreen);
        if (proposed.Width < 80 || proposed.Height < 80)
        {
            return;
        }

        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = left;
        Top = top;
    }

    private void Window_SourceInitialized(object? sender, EventArgs e)
    {
        _ = sender;
        _ = e;
        var savedPlacement =
            _document.ShellPreferences.WindowPlacement;
        if (savedPlacement is not null &&
            !NativeWindowPlacementManager.TryApply(
                this,
                savedPlacement))
        {
            ApplyWindowPlacement();
        }
    }

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        if (WindowState != WindowState.Minimized)
        {
            _lastNonMinimizedState = WindowState;
        }
    }

    private void CaptureWindowPlacement()
    {
        CaptureTerminalPaneWeights();
        CaptureExpandedFolders();
        var isMaximized =
            _lastNonMinimizedState == WindowState.Maximized;
        var nativePlacement = NativeWindowPlacementManager.Capture(
            this,
            isMaximized);
        var bounds = WindowState == WindowState.Normal
            ? new Rect(Left, Top, ActualWidth, ActualHeight)
            : RestoreBounds;
        if (double.IsFinite(bounds.Left) &&
            double.IsFinite(bounds.Top) &&
            double.IsFinite(bounds.Width) &&
            double.IsFinite(bounds.Height) &&
            bounds.Width >= MinWidth &&
            bounds.Height >= MinHeight)
        {
            _document.Settings.WindowLeft = bounds.Left;
            _document.Settings.WindowTop = bounds.Top;
            _document.Settings.WindowWidth = bounds.Width;
            _document.Settings.WindowHeight = bounds.Height;
        }

        var sidebarColumn =
            _document.ShellPreferences.SidebarPlacement == SidebarPlacement.Right
                ? TerminalColumn
                : ServerColumn;
        if (_serverTreeVisible &&
            sidebarColumn.ActualWidth >=
                ShellPreferencesNormalizer.MinimumSidebarWidth)
        {
            _lastServerTreeWidth = sidebarColumn.ActualWidth;
        }

        _document.Settings.ServerTreeWidth = _lastServerTreeWidth;
        _document.Settings.ShowServerTree = _serverTreeVisible;
        _document.Settings.IsWindowMaximized = isMaximized;
        _document.ShellPreferences = ShellPreferencesNormalizer.Normalize(
            _document.ShellPreferences with
            {
                ShowSidebar = _serverTreeVisible,
                SidebarWidth = _lastServerTreeWidth,
                WindowPlacement =
                    nativePlacement ??
                    _document.ShellPreferences.WindowPlacement,
            });
    }

    private void CaptureExpandedFolders()
    {
        _document.ShellPreferences = CreateExpandedFolderPreferences(
            _document.Folders);
    }

    private ShellPreferences CreateExpandedFolderPreferences(
        IEnumerable<ConnectionFolder> folders,
        IReadOnlySet<Guid>? additionallyExpandedFolderIds = null,
        ShellPreferences? sourcePreferences = null)
    {
        return ShellPreferencesNormalizer.Normalize(
            (sourcePreferences ?? _document.ShellPreferences) with
            {
                ExpandedFolderIds = folders
                    .Where(folder =>
                        folder.IsExpanded ||
                        (additionallyExpandedFolderIds?.Contains(folder.Id)
                         ?? false))
                    .Select(folder => folder.Id)
                    .ToArray(),
            });
    }

    private void CaptureOpenProfileIds()
    {
        var selectedSessionId = (
            SessionStrip.SelectedItem as TerminalSessionViewModel)
            ?.Id;
        CaptureOpenProfileIds(Sessions, selectedSessionId);
    }

    private void CaptureOpenProfileIds(
        IEnumerable<TerminalSessionViewModel> sessions,
        Guid? selectedSessionId)
    {
        var snapshot = new OpenSessionPersistencePolicy().Capture(
            _document.Settings.RestoreOpenSessions,
            _document.Profiles.Select(profile => profile.Id),
            sessions.Select(session =>
                new OpenSessionPersistenceCandidate(
                    session.Id,
                    session.Profile.Id,
                    session.PreferredTitle,
                    session.CanRelaunch,
                    session.IncludeInBroadcast)),
            selectedSessionId);
        _document.OpenSessions = snapshot.Sessions.ToList();
        _document.OpenProfileIds = _document.OpenSessions
            .Select(session => session.ProfileId)
            .ToList();
        _document.ActiveSessionId = snapshot.ActiveSessionId;
        _document.DockLayout = _dockOperations.Normalize(
            _document.DockLayout,
            snapshot.Sessions.Select(session => session.Id).ToArray());
    }

    private async Task<PersistedOpenSessionState?>
        PersistSessionRemovalAsync(TerminalSessionViewModel session)
    {
        using var transaction = await _workspaceTransactions.EnterAsync();
        var selectedIndex = Sessions.IndexOf(session);
        if (selectedIndex < 0)
        {
            return null;
        }

        var remainingSessions = Sessions
            .Where(candidate => !ReferenceEquals(candidate, session))
            .ToArray();
        var selectedSession =
            SessionStrip.SelectedItem as TerminalSessionViewModel;
        Guid? selectedSessionId;
        if (ReferenceEquals(selectedSession, session))
        {
            selectedSessionId = remainingSessions.Length == 0
                ? null
                : remainingSessions[Math.Min(
                    Math.Max(0, selectedIndex - 1),
                    remainingSessions.Length - 1)].Id;
        }
        else
        {
            selectedSessionId = remainingSessions
                .FirstOrDefault(candidate =>
                    ReferenceEquals(candidate, selectedSession))
                ?.Id;
        }

        var previous = new PersistedOpenSessionState(
            _document.OpenProfileIds,
            _document.OpenSessions,
            _document.ActiveSessionId,
            _document.DockLayout);
        CaptureOpenProfileIds(remainingSessions, selectedSessionId);
        if (await SaveWorkspaceAsync())
        {
            return previous;
        }

        ApplyPersistedOpenSessionState(previous);
        return null;
    }

    private async Task<string?> RestoreSessionPersistenceAsync(
        PersistedOpenSessionState previous)
    {
        using var transaction = await _workspaceTransactions.EnterAsync();
        ApplyPersistedOpenSessionState(previous);
        try
        {
            await _store.SaveAsync(_document);
            return null;
        }
        catch (Exception exception)
        {
            return exception.Message;
        }
    }

    private void ApplyPersistedOpenSessionState(
        PersistedOpenSessionState state)
    {
        _document.OpenProfileIds = state.OpenProfileIds;
        _document.OpenSessions = state.OpenSessions;
        _document.ActiveSessionId = state.ActiveSessionId;
        _document.DockLayout = state.DockLayout;
    }

    private static string FormatPersistenceRollbackFailure(string? failure)
    {
        return failure is null
            ? string.Empty
            : $"\n\nThe saved open-session state could not be restored: " +
                failure;
    }

    private async void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_shutdownCommitted)
        {
            return;
        }

        e.Cancel = true;
        if (Shell.IsClosing)
        {
            return;
        }

        Shell.IsClosing = true;
        if (!await TryShutdownAsync())
        {
            Shell.IsClosing = false;
            return;
        }

        _shutdownCommitted = true;
        // A store may finish synchronously. Let this Closing event unwind
        // before raising the final, committed close.
        _ = Dispatcher.BeginInvoke(Close);
    }

    private async Task<bool> TryShutdownAsync()
    {
        ApplicationQuitPlan quitPlan;
        try
        {
            var candidates = Sessions
                .Select(session => new QuitSessionCandidate(
                    session.Id,
                    session.LifecycleSnapshot))
                .ToArray();
            quitPlan = new ApplicationQuitPlanner().CreatePlan(
                _document.ShellPreferences,
                candidates);
        }
        catch (Exception exception) when (
            exception is InvalidOperationException or
                ArgumentException)
        {
            AppMessageBox.Show(
                this,
                $"NMT PuTTY could not create a safe shutdown plan.\n\n" +
                exception.Message,
                "Exit NMT PuTTY",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            return false;
        }

        if (quitPlan.RequiresConfirmation)
        {
            var ownedCount = Sessions.Count(
                session => session.Host.OwnsProcess);
            var externalCount = Sessions.Count(
                session => !session.Host.OwnsProcess);
            var pendingCount = quitPlan.Decisions.Count(
                decision =>
                    decision.Action ==
                    QuitSessionAction.CancelPendingOperation);
            var description =
                $"Close NMT PuTTY with {Sessions.Count} session tab(s) open?";
            if (ownedCount > 0)
            {
                description +=
                    $"\n\n{ownedCount} owned terminal process(es) will be ended.";
            }

            if (externalCount > 0)
            {
                description +=
                    $"\n\n{externalCount} externally attached terminal window(s) will be detached and left running.";
            }

            if (pendingCount > 0)
            {
                description +=
                    $"\n\n{pendingCount} pending terminal operation(s) will be cancelled.";
            }

            if (AppMessageBox.Show(
                    this,
                    description,
                    "Exit NMT PuTTY",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question) != MessageBoxResult.Yes)
            {
                return false;
            }
        }

        using (var transaction = await _workspaceTransactions.EnterAsync())
        {
            CaptureWindowPlacement();
            CaptureOpenProfileIds();
            try
            {
                await _store.SaveAsync(_document);
            }
            catch (Exception exception)
            {
                if (AppMessageBox.Show(
                        this,
                        $"The workspace could not be saved:\n\n{exception.Message}\n\nExit anyway?",
                        "Save failed",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Warning) != MessageBoxResult.Yes)
                {
                    return false;
                }
            }
        }

        var sessionsById = Sessions.ToDictionary(session => session.Id);
        Shell.Broadcast.CancelSendCommand.Execute(null);
        CancelAllPostConnectAutomation();
        var cleanedSessions = new List<TerminalSessionViewModel>();
        var cleanupFailures = new List<string>();
        foreach (var decision in quitPlan.Decisions)
        {
            if (sessionsById.TryGetValue(
                    decision.SessionId,
                    out var session))
            {
                session.Coordinator.CancelCurrentOperation();
            }
        }

        foreach (var decision in quitPlan.Decisions)
        {
            if (!sessionsById.TryGetValue(
                    decision.SessionId,
                    out var session))
            {
                continue;
            }

            try
            {
                await session.Coordinator.DisposeAsync();
                if (session.Host.IsAttached && !session.Host.OwnsProcess)
                {
                    throw new InvalidOperationException(
                        "The external terminal remained attached after " +
                        "lifecycle cleanup.");
                }

                cleanedSessions.Add(session);
            }
            catch (Exception exception)
            {
                cleanupFailures.Add(
                    $"{session.Title}: {exception.Message}");
            }
        }

        foreach (var session in cleanedSessions)
        {
            ForgetPostConnectAutomation(session.Id);
            try
            {
                session.DisposeHost(
                    host => RemoveElementFromParent(host.View));
            }
            catch (Exception exception)
            {
                cleanupFailures.Add(
                    $"{session.Title}: the terminal host could not be " +
                    $"released ({exception.Message})");
            }

            Sessions.Remove(session);
        }

        if (cleanedSessions.Count > 0)
        {
            if (Sessions.Count > 0 && SessionStrip.SelectedItem is null)
            {
                SessionStrip.SelectedIndex = 0;
            }

            UpdateSessionVisibility();
        }

        if (cleanupFailures.Count > 0)
        {
            var persistenceFailure =
                await PersistRemainingOpenSessionsAfterInterruptedShutdownAsync();
            var details = string.Join("\n", cleanupFailures.Select(
                failure => $"• {failure}"));
            if (persistenceFailure is not null)
            {
                details +=
                    $"\n\nThe remaining-session list could not be saved: " +
                    persistenceFailure;
            }

            AppMessageBox.Show(
                this,
                "NMT PuTTY could not safely finish shutting down every " +
                $"session. Sessions that did close were removed.\n\n{details}",
                "Exit NMT PuTTY",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            return false;
        }

        if (PuttyCloseWarningSuppression.RetryPendingCleanup() > 0 &&
            AppMessageBox.Show(
                this,
                "A temporary PuTTY launch session could not be removed. " +
                "Your saved PuTTY sessions were not changed.\n\n" +
                "Exit anyway?",
                "Temporary PuTTY session not removed",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            _ = await PersistRemainingOpenSessionsAfterInterruptedShutdownAsync();
            return false;
        }

        _hotkeyService?.Dispose();
        _hotkeyService = null;
        return true;
    }

    private async Task<string?>
        PersistRemainingOpenSessionsAfterInterruptedShutdownAsync()
    {
        using var transaction = await _workspaceTransactions.EnterAsync();
        CaptureOpenProfileIds();
        try
        {
            await _store.SaveAsync(_document);
            return null;
        }
        catch (Exception exception)
        {
            return exception.Message;
        }
    }
}
