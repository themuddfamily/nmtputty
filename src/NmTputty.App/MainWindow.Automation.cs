using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using NmTputty.App.Interop;
using NmTputty.App.Services;
using NmTputty.App.ViewModels;
using NmTputty.Core.Automation;
using NmTputty.Core.Lifecycle;
using NmTputty.Core.Models;
using NmTputty.Core.Security;
using NmTputty.Core.Sessions;
using NmTputty.Core.Sources;
using NmTputty.Core.Terminal;

namespace NmTputty.App;

// Send automation: credentials, special keys, Quick Send, Send script and
// attaching standalone windows.
public partial class MainWindow
{
    private async void SendCredential()
    {
        if (SessionStrip.SelectedItem is not TerminalSessionViewModel session ||
            !session.Host.IsAttached ||
            !SupportsSessionAction(
                session,
                TerminalBackendAction.SendText))
        {
            return;
        }

        var isSavedProfile = _document.Profiles.Any(
            profile => profile.Id == session.Profile.Id);
        var entry = new CredentialEntryWindow(
            session.Profile.Name,
            _credentialProviderDescriptor,
            allowCredentialStorage: isSavedProfile)
        {
            Owner = this
        };
        if (entry.ShowDialog() != true || entry.Result is not { } request)
        {
            return;
        }

        CancelPostConnectAutomation(session.Id);
        using (request)
        {
            var storageFailed = false;
            if (request.StoreCredential)
            {
                try
                {
                    await _credentialProvider.StoreAsync(
                        new CredentialReference(session.Profile.Id),
                        request.Credential);
                }
                catch (Exception exception) when (
                    exception is Win32Exception or
                        CredentialVaultUnavailableException or
                        InvalidOperationException or
                        ArgumentException)
                {
                    storageFailed = true;
                }
            }

            var service = new CredentialAutomationService(
                _credentialProvider,
                _automationSink,
                new CredentialAutomationOptions
                {
                    PreSendDelay = request.PreSendDelay,
                    SendEnter = request.SendEnter,
                });
            var result = await service.SendCredentialAsync(
                request.Credential,
                CreateAutomationTarget(session));
            PresentCredentialResult(session, result, storageFailed);
        }
    }

