using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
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

// Terminal lifecycle: coordinators, host replacement, process exit and
// post-connect automation.
public partial class MainWindow
{
    private TerminalLifecycleCoordinator CreateTerminalCoordinator(
        ILifecycleTerminalHost host,
        ConnectionProfile profile,
        bool canRelaunch)
    {
        var machine = new TerminalLifecycleMachine(
            TerminalReconnectSettings.ForProfile(_document.Settings, profile, canRelaunch),
            TerminalReconnectSettings.ExitPolicy(_document.Settings, profile, canRelaunch));
        return new TerminalLifecycleCoordinator(host, machine);
    }

    private void ConfigureCoordinator(
        TerminalSessionViewModel session,
        TerminalLifecycleCoordinator coordinator)
    {
        coordinator.Machine.Changed += snapshot =>
        {
            BackgroundTaskObserver.Dispatch(
                Dispatcher,
                () =>
                    ApplyLifecyclePresentation(
                        session,
                        coordinator,
                        snapshot),
                "Updating terminal state");
        };
        coordinator.FailureObserved += failure =>
        {
            BackgroundTaskObserver.Dispatch(
                Dispatcher,
                () =>
                {
                    if (!ReferenceEquals(session.Coordinator, coordinator) ||
                        !Sessions.Contains(session))
                    {
                        return;
                    }

                    StatusText.Text =
                        $"{session.Title}: {failure.Message} ({failure.Code})";
                },
                "Reporting a terminal failure");
        };
    }

    private void ApplyLifecyclePresentation(
        TerminalSessionViewModel session,
        TerminalLifecycleCoordinator coordinator,
        TerminalLifecycleSnapshot snapshot)
    {
        if (!ReferenceEquals(session.Coordinator, coordinator) ||
            !Sessions.Contains(session))
        {
            return;
        }

        var current = coordinator.Snapshot;
        if (current.OperationGeneration != snapshot.OperationGeneration ||
            current.Phase != snapshot.Phase)
        {
            return;
        }

        session.Status = snapshot.Phase switch
        {
            TerminalLifecyclePhase.Created => "Created",
            TerminalLifecyclePhase.Starting
                when snapshot.IsReconnectOperation =>
                $"Reconnect attempt {snapshot.ReconnectAttempt}",
            TerminalLifecyclePhase.Starting => "Launching terminal process",
            TerminalLifecyclePhase.DiscoveringWindow =>
                "Discovering terminal window",
            TerminalLifecyclePhase.Hosting => "Hosting terminal window",
            TerminalLifecyclePhase.Running => "Connected",
            TerminalLifecyclePhase.Reconnecting =>
                $"Waiting to reconnect (attempt {snapshot.ReconnectAttempt})",
            TerminalLifecyclePhase.Detached => "Detached",
            TerminalLifecyclePhase.Exited => "Disconnected",
            TerminalLifecyclePhase.Failed =>
                snapshot.Failure?.Message ?? "Terminal failed",
            TerminalLifecyclePhase.Disposing => "Closing",
            TerminalLifecyclePhase.Disposed => "Closed",
            _ => snapshot.Phase.ToString(),
        };
        StatusText.Text = $"{session.Title}: {session.Status}";
        UpdateSessionVisibility();
    }

    private void ConfigureHost(TerminalSessionViewModel session, ITerminalHost host)
    {
        host.StatusChanged += (source, status) =>
        {
            if (ReferenceEquals(session.Host, source))
            {
                session.Status = status;
                StatusText.Text = $"{session.Title}: {status}";
            }
        };
        host.Attached += source =>
        {
            if (!ReferenceEquals(session.Host, source) || !Sessions.Contains(session))
            {
                return;
            }

            UpdateSessionVisibility();
        };
        host.ProcessExited += source =>
        {
            if (Shell.IsClosing ||
                source.IsDetached ||
                !ReferenceEquals(session.Host, source) ||
                !Sessions.Contains(session))
            {
                return;
            }

            var coordinator = session.Coordinator;
            if (coordinator.Snapshot.Phase != TerminalLifecyclePhase.Running)
            {
                return;
            }

            BackgroundTaskObserver.Observe(
                HandleCoordinatedProcessExitAsync(
                    session,
                    source,
                    coordinator),
                Dispatcher,
                "Handling a terminal exit");
        };
        host.TerminalTitleChanged += (source, title) =>
        {
            if (!ReferenceEquals(session.Host, source) ||
                !Sessions.Contains(session))
            {
                return;
            }

            session.SetTerminalWindowTitle(title);
        };
        host.SetTitleTracking(true);
    }

