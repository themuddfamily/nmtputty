using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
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
using NmTputty.Core.Security;
using NmTputty.Core.Services;
using NmTputty.Core.Sessions;
using NmTputty.Core.Terminal;

namespace NmTputty.App;

// Opening connections: connect commands, Quick connect, batch connect and
// hosting a new terminal.
public partial class MainWindow
{
    private async void ConnectHighlighted()
        => await ConnectHighlightedAsync();

    private async Task ConnectHighlightedAsync()
    {
        var roots = Shell.ServerTree.HighlightedRoots().ToHashSet();
        if (roots.Count == 0) { StatusText.Text = "Highlight a server or folder to connect."; return; }
        if (roots.Count == 1 && _document.Profiles.SingleOrDefault(profile => roots.Contains(profile.Id)) is { } selected)
        {
            await OpenSessionAsync(selected);
            return;
        }
        await ConnectBatchAsync(_document.Profiles.Where(profile => Shell.ServerTree.HighlightedIds.Contains(profile.Id)).Select(profile => profile.Id),
            _document.Folders.Where(folder => roots.Contains(folder.Id)).Select(folder => folder.Id), includeDisabledExplicitSelections: true);
    }

    private async void ConnectChecked()
    {
        var profiles = _document.Profiles
            .Where(profile => Shell.ServerTree.BatchProfileIds.Contains(profile.Id))
            .OrderBy(profile => profile.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
        if (profiles.Length == 0)
        {
            StatusText.Text = "Check one or more servers in the tree first.";
            return;
        }

        await ConnectBatchAsync(
            profiles.Select(profile => profile.Id),
            []);
    }

    private async void UpdateCheckedServers()
    {
        var profiles = _document.Profiles
            .Where(profile => Shell.ServerTree.BatchProfileIds.Contains(profile.Id))
            .OrderBy(profile => profile.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
        if (profiles.Length == 0)
        {
            StatusText.Text = "Check one or more servers in the tree first.";
            return;
        }

        if (profiles.Length > CredentialBulkUpdateService.MaximumTargets)
        {
            AppMessageBox.Show(
                this,
                $"Credential updates are limited to " +
                $"{CredentialBulkUpdateService.MaximumTargets} servers at a time.",
                "Set stored credentials",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        var entry = new BulkCredentialUpdateWindow(
            profiles
                .Select(profile => string.IsNullOrWhiteSpace(profile.Host)
                    ? profile.Name
                    : $"{profile.Name} ({profile.Host})")
                .ToArray(),
            _credentialProviderDescriptor)
        {
            Owner = this
        };
        if (entry.ShowDialog() != true)
        {
            return;
        }

        CancelPostConnectAutomationForProfiles(
            profiles.Select(profile => profile.Id));
        using (entry.Credential)
        {
            using var transaction = await _workspaceTransactions.EnterAsync();
            var result = await new ProfileBulkUpdateService(_credentialProvider)
                .ApplyAsync(profiles, entry.Username, entry.Credential, SaveWorkspaceAsync);
            if (result.Outcome == ProfileBulkUpdateOutcome.Completed)
            {
                StatusText.Text = $"Updated {result.UsernameCount} username(s) and {result.Credentials?.UpdatedCount ?? 0} credential(s).";
            }
            else if (result.Outcome == ProfileBulkUpdateOutcome.RollbackFailed)
            {
                AppMessageBox.Show(this, "The update failed and recovery was incomplete. Review the selected usernames and stored credentials before reconnecting.",
                    "Update checked servers", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            else if (result.Credentials is { } credentials)
            {
                PresentBulkCredentialUpdateResult(credentials);
            }

            RebuildTree();
        }
    }

    /// <summary>
    /// Moves focus or closes the Quick connect flyout after the view model
    /// validated the fields and tried to open the connection.
    /// </summary>
    private void QuickConnect_Completed(object? sender, QuickConnectOutcome outcome)
    {
        _ = sender;
        switch (outcome)
        {
            case QuickConnectOutcome.MissingHost:
                QuickHost.Focus();
                break;
            case QuickConnectOutcome.InvalidPort:
                AppMessageBox.Show(this, QuickConnectRequest.InvalidPortMessage, "Quick connect");
                QuickPort.Focus();
                break;
            case QuickConnectOutcome.Opened:
                QuickConnectPopup.IsOpen = false;
                break;
            case QuickConnectOutcome.Failed:
                QuickHost.SelectAll();
                break;
        }
    }

    private async Task<bool> OpenSessionAsync(
        ConnectionProfile source,
        Guid? sessionId = null,
        string? restoredTitle = null,
        bool includeInBroadcast = true)
    {
        var backendSelection = source.ResolveTerminalBackend(
            _terminalBackends.Descriptors);
        if (!backendSelection.CanLaunch)
        {
            var requestedBackend = string.IsNullOrWhiteSpace(source.TerminalBackendId)
                ? _terminalBackends.Descriptors.Default.Id
                : source.TerminalBackendId;
            AppMessageBox.Show(
                this,
                $"Terminal backend '{requestedBackend}' is unavailable or cannot launch sessions.",
                "Cannot connect",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return false;
        }

        var backend = backendSelection.Backend!;
        var registration = _terminalBackends.GetRequired(backend.Id);
        var terminalPath = await EnsureTerminalPathAsync(backend);
        if (terminalPath is null)
        {
            return false;
        }

        ILifecycleTerminalHost host;
        try
        {
            host = registration.CreateOwnedHost(
                terminalPath,
                source);
        }
        catch (Exception exception)
        {
            AppMessageBox.Show(this, exception.Message, "Cannot connect", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        var profile = source.Copy();
        var opened = await AddHostedSessionAsync(
            profile,
            host,
            true,
            sessionId,
            restoredTitle,
            includeInBroadcast);
        if (opened)
        {
            using var transaction = await _workspaceTransactions.EnterAsync();
            var previous = _document.RecentConnections;
            _document.RecentConnections = RecentConnectionHistory.Record(previous, source,
                _document.Profiles.Any(item => item.Id == source.Id), DateTimeOffset.UtcNow);
            if (!await SaveWorkspaceAsync()) _document.RecentConnections = previous;
            RefreshStartPage();
        }
        return opened;
    }

    private async Task ConnectBatchAsync(
        IEnumerable<Guid> selectedProfileIds,
        IEnumerable<Guid> selectedFolderIds,
        bool includeDisabledExplicitSelections = false)
    {
        if (_connectingBatch)
        {
            StatusText.Text = "A connection batch is already starting.";
            return;
        }

        ConnectionBatchPlan plan;
        try
        {
            var folders = _document.Folders
                .Select((folder, order) => new ConnectionFolderNode(
                    folder.Id,
                    folder.ParentId,
                    order,
                    folder.Name));
            var profileOrderOffset = _document.Folders.Count;
            var profiles = _document.Profiles
                .Select((profile, order) => new ConnectionProfileNode(
                    profile.Id,
                    profile.FolderId,
                    profileOrderOffset + order,
                    profile.IncludeInBatch,
                    profile.Name));
            plan = new ConnectionBatchPlanner().Plan(
                folders,
                profiles,
                selectedProfileIds,
                selectedFolderIds,
                includeDisabledExplicitSelections);
        }
        catch (Exception exception) when (
            exception is InvalidOperationException
                or KeyNotFoundException
                or ArgumentException)
        {
            AppMessageBox.Show(
                this,
                exception.Message,
                "Cannot connect",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        if (plan.IsEmpty)
        {
            StatusText.Text = plan.SkippedDisabledProfileIds.Count > 0
                ? "Every selected profile is disabled."
                : "The selection contains no connection profiles.";
            return;
        }

        _connectingBatch = true;
        RefreshCommandAvailability();
        try
        {
            var profilesById = _document.Profiles.ToDictionary(
                profile => profile.Id);
            var result = await new ConnectionBatchExecutor().ExecuteAsync(
                plan,
                async (profileId, cancellationToken) =>
                {
                    var profile = profilesById[profileId];
                    var openTask = await Dispatcher.InvokeAsync(
                        () => OpenSessionAsync(profile),
                        System.Windows.Threading.DispatcherPriority.Normal,
                        cancellationToken);
                    if (!await openTask.ConfigureAwait(false))
                    {
                        throw new InvalidOperationException(
                            "The terminal session was not opened.");
                    }
                });

            StatusText.Text =
                $"Opened {result.ConnectedCount} session(s)" +
                (result.FailedCount > 0
                    ? $"; {result.FailedCount} failed"
                    : string.Empty) +
                (result.SkippedDisabledProfileIds.Count > 0
                    ? $"; {result.SkippedDisabledProfileIds.Count} disabled"
                    : string.Empty) +
                ".";
        }
        finally
        {
            _connectingBatch = false;
            RefreshCommandAvailability();
        }
    }

    private async Task<bool> AddHostedSessionAsync(
        ConnectionProfile profile,
        ILifecycleTerminalHost host,
        bool canRelaunch,
        Guid? sessionId = null,
        string? restoredTitle = null,
        bool includeInBroadcast = true)
    {
        var coordinator = CreateTerminalCoordinator(
            host,
            profile,
            canRelaunch);
        var session = new TerminalSessionViewModel(
            profile,
            Shell.SessionStrip.MakeUniqueTitle(
                string.IsNullOrWhiteSpace(restoredTitle) ? profile.Name : restoredTitle),
            host,
            coordinator,
            canRelaunch,
            sessionId,
            includeInBroadcast)
        {
            Status = canRelaunch ? "Starting" : "Attaching"
        };
        ConfigureHost(session, host);
        ConfigureCoordinator(session, coordinator);
        Sessions.Add(session);
        TerminalSurface.Children.Add(host.View);
        Panel.SetZIndex(host.View, Sessions.Count);
        SessionStrip.SelectedItem = session;
        await Dispatcher.InvokeAsync(() => UpdateSessionVisibility(), System.Windows.Threading.DispatcherPriority.Render);
        StatusText.Text = canRelaunch
            ? $"Opening {profile.Name}…"
            : $"Attaching {profile.Name}…";

        var snapshot = canRelaunch
            ? await coordinator.StartOwnedAsync()
            : await coordinator.AttachAsync();
        ApplyLifecyclePresentation(session, coordinator, snapshot);
        StartPostConnectAutomation(session, coordinator, snapshot);

        return snapshot.Phase == TerminalLifecyclePhase.Running;
    }

    private async Task<string?> EnsureTerminalPathAsync(
        TerminalBackendDescriptor backend)
    {
        var located = TerminalExecutableResolver.Find(
            _document.Settings,
            backend);
        if (located is not null)
        {
            TerminalExecutableResolver.Remember(
                _document.Settings,
                backend,
                located);
            return located;
        }

        var accepted = await ShowSettingsAsync(
            SettingsCategory.Terminal,
            backend);
        if (accepted is null)
        {
            return null;
        }

        located = TerminalExecutableResolver.Find(accepted, backend);
        if (located is null)
        {
            AppMessageBox.Show(
                this,
                $"Choose an executable for the '{backend.DisplayName}' terminal backend.",
                "Cannot connect",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }

        return located;
    }
}
