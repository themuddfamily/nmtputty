using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using Microsoft.Win32;
using NmTputty.App.Interop;
using NmTputty.App.Services;
using NmTputty.App.ViewModels;
using NmTputty.Core.Automation;
using NmTputty.Core.Commands;
using NmTputty.Core.Lifecycle;
using NmTputty.Core.Security;
using NmTputty.Core.Services;
using NmTputty.Core.Sessions;
using NmTputty.Core.Sources;
using NmTputty.Core.Terminal;

namespace NmTputty.App;

// Selected-session commands: close, detach, reconnect, rename, duplicate,
// navigation and native terminal menus.
public partial class MainWindow
{
    private async void CloseTabButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: TerminalSessionViewModel session })
        {
            await CloseSessionAsync(session, true);
            e.Handled = true;
        }
    }

    private async void SessionStrip_PreviewMouseDown(
        object sender,
        MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle ||
            e.OriginalSource is not DependencyObject source ||
            FindVisualAncestor<ListBoxItem>(source)?.DataContext is not
                TerminalSessionViewModel session)
        {
            return;
        }

        await CloseSessionAsync(session, true);
        e.Handled = true;
    }

    private async void CloseSelectedSession()
    {
        if (SessionStrip.SelectedItem is TerminalSessionViewModel session)
        {
            await CloseSessionAsync(session, true);
        }
    }

    private async Task<bool> CloseSessionAsync(
        TerminalSessionViewModel session,
        bool confirm)
    {
        if (!_sessionsBeingRemoved.Add(session.Id))
        {
            return false;
        }

        try
        {
            var closeDescription = session.Host.OwnsProcess
                ? $"Close '{session.Title}' and end its terminal process?"
                : $"Close '{session.Title}' and detach its external terminal window?";
            if (confirm &&
                _document.Settings.ConfirmBeforeClosingSessions &&
                session.Host.IsAttached)
            {
                var confirmation = AppMessageBox.ShowWithCheckbox(
                    this,
                    closeDescription,
                    "Close session",
                    "Don't warn me again",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);
                if (confirmation.Result != MessageBoxResult.Yes)
                {
                    return false;
                }

                if (confirmation.IsChecked)
                {
                    using var transaction = await _workspaceTransactions
                        .EnterAsync();
                    var previousSetting =
                        _document.Settings.ConfirmBeforeClosingSessions;
                    _document.Settings.ConfirmBeforeClosingSessions = false;
                    if (!await SaveWorkspaceAsync())
                    {
                        _document.Settings.ConfirmBeforeClosingSessions =
                            previousSetting;
                    }
                }
            }

            var persistedState = await PersistSessionRemovalAsync(session);
            if (persistedState is null)
            {
                return false;
            }

            var coordinator = session.Coordinator;
            ForgetPostConnectAutomation(session.Id);
            coordinator.CancelCurrentOperation();
            try
            {
                await coordinator.DisposeAsync();
            }
            catch (Exception exception)
            {
                var rollbackFailure =
                    await RestoreSessionPersistenceAsync(persistedState);
                AppMessageBox.Show(
                    this,
                    $"The terminal could not be closed safely.\n\n" +
                    exception.Message + FormatPersistenceRollbackFailure(
                        rollbackFailure),
                    "Close session",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                return false;
            }

            var releaseFailure = RemoveSessionFromShell(session);
            if (releaseFailure is not null)
            {
                AppMessageBox.Show(
                    this,
                    $"The session was closed, but its host reported an " +
                    $"error while being released.\n\n" +
                    releaseFailure.Message,
                    "Close session",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }

            return true;
        }
        finally
        {
            _sessionsBeingRemoved.Remove(session.Id);
        }
    }

    private async void DetachSelectedSession()
    {
        if (SessionStrip.SelectedItem is not TerminalSessionViewModel session ||
            !session.Host.IsAttached ||
            !SupportsSessionAction(
                session,
                TerminalBackendAction.Detach))
        {
            return;
        }

        var coordinator = session.Coordinator;
        if (coordinator.Snapshot.Phase != TerminalLifecyclePhase.Running)
        {
            return;
        }

        if (!_sessionsBeingRemoved.Add(session.Id))
        {
            return;
        }

        try
        {
            var persistedState = await PersistSessionRemovalAsync(session);
            if (persistedState is null)
            {
                return;
            }

            ForgetPostConnectAutomation(session.Id);
            TerminalLifecycleSnapshot snapshot;
            try
            {
                snapshot = await coordinator.DetachAsync();
            }
            catch (Exception exception) when (
                exception is InvalidTerminalLifecycleTransitionException or
                    ObjectDisposedException or
                    OperationCanceledException)
            {
                var rollbackFailure =
                    await RestoreSessionPersistenceAsync(persistedState);
                AppMessageBox.Show(
                    this,
                    $"The external terminal could not be detached safely." +
                    $"\n\n{exception.Message}" +
                    FormatPersistenceRollbackFailure(rollbackFailure),
                    "Detach session",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                return;
            }

            if (snapshot.Phase != TerminalLifecyclePhase.Detached)
            {
                var rollbackFailure =
                    await RestoreSessionPersistenceAsync(persistedState);
                AppMessageBox.Show(
                    this,
                    "The external terminal could not be detached safely." +
                    FormatPersistenceRollbackFailure(rollbackFailure),
                    "Detach session",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                return;
            }

            Exception? releaseFailure = null;
            try
            {
                await coordinator.DisposeAsync();
            }
            catch (Exception exception)
            {
                releaseFailure = exception;
            }

            var hostReleaseFailure = RemoveSessionFromShell(session);
            if (releaseFailure is not null || hostReleaseFailure is not null)
            {
                AppMessageBox.Show(
                    this,
                    $"The terminal was detached, but its host reported an " +
                    $"error while being released.\n\n" +
                    (releaseFailure ?? hostReleaseFailure)!.Message,
                    "Detach session",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }
        finally
        {
            _sessionsBeingRemoved.Remove(session.Id);
        }
    }

    private Exception? RemoveSessionFromShell(
        TerminalSessionViewModel session)
    {
        var selectedIndex = Sessions.IndexOf(session);
        Exception? releaseFailure = null;
        try
        {
            session.DisposeHost(
                host => RemoveElementFromParent(host.View));
        }
        catch (Exception exception)
        {
            releaseFailure = exception;
        }

        Sessions.Remove(session);
        if (Sessions.Count > 0)
        {
            SessionStrip.SelectedIndex = Math.Min(
                Math.Max(0, selectedIndex - 1),
                Sessions.Count - 1);
        }

        UpdateSessionVisibility();
        return releaseFailure;
    }

    private async void ReconnectSelectedSession()
    {
        if (SessionStrip.SelectedItem is
                TerminalSessionViewModel { CanRelaunch: true } session &&
            SupportsSessionAction(
                session,
                TerminalBackendAction.Reconnect))
        {
            await ReconnectSessionAsync(session);
        }
    }

    private async void RetrySessionState_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (sender is not Button
            {
                Tag: TerminalSessionViewModel session
            } ||
            !Sessions.Contains(session) ||
            !session.CanRelaunch ||
            !SupportsSessionAction(
                session,
                TerminalBackendAction.Reconnect))
        {
            return;
        }

        SessionStrip.SelectedItem = session;
        await ReconnectSessionAsync(session);
    }

    private async Task ReconnectSessionAsync(
        TerminalSessionViewModel session)
    {
        var coordinator = session.Coordinator;
        if (coordinator.Snapshot.Phase is
                TerminalLifecyclePhase.Failed or
                TerminalLifecyclePhase.Exited or
                TerminalLifecyclePhase.Reconnecting)
        {
            coordinator.CancelCurrentOperation();
            try
            {
                var snapshot = await coordinator.RetryAsync();
                ApplyLifecyclePresentation(
                    session,
                    coordinator,
                    snapshot);
                StartPostConnectAutomation(
                    session,
                    coordinator,
                    snapshot);
            }
            catch (Exception exception) when (
                exception is InvalidTerminalLifecycleTransitionException or
                    ObjectDisposedException or
                    OperationCanceledException)
            {
                session.Status =
                    $"Reconnect failed: {exception.Message}";
            }

            return;
        }

        await ReplaceHostAsync(
            session,
            allowExecutablePrompt: true);
    }

    private void ShowSelectedSystemMenu()
    {
        if (SessionStrip.SelectedItem is TerminalSessionViewModel session)
        {
            ShowPuttySystemMenu(session);
        }
    }

    private void OpenSelectedTerminalSettings()
    {
        if (SessionStrip.SelectedItem is not
                TerminalSessionViewModel session ||
            !SupportsSessionAction(
                session,
                TerminalBackendAction.ChangeNativeSettings))
        {
            return;
        }

        try
        {
            session.Host.OpenSettings();
        }
        catch (InvalidOperationException exception)
        {
            StatusText.Text = exception.Message;
        }
        catch (Win32Exception exception)
        {
            StatusText.Text = exception.Message;
        }
    }

    private void SessionTab_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        // Select the tab and let WPF open its tab-actions context menu.
        if (sender is FrameworkElement { DataContext: TerminalSessionViewModel session })
        {
            SessionStrip.SelectedItem = session;
        }
    }

    private void ShowPuttySystemMenu(
        TerminalSessionViewModel session,
        NativeMenuAnchor? anchor = null)
    {
        if (!SupportsSessionAction(
                session,
                TerminalBackendAction.ShowNativeMenu))
        {
            StatusText.Text =
                $"{session.Title}'s terminal backend has no native menu.";
            return;
        }

        try
        {
            SessionStrip.SelectedItem = session;
            Action Scoped(Action execute) => () =>
            {
                if (Shell.IsClosing || !Sessions.Contains(session)) return;
                SessionStrip.SelectedItem = session;
                execute();
            };
            session.Host.ShowIntegratedMenu([
                new("NMT: Duplicate tab", session.CanRelaunch, Scoped(() => DuplicateSelectedSession()), "Duplicate Session"),
                new("NMT: Reconnect", session.CanRelaunch, Scoped(() => ReconnectSelectedSession()), "Restart Session"),
                new("NMT: Rename tab…", true, Scoped(() => RenameSelectedSession())),
                new("NMT: Send script…", true, Scoped(() => OpenSendScript())),
                new("NMT: Detach", session.Host.IsAttached, Scoped(() => DetachSelectedSession())),
                new("NMT: Close tab", true, Scoped(() => CloseSelectedSession()), "Close")
            ], anchor);
        }
        catch (InvalidOperationException)
        {
            StatusText.Text = $"{session.Title} is not connected.";
        }
        catch (Win32Exception exception)
        {
            StatusText.Text = exception.Message;
        }
    }

    private bool IsTerminalFocused() => Sessions.Any(session => session.Host.IsAttached && TerminalFocusInterop.ProcessHasFocus(session.Host.ProcessId));

    private void ToggleTerminalFocus()
    {
        // Invoking the command from the shell can activate it before the
        // click handler runs. Logical focus still identifies the terminal.
        var logicalFocus = FocusManager.GetFocusedElement(this);
        if (IsTerminalFocused() || Sessions.Any(session =>
                session.Host.IsAttached && ReferenceEquals(session.Host.View, logicalFocus)))
        {
            ++_terminalFocusRequestGeneration;
            var target = _lastApplicationFocus as UIElement;
            if (target is null || !target.IsVisible || !target.IsEnabled || !target.Focusable) target = SearchText;
            Keyboard.ClearFocus();
            FocusManager.SetFocusedElement(FocusManager.GetFocusScope(target), target);
            if (Window.GetWindow(target) is { } targetWindow)
                _ = TerminalFocusInterop.TryFocus(new WindowInteropHelper(targetWindow).Handle, activate: true);
            _ = Keyboard.Focus(target);
        }
        else if (SessionStrip.SelectedItem is TerminalSessionViewModel session)
        {
            if (Keyboard.FocusedElement is UIElement focused && focused is not HwndHost && !session.Host.View.IsKeyboardFocusWithin &&
                !SessionStrip.IsKeyboardFocusWithin && !SessionNavigator.IsKeyboardFocusWithin)
                _lastApplicationFocus = focused;
            Shell.IsStartPageRequested = false;
            UpdateSessionVisibility();
            QueueTerminalFocus(session);
        }
    }

    private void CycleSession(int offset)
    {
        if (Shell.SessionStrip.CycleIndex(SessionStrip.SelectedIndex, offset) is int next)
        {
            SessionStrip.SelectedIndex = next;
        }
    }

    private async void DuplicateSelectedSession()
    {
        if (SessionStrip.SelectedItem is TerminalSessionViewModel { CanRelaunch: true } session)
        {
            await OpenSessionAsync(
                session.Profile,
                includeInBroadcast: session.IncludeInBroadcast);
        }
    }

    private async void RenameSelectedSession()
    {
        if (SessionStrip.SelectedItem is not TerminalSessionViewModel session)
        {
            return;
        }

        var prompt = new SessionTitleWindow(session.Title)
        {
            Owner = this
        };
        if (prompt.ShowDialog() == true &&
            prompt.ResultTitle is { } title)
        {
            using var transaction = await _workspaceTransactions.EnterAsync();
            var previousTitle = session.PreferredTitle;
            var nextTitle =
                Shell.SessionStrip.MakeUniqueTitle(title, session);
            if (string.Equals(
                    previousTitle,
                    nextTitle,
                    StringComparison.Ordinal))
            {
                return;
            }

            session.SetPreferredTitle(nextTitle);
            CaptureOpenProfileIds();
            if (!await SaveWorkspaceAsync())
            {
                session.SetPreferredTitle(previousTitle);
                CaptureOpenProfileIds();
                return;
            }

            StatusText.Text = $"Renamed tab to {nextTitle}.";
        }
    }

    private async void OpenPuttyConfiguration()
    {
        if (!_terminalBackends.TryGet(
                BuiltInTerminalBackends.PuttyBackendId,
                out var registration))
        {
            AppMessageBox.Show(
                this,
                "The PuTTY backend is not registered.",
                "Could not open PuTTY",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        var puttyPath = await EnsureTerminalPathAsync(
            registration.Descriptor);
        if (puttyPath is null)
        {
            return;
        }

        try
        {
            using var process = Process.Start(
                new ProcessStartInfo
                {
                    FileName = puttyPath,
                    WorkingDirectory = Path.GetDirectoryName(puttyPath) ??
                        AppContext.BaseDirectory,
                    UseShellExecute = false
                }) ?? throw new InvalidOperationException(
                    "Windows did not start the PuTTY configuration process.");
        }
        catch (Exception exception)
        {
            AppMessageBox.Show(
                this,
                exception.Message,
                "Could not open PuTTY",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }
}