    private async void SendKey_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string keyName })
        {
            await SendKeyToSelectedSessionAsync(keyName);
        }
    }

    private void QuickSend_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && !QuickSendText.IsDropDownOpen)
        {
            e.Handled = true;
            QuickSend_Click(sender, e);
        }
    }

    private async void QuickSend_Click(object sender, RoutedEventArgs e)
    {
        await RunQuickSendAsync(QuickSendText.Text);
    }

    private async Task RunQuickSendAsync(string text)
    {
        if (Shell.Broadcast.IsSending || Shell.IsClosing || string.IsNullOrEmpty(text))
        {
            return;
        }

        var candidates = ResolveQuickSendCandidates();
        var targets = candidates.Where(session => session.Host.IsAttached && session.LifecycleSnapshot.Phase == TerminalLifecyclePhase.Running && SupportsSessionAction(session, TerminalBackendAction.SendText))
            .Select(CreateAutomationTarget).ToArray();
        if (targets.Length == 0)
        {
            StatusText.Text = "Open a connected session before using Quick Send.";
            return;
        }

        try
        {
            var plan = QuickSendPlan.Create(text, _scriptCompiler);
            using var cancellation = Shell.Broadcast.BeginSend();
            StatusText.Text = $"Quick Send running for {targets.Length} session(s)…";
            var result = await new TerminalAutomationExecutor(_automationSink,
                new TerminalAutomationExecutorOptions { MaximumTargets = TerminalAutomationExecutorOptions.AbsoluteMaximumTargets })
                .ExecuteAsync(plan, targets, cancellation.Token);
            StatusText.Text = $"Quick Send completed for {result.CompletedCount} session(s); {result.FailedCount} failed; {result.CancelledCount} cancelled.";
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Quick Send cancelled.";
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException or InvalidOperationException)
        {
            AppMessageBox.Show(this, exception.Message, "Quick Send", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        finally
        {
            Shell.Broadcast.EndSend();
        }
    }

    private async Task SendKeyToSelectedSessionAsync(string keyName)
    {
        if (!Enum.TryParse<TerminalAutomationKey>(
                keyName,
                ignoreCase: false,
                out var key) ||
            !Enum.IsDefined(key) ||
            SessionStrip.SelectedItem is not
                TerminalSessionViewModel session ||
            !SupportsSessionAction(
                session,
                TerminalBackendAction.SendSpecialKey))
        {
            return;
        }

        TerminalAutomationDeliveryStatus result;
        try
        {
            result = await _automationSink.SendKeyAsync(
                CreateAutomationTarget(session),
                key,
                CancellationToken.None);
        }
        catch (Exception exception) when (
            exception is InvalidOperationException or
                Win32Exception or
                TimeoutException)
        {
            StatusText.Text =
                $"Could not send {keyName} to {session.Title}: " +
                exception.Message;
            return;
        }

        StatusText.Text = result switch
        {
            TerminalAutomationDeliveryStatus.Delivered =>
                $"Sent {TerminalAutomationKeys.DisplayName(key)} to {session.Title}.",
            TerminalAutomationDeliveryStatus.GenerationMismatch =>
                $"{session.Title} reconnected before {keyName} was sent.",
            _ => $"{session.Title} is not available for key delivery.",
        };
    }

    private async void SendStoredCredential()
    {
        if (SessionStrip.SelectedItem is not TerminalSessionViewModel session ||
            !session.Host.IsAttached ||
            !SupportsSessionAction(
                session,
                TerminalBackendAction.SendText))
        {
            return;
        }

        CancelPostConnectAutomation(session.Id);
        var result = await new CredentialAutomationService(
                _credentialProvider,
                _automationSink)
            .SendStoredCredentialAsync(
                session.Profile.Id,
                CreateAutomationTarget(session));
        PresentCredentialResult(session, result);
    }

    private async void ForgetStoredCredential()
    {
        if (SessionStrip.SelectedItem is not TerminalSessionViewModel session)
        {
            return;
        }

        if (AppMessageBox.Show(
                this,
                CredentialProviderPresentation.CreateForgetPrompt(
                    _credentialProviderDescriptor,
                    session.Profile.Name),
                "Forget stored credential",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }

        CancelPostConnectAutomation(session.Id);
        try
        {
            var removed = await _credentialProvider.DeleteAsync(
                new CredentialReference(session.Profile.Id));
            StatusText.Text = removed
                ? $"Forgot the stored credential for {session.Title}."
                : $"No stored credential exists for {session.Title}.";
        }
        catch (Exception exception) when (
            exception is Win32Exception or CredentialVaultUnavailableException)
        {
            AppMessageBox.Show(
                this,
                CredentialProviderPresentation.CreateUnavailableMessage(
                    _credentialProviderDescriptor),
                "Forget stored credential",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private TerminalAutomationTarget CreateAutomationTarget(
        TerminalSessionViewModel session)
    {
        return new TerminalAutomationTarget(
            session.Id,
            session.OperationGeneration);
    }

    private TerminalAutomationEndpoint? ResolveAutomationEndpoint(
        Guid sessionId)
    {
        var session = Sessions.FirstOrDefault(candidate =>
            candidate.Id == sessionId);
        var backend = session is null
            ? null
            : ResolveSessionBackend(session);
        return session is null || backend is null
            ? null
            : new TerminalAutomationEndpoint(session, backend);
    }

    private void PresentCredentialResult(
        TerminalSessionViewModel session,
        CredentialAutomationResult result,
        bool storageFailed = false)
    {
        var message = result.Kind switch
        {
            CredentialAutomationOutcomeKind.Delivered =>
                $"Credential sent to {session.Title}.",
            CredentialAutomationOutcomeKind.TextDeliveredButSubmitFailed =>
                $"Credential text reached {session.Title}, but Enter was not sent.",
            CredentialAutomationOutcomeKind.NoStoredCredential =>
                $"No credential is stored for {session.Title}.",
            CredentialAutomationOutcomeKind.TargetUnavailable =>
                $"{session.Title} is no longer available.",
            CredentialAutomationOutcomeKind.GenerationMismatch =>
                $"{session.Title} reconnected before the credential was sent.",
            CredentialAutomationOutcomeKind.VaultUnavailable =>
                CredentialProviderPresentation.CreateUnavailableMessage(
                    _credentialProviderDescriptor),
            CredentialAutomationOutcomeKind.Cancelled =>
                "Credential delivery was cancelled.",
            _ => result.MayHaveDeliveredText
                ? "Credential delivery failed after text delivery may have started."
                : "Credential delivery failed.",
        };
        if (storageFailed)
        {
            message += " The credential could not be stored.";
        }

        StatusText.Text = message;
        if (result.Kind is not (
                CredentialAutomationOutcomeKind.Delivered or
                CredentialAutomationOutcomeKind.Cancelled))
        {
            AppMessageBox.Show(
                this,
                message,
                "Credential delivery",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void PresentBulkCredentialUpdateResult(
        CredentialBulkUpdateResult result)
    {
        var message = result.Kind switch
        {
            CredentialBulkUpdateOutcomeKind.Completed =>
                $"Stored the credential for {result.UpdatedCount} server(s).",
            CredentialBulkUpdateOutcomeKind.FailedNoChanges =>
                "The existing credentials could not be read. No credential was changed.",
            CredentialBulkUpdateOutcomeKind.RolledBack =>
                "The update failed. Every attempted credential change was restored.",
            CredentialBulkUpdateOutcomeKind.Cancelled when result.RolledBackCount > 0 =>
                "The update was cancelled. Every attempted credential change was restored.",
            CredentialBulkUpdateOutcomeKind.Cancelled =>
                "The update was cancelled before any credential changed.",
            CredentialBulkUpdateOutcomeKind.RollbackFailed =>
                $"The update failed and {result.RollbackFailedCount} credential " +
                "entry or entries could not be confirmed as restored. Review the " +
                "selected servers individually.",
            _ => "The credential update failed.",
        };

        StatusText.Text = message;
        AppMessageBox.Show(
            this,
            message,
            "Set stored credentials",
            MessageBoxButton.OK,
            result.Kind == CredentialBulkUpdateOutcomeKind.Completed
                ? MessageBoxImage.Information
                : MessageBoxImage.Warning);
    }

    private async Task<int> RetryPendingCredentialDeletionsAsync()
    {
        var reconciledQueue = CredentialCleanupQueuePolicy.Reconcile(
                _document.PendingCredentialDeletionProfileIds,
                _document.Profiles.Select(profile => profile.Id))
            .ToList();
        var queueChanged = !_document.PendingCredentialDeletionProfileIds
            .SequenceEqual(reconciledQueue);
        _document.PendingCredentialDeletionProfileIds = reconciledQueue;
        var queuedIds = reconciledQueue.ToArray();
        if (queuedIds.Length == 0)
        {
            if (queueChanged)
            {
                using var queueTransaction = await _workspaceTransactions
                    .EnterAsync();
                _ = await SaveWorkspaceAsync();
            }

            return 0;
        }

        var result = await new CredentialCleanupService(_credentialProvider)
            .RetryAsync(queuedIds);
        if (result.CompletedProfileIds.Count == 0)
        {
            return result.PendingProfileIds.Count;
        }

        using var transaction = await _workspaceTransactions.EnterAsync();
        var previousQueue = _document.PendingCredentialDeletionProfileIds;
        var completed = result.CompletedProfileIds.ToHashSet();
        _document.PendingCredentialDeletionProfileIds = previousQueue
            .Where(profileId => !completed.Contains(profileId))
            .Distinct()
            .ToList();
        if (!await SaveWorkspaceAsync())
        {
            _document.PendingCredentialDeletionProfileIds = previousQueue;
        }

        return _document.PendingCredentialDeletionProfileIds.Count;
    }

    private async void AttachTerminalWindow()
    {
        IReadOnlyList<AttachablePuttyWindow> Discover()
        {
            var hostedProcessIds = Sessions
                .Select(session => session.Host.ProcessId)
                .Where(processId => processId.HasValue)
                .Select(processId => processId!.Value)
                .ToHashSet();
            return PuttyWindowDiscovery.FindAttachableWindows(
                _terminalBackends,
                hostedProcessIds);
        }

        var chooser = new AttachPuttyWindowWindow(Discover)
        {
            Owner = this
        };
        if (chooser.ShowDialog() != true || chooser.SelectedWindows.Count == 0)
        {
            return;
        }

        var failures = new List<string>();
        var attachedCount = 0;
        foreach (var selected in chooser.SelectedWindows)
        {
            if (Shell.IsClosing)
            {
                break;
            }

            var failure = await AttachExistingWindowAsync(selected);
            if (failure is null)
            {
                attachedCount++;
            }
            else
            {
                failures.Add(selected.DisplayTitle + ": " + failure);
            }
        }

        StatusText.Text = $"Attached {attachedCount} window(s); {failures.Count} failed.";
        if (failures.Count > 0)
        {
            AppMessageBox.Show(this, string.Join(Environment.NewLine, failures), "Attach terminal windows",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async Task<string?> AttachExistingWindowAsync(AttachablePuttyWindow selected)
    {
        if (Sessions.Any(session => session.Host.ProcessId == selected.ProcessId))
        {
            return "That terminal process is already attached.";
        }

        Process? process = null;
        try
        {
            var registration = _terminalBackends.GetRequired(
                selected.TerminalBackendId);
            process = Process.GetProcessById(selected.ProcessId);
            var host = registration.AttachExisting(
                process,
                selected.Handle);
            process = null;
            var profile = new ConnectionProfile
            {
                TerminalBackendId = selected.TerminalBackendId,
                Name = selected.DisplayTitle,
                Protocol = ConnectionProtocol.Raw
            };
            return await AddHostedSessionAsync(profile, host, false)
                ? null : "The terminal window could not be hosted.";
        }
        catch (Exception exception) when (
            exception is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return exception.Message;
        }
        finally
        {
            process?.Dispose();
        }
    }

    private void OpenSendScript()
    {
        if (Sessions.Count == 0)
        {
            AppMessageBox.Show(
                this,
                "Open at least one session first.",
                "Send script",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        if (_sendScriptWindow is not null)
        {
            _sendScriptWindow.Activate();
            return;
        }

        var window = new SendScriptWindow(
            Sessions,
            _automationSink,
            PersistBroadcastSelectionAsync,
            _scriptCompiler,
            PersistBroadcastSelectionsAsync)
        {
            Owner = this
        };
        _sendScriptWindow = window;
        window.Closed += (_, _) => _sendScriptWindow = null;
        window.Show();
    }

    private async Task<bool> PersistBroadcastSelectionAsync(
        TerminalSessionViewModel session,
        bool include)
    {
        if (!Sessions.Contains(session))
        {
            return false;
        }

        using var transaction = await _workspaceTransactions.EnterAsync();
        if (!Sessions.Contains(session))
        {
            return false;
        }

        return await _broadcastSelectionPersistence.ApplyAsync(
            session,
            include,
            CaptureOpenProfileIds,
            SaveWorkspaceAsync);
    }

    private async Task<bool> PersistBroadcastSelectionsAsync(
        IReadOnlyDictionary<TerminalSessionViewModel, bool> selection)
    {
        using var transaction = await _workspaceTransactions.EnterAsync();
        if (selection.Keys.Any(session => !Sessions.Contains(session)))
        {
            return false;
        }

        return await _broadcastSelectionPersistence.ApplyManyAsync(
            selection, CaptureOpenProfileIds, SaveWorkspaceAsync);
    }
}