    private async Task HandleCoordinatedProcessExitAsync(
        TerminalSessionViewModel session,
        ITerminalHost source,
        TerminalLifecycleCoordinator coordinator)
    {
        await Dispatcher.InvokeAsync(
            () => CancelPostConnectAutomation(session.Id));

        TerminalLifecycleSnapshot snapshot;
        try
        {
            snapshot = await coordinator.HandleProcessExitAsync(
                source.LastExitKind ?? TerminalExitKind.Unexpected);
        }
        catch (Exception exception) when (
            exception is InvalidTerminalLifecycleTransitionException or
                ObjectDisposedException or
                OperationCanceledException)
        {
            return;
        }

        await Dispatcher.InvokeAsync(() =>
        {
            if (Shell.IsClosing ||
                !ReferenceEquals(session.Host, source) ||
                !ReferenceEquals(session.Coordinator, coordinator) ||
                !Sessions.Contains(session))
            {
                return;
            }

            ApplyLifecyclePresentation(session, coordinator, snapshot);
            if (snapshot.Phase == TerminalLifecyclePhase.Running)
            {
                StartPostConnectAutomation(session, coordinator, snapshot);
                return;
            }

            if (snapshot.Phase == TerminalLifecyclePhase.Exited &&
                snapshot.PendingExitAction == TerminalExitAction.CloseTab)
            {
                BackgroundTaskObserver.Observe(
                    CloseSessionAsync(session, false),
                    Dispatcher,
                    "Closing an exited session");
            }
        });
    }

    private async Task ReplaceHostAsync(
        TerminalSessionViewModel session,
        bool allowExecutablePrompt)
    {
        var replacement = await TryPrepareReplacementHostAsync(
            session,
            allowExecutablePrompt);
        if (replacement is null)
        {
            return;
        }

        CancelPostConnectAutomation(session.Id);
        var previousCoordinator = session.Coordinator;
        try
        {
            await previousCoordinator.DisposeAsync();
        }
        catch (Exception exception)
        {
            replacement.Coordinator.CancelCurrentOperation();
            await replacement.Coordinator.DisposeAsync();
            replacement.Host.Dispose();
            session.Status =
                $"Failed to close the previous terminal: " +
                exception.Message;
            return;
        }

        session.ReplaceHost(
            replacement.Host,
            replacement.Coordinator,
            previous => RemoveElementFromParent(previous.View));
        TerminalSurface.Children.Add(replacement.Host.View);
        Panel.SetZIndex(replacement.Host.View, Sessions.Count + 1);
        UpdateSessionVisibility();
        await Dispatcher.InvokeAsync(
            () => UpdateSessionVisibility(),
            System.Windows.Threading.DispatcherPriority.Render);
        var snapshot = await replacement.Coordinator.StartOwnedAsync();
        ApplyLifecyclePresentation(
            session,
            replacement.Coordinator,
            snapshot);
        StartPostConnectAutomation(
            session,
            replacement.Coordinator,
            snapshot);
    }

    private async Task<PreparedTerminalHost?> TryPrepareReplacementHostAsync(
        TerminalSessionViewModel session,
        bool allowExecutablePrompt)
    {
        if (!session.CanRelaunch)
        {
            session.Status = "Attached sessions cannot be relaunched";
            return null;
        }

        var backendSelection = session.Profile.ResolveTerminalBackend(
            _terminalBackends.Descriptors);
        if (!backendSelection.CanLaunch)
        {
            session.Status = "Failed: terminal backend is unavailable";
            return null;
        }

        var terminalPath = allowExecutablePrompt
            ? await EnsureTerminalPathAsync(backendSelection.Backend!)
            : TerminalExecutableResolver.Find(
                _document.Settings,
                backendSelection.Backend!);
        if (terminalPath is null)
        {
            session.Status = "Failed: terminal executable is unavailable";
            return null;
        }

        ILifecycleTerminalHost host;
        try
        {
            var registration = _terminalBackends.GetRequired(
                backendSelection.Backend!.Id);
            host = registration.CreateOwnedHost(
                terminalPath,
                session.Profile);
        }
        catch (Exception exception)
        {
            session.Status = $"Failed: {exception.Message}";
            return null;
        }

        var coordinator = CreateTerminalCoordinator(
            host,
            session.Profile,
            canRelaunch: true);
        ConfigureHost(session, host);
        ConfigureCoordinator(session, coordinator);
        return new PreparedTerminalHost(host, coordinator);
    }

    private async Task RunScriptForTargetsAsync(
        IReadOnlyCollection<TerminalAutomationTarget> targets,
        string script,
        CancellationToken cancellationToken)
    {
        TerminalAutomationPlan plan;
        try
        {
            plan = _scriptCompiler.Compile(script);
        }
        catch (Exception exception) when (
            exception is FormatException or ArgumentOutOfRangeException)
        {
            StatusText.Text = $"Startup script: {exception.Message}";
            return;
        }

        try
        {
            var result = await new TerminalAutomationExecutor(
                    _automationSink,
                    new TerminalAutomationExecutorOptions
                    {
                        MaximumTargets =
                            TerminalAutomationExecutorOptions
                                .AbsoluteMaximumTargets,
                    })
                .ExecuteAsync(plan, targets, cancellationToken);
            if (result.FailedCount > 0)
            {
                StatusText.Text =
                    $"Startup script failed for {result.FailedCount} session(s).";
            }
        }
        catch (Exception exception) when (
            exception is Win32Exception or
                TimeoutException or
                InvalidOperationException or
                ArgumentException)
        {
            StatusText.Text = $"Startup script failed: {exception.Message}";
        }
    }

    private void StartPostConnectAutomation(
        TerminalSessionViewModel session,
        TerminalLifecycleCoordinator coordinator,
        TerminalLifecycleSnapshot snapshot)
    {
        if (snapshot.Phase != TerminalLifecyclePhase.Running ||
            !ReferenceEquals(session.Coordinator, coordinator) ||
            !Sessions.Contains(session))
        {
            return;
        }

        var current = coordinator.Snapshot;
        if (current.Phase != TerminalLifecyclePhase.Running ||
            current.OperationGeneration != snapshot.OperationGeneration)
        {
            return;
        }

        var autoLoginEnabled = session.Profile.AutoLoginEnabled;
        var startupScript = session.Profile.StartupScript;
        if (!autoLoginEnabled && string.IsNullOrEmpty(startupScript))
        {
            return;
        }

        if (_lastPostConnectLifecycleGenerationBySession.TryGetValue(
                session.Id,
                out var lastGeneration) &&
            lastGeneration >= snapshot.OperationGeneration)
        {
            return;
        }

        _lastPostConnectLifecycleGenerationBySession[session.Id] =
            snapshot.OperationGeneration;
        if (_postConnectAutomationRuns.TryGetValue(
                session.Id,
                out var previousRun))
        {
            if (previousRun.LifecycleGeneration ==
                snapshot.OperationGeneration)
            {
                return;
            }

            _postConnectAutomationRuns.Remove(session.Id);
            previousRun.Cancellation.Cancel();
        }

        var configuredDelay =
            ConnectionProfile.NormalizeAutoLoginDelaySeconds(
                session.Profile.AutoLoginDelaySeconds);
        var run = new PostConnectAutomationRun(
            snapshot.OperationGeneration,
            session.OperationGeneration,
            new CancellationTokenSource());
        _postConnectAutomationRuns[session.Id] = run;
        BackgroundTaskObserver.Observe(
            RunPostConnectAutomationAsync(
                session,
                autoLoginEnabled,
                configuredDelay,
                ConnectionProfile.NormalizeStartupScriptDelaySeconds(session.Profile.StartupScriptDelaySeconds),
                startupScript,
                run),
            Dispatcher,
            "Running post-connect automation");
    }

    private async Task RunPostConnectAutomationAsync(
        TerminalSessionViewModel session,
        bool autoLoginEnabled,
        double autoLoginDelaySeconds,
        double startupScriptDelaySeconds,
        string startupScript,
        PostConnectAutomationRun run)
    {
        try
        {
            if (autoLoginEnabled)
            {
                var result = await new CredentialAutomationService(
                        _credentialProvider,
                        _automationSink,
                        new CredentialAutomationOptions
                        {
                            PreSendDelay = TimeSpan.FromSeconds(
                                autoLoginDelaySeconds),
                            SendEnter = true,
                        })
                    .SendStoredCredentialAsync(
                        session.Profile.Id,
                        new TerminalAutomationTarget(
                            session.Id,
                            run.AutomationGeneration),
                        run.Cancellation.Token);
                if (result.Kind != CredentialAutomationOutcomeKind.Delivered)
                {
                    ReportAutoLoginOutcome(session, run, result.Kind);
                    return;
                }
            }

            if (!string.IsNullOrEmpty(startupScript))
            {
                await Task.Delay(TimeSpan.FromSeconds(startupScriptDelaySeconds), run.Cancellation.Token);
                await RunScriptForTargetsAsync(
                    [
                        new TerminalAutomationTarget(
                            session.Id,
                            run.AutomationGeneration),
                    ],
                    startupScript,
                    run.Cancellation.Token);
            }
        }
        catch (OperationCanceledException)
            when (run.Cancellation.IsCancellationRequested)
        {
            // A close, detach, process exit, or newer lifecycle generation
            // invalidated this one-shot automation run.
        }
        catch (Exception)
        {
            if (!Shell.IsClosing &&
                _postConnectAutomationRuns.TryGetValue(
                    session.Id,
                    out var current) &&
                ReferenceEquals(current, run))
            {
                StatusText.Text =
                    $"{session.Title}: post-connect automation failed.";
            }
        }
        finally
        {
            try
            {
                if (Dispatcher.CheckAccess())
                {
                    CompletePostConnectAutomation(session.Id, run);
                }
                else
                {
                    await Dispatcher.InvokeAsync(
                        () => CompletePostConnectAutomation(
                            session.Id,
                            run));
                }
            }
            catch (TaskCanceledException)
            {
                // The UI dispatcher is shutting down.
            }
            catch (InvalidOperationException)
                when (Dispatcher.HasShutdownStarted ||
                      Dispatcher.HasShutdownFinished)
            {
                // The UI dispatcher is shutting down.
            }
            finally
            {
                run.Cancellation.Dispose();
            }
        }
    }

    private void CompletePostConnectAutomation(
        Guid sessionId,
        PostConnectAutomationRun run)
    {
        if (_postConnectAutomationRuns.TryGetValue(
                sessionId,
                out var current) &&
            ReferenceEquals(current, run))
        {
            _postConnectAutomationRuns.Remove(sessionId);
        }
    }

    private void ReportAutoLoginOutcome(
        TerminalSessionViewModel session,
        PostConnectAutomationRun run,
        CredentialAutomationOutcomeKind outcome)
    {
        if (outcome is
                CredentialAutomationOutcomeKind.Cancelled or
                CredentialAutomationOutcomeKind.GenerationMismatch or
                CredentialAutomationOutcomeKind.TargetUnavailable ||
            !_postConnectAutomationRuns.TryGetValue(
                session.Id,
                out var current) ||
            !ReferenceEquals(current, run))
        {
            return;
        }

        StatusText.Text = outcome switch
        {
            CredentialAutomationOutcomeKind.NoStoredCredential =>
                $"{session.Title}: automatic login skipped; no stored credential.",
            CredentialAutomationOutcomeKind.VaultUnavailable =>
                $"{session.Title}: automatic login skipped; credential vault unavailable.",
            CredentialAutomationOutcomeKind.TextDeliveredButSubmitFailed =>
                $"{session.Title}: automatic login text was sent, but Enter could not be sent.",
            _ => $"{session.Title}: automatic login failed.",
        };
    }

    private void CancelPostConnectAutomation(Guid sessionId)
    {
        if (!_postConnectAutomationRuns.Remove(
                sessionId,
                out var run))
        {
            return;
        }

        run.Cancellation.Cancel();
    }

    private void CancelPostConnectAutomationForProfiles(
        IEnumerable<Guid> profileIds)
    {
        var included = profileIds.ToHashSet();
        foreach (var session in Sessions
                     .Where(candidate => included.Contains(candidate.Profile.Id))
                     .ToArray())
        {
            CancelPostConnectAutomation(session.Id);
        }
    }

    private void CancelAllPostConnectAutomation()
    {
        foreach (var run in _postConnectAutomationRuns.Values)
        {
            run.Cancellation.Cancel();
        }

        _postConnectAutomationRuns.Clear();
        _lastPostConnectLifecycleGenerationBySession.Clear();
    }

    private void ForgetPostConnectAutomation(Guid sessionId)
    {
        CancelPostConnectAutomation(sessionId);
        _lastPostConnectLifecycleGenerationBySession.Remove(sessionId);
    }
}
