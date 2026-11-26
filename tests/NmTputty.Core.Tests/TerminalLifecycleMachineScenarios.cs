using NmTputty.Core.Lifecycle;
using NmTputty.Core.Models;

namespace NmTputty.Core.Tests;

internal static class TerminalLifecycleMachineScenarios
{
    public static IReadOnlyList<(string Name, Action Test)> Cases { get; } =
    [
        ("Lifecycle runs an owned terminal", RunsOwnedTerminal),
        ("Lifecycle preserves attached ownership", PreservesAttachedOwnership),
        ("Lifecycle reconnects with bounded backoff", ReconnectsWithBoundedBackoff),
        ("Global fixed-interval reconnect applies to running sessions", UsesGlobalFixedInterval),
        ("Lifecycle cancels reconnect", CancelsReconnect),
        ("Lifecycle degrades unavailable reconnect", DegradesUnavailableReconnect),
        ("Lifecycle honors independent exit policies", HonorsIndependentExitPolicies),
        ("Lifecycle validates exit policies", ValidatesExitPolicies),
        ("Lifecycle validates reconnect policy", ValidatesReconnectPolicy),
        ("Lifecycle cancels an in-flight start", CancelsStart),
        ("Lifecycle rejects invalid transitions", RejectsInvalidTransitions),
        ("Lifecycle disposal is idempotent", DisposesIdempotently),
    ];

    public static void RunAll()
    {
        foreach (var (_, test) in Cases)
        {
            test();
        }
    }

    private static void UsesGlobalFixedInterval()
    {
        var settings = new WorkspaceSettings();
        var profile = new ConnectionProfile();
        var machine = new TerminalLifecycleMachine(
            TerminalReconnectSettings.ForProfile(settings, profile, true),
            TerminalReconnectSettings.ExitPolicy(settings, profile, true));
        MoveToRunning(machine);
        settings.GlobalAutoReconnect = true;
        settings.GlobalReconnectIntervalSeconds = 120;
        settings.ReconnectMaxAttempts = 3;
        machine.UpdatePolicies(TerminalReconnectSettings.ForProfile(settings, profile, true),
            TerminalReconnectSettings.ExitPolicy(settings, profile, true));
        machine.Apply(new TerminalProcessExited(TerminalExitKind.Unexpected));
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            Equal(TerminalLifecyclePhase.Reconnecting, machine.Snapshot.Phase);
            Equal(TimeSpan.FromSeconds(120), machine.GetCurrentReconnectDelay());
            machine.Apply(new ReconnectDelayElapsed());
            machine.Apply(new FailTerminal(NewFailure()));
        }

        Equal(TerminalLifecyclePhase.Failed, machine.Snapshot.Phase);
        True(!TerminalReconnectSettings.ForProfile(settings, profile, false).Enabled);
        settings.GlobalAutoReconnect = false;
        True(!TerminalReconnectSettings.ForProfile(settings, profile, true).Enabled);
        profile.AutoReconnect = true;
        Equal(2d, TerminalReconnectSettings.ForProfile(settings, profile, true).BackoffFactor);
    }

    private static void RunsOwnedTerminal()
    {
        var machine = new TerminalLifecycleMachine();

        var starting = machine.Apply(new StartOwnedTerminal());
        Equal(TerminalLifecyclePhase.Starting, starting.Phase);
        Equal(TerminalHostOwnership.Owned, starting.Ownership!.Value);
        Equal(1L, starting.OperationGeneration);

        Equal(
            TerminalLifecyclePhase.DiscoveringWindow,
            machine.Apply(new OwnedProcessStarted()).Phase);
        Equal(
            TerminalLifecyclePhase.Hosting,
            machine.Apply(new TerminalWindowDiscovered()).Phase);

        var running = machine.Apply(new TerminalHostingCompleted());
        Equal(TerminalLifecyclePhase.Running, running.Phase);
        True(running.WasEverRunning);

        var exited = machine.Apply(new TerminalProcessExited(TerminalExitKind.Normal));
        Equal(TerminalLifecyclePhase.Exited, exited.Phase);
        Equal(TerminalExitAction.CloseTab, exited.PendingExitAction!.Value);
    }

    private static void PreservesAttachedOwnership()
    {
        var machine = new TerminalLifecycleMachine();

        Equal(TerminalLifecyclePhase.Hosting, machine.Apply(new AttachTerminal()).Phase);
        var firstRunning = machine.Apply(new TerminalHostingCompleted());
        Equal(TerminalHostOwnership.Attached, firstRunning.Ownership!.Value);

        Equal(TerminalLifecyclePhase.Detached, machine.Apply(new DetachTerminal()).Phase);
        var secondHosting = machine.Apply(new AttachTerminal());
        Equal(TerminalHostOwnership.Attached, secondHosting.Ownership!.Value);
        Equal(2L, secondHosting.OperationGeneration);

        var secondRunning = machine.Apply(new TerminalHostingCompleted());
        Equal(TerminalLifecyclePhase.Running, secondRunning.Phase);
        Equal(TerminalHostOwnership.Attached, secondRunning.Ownership!.Value);
    }

    private static void ReconnectsWithBoundedBackoff()
    {
        var machine = CreateReconnectMachine(maxAttempts: 3);
        MoveToRunning(machine);

        var waiting = machine.Apply(new TerminalProcessExited(TerminalExitKind.Unexpected));
        Equal(TerminalLifecyclePhase.Reconnecting, waiting.Phase);
        Equal(1, waiting.ReconnectAttempt);
        Equal(TimeSpan.FromSeconds(1), machine.GetCurrentReconnectDelay());

        machine.Apply(new ReconnectDelayElapsed());
        var failure = NewFailure();
        waiting = machine.Apply(new FailTerminal(failure));
        Equal(TerminalLifecyclePhase.Reconnecting, waiting.Phase);
        Equal(2, waiting.ReconnectAttempt);
        Equal(TimeSpan.FromSeconds(2), machine.GetCurrentReconnectDelay());

        machine.Apply(new ReconnectDelayElapsed());
        waiting = machine.Apply(new FailTerminal(failure));
        Equal(TerminalLifecyclePhase.Reconnecting, waiting.Phase);
        Equal(3, waiting.ReconnectAttempt);
        Equal(TimeSpan.FromSeconds(4), machine.GetCurrentReconnectDelay());

        machine.Apply(new ReconnectDelayElapsed());
        var exhausted = machine.Apply(new FailTerminal(failure));
        Equal(TerminalLifecyclePhase.Failed, exhausted.Phase);
        True(exhausted.Failure is not null);
        Equal(3, exhausted.Failure!.Attempt);
    }

    private static void CancelsReconnect()
    {
        var machine = CreateReconnectMachine(maxAttempts: 3);
        MoveToRunning(machine);

        machine.Apply(new TerminalProcessExited(TerminalExitKind.Unexpected));
        var cancelled = machine.Apply(new CancelReconnect());

        Equal(TerminalLifecyclePhase.Exited, cancelled.Phase);
        Equal(TerminalExitAction.LeaveTab, cancelled.PendingExitAction!.Value);
        True(!cancelled.IsReconnectOperation);
    }

    private static void DegradesUnavailableReconnect()
    {
        var machine = new TerminalLifecycleMachine(
            new TerminalReconnectPolicy { Enabled = false },
            new TerminalExitPolicy { UnexpectedExit = TerminalExitAction.Reconnect });
        MoveToRunning(machine);

        var exited = machine.Apply(new TerminalProcessExited(TerminalExitKind.Unexpected));

        Equal(TerminalLifecyclePhase.Exited, exited.Phase);
        Equal(TerminalExitAction.LeaveTab, exited.PendingExitAction!.Value);
    }

    private static void HonorsIndependentExitPolicies()
    {
        var normalMachine = new TerminalLifecycleMachine(
            exitPolicy: new TerminalExitPolicy
            {
                NormalExit = TerminalExitAction.LeaveTab,
                UnexpectedExit = TerminalExitAction.CloseTab,
            });
        MoveToRunning(normalMachine);
        var normalExit = normalMachine.Apply(
            new TerminalProcessExited(TerminalExitKind.Normal));
        Equal(
            TerminalExitAction.LeaveTab,
            normalExit.PendingExitAction!.Value);

        var unexpectedMachine = new TerminalLifecycleMachine(
            exitPolicy: new TerminalExitPolicy
            {
                NormalExit = TerminalExitAction.LeaveTab,
                UnexpectedExit = TerminalExitAction.CloseTab,
            });
        MoveToRunning(unexpectedMachine);
        var unexpectedExit = unexpectedMachine.Apply(
            new TerminalProcessExited(TerminalExitKind.Unexpected));
        Equal(
            TerminalExitAction.CloseTab,
            unexpectedExit.PendingExitAction!.Value);
    }

    private static void ValidatesExitPolicies()
    {
        var invalidPolicies = new[]
        {
            new TerminalExitPolicy
            {
                NormalExit = TerminalExitAction.Reconnect,
            },
            new TerminalExitPolicy
            {
                UnexpectedExit = (TerminalExitAction)999,
            },
        };
        foreach (var policy in invalidPolicies)
        {
            var thrown = false;
            try
            {
                policy.Validate();
            }
            catch (ArgumentOutOfRangeException)
            {
                thrown = true;
            }

            True(thrown);
        }
    }

    private static void ValidatesReconnectPolicy()
    {
        var policy = new TerminalReconnectPolicy
        {
            Enabled = true,
            MaxAttempts = 2,
            InitialDelay = TimeSpan.FromSeconds(2),
            MaximumDelay = TimeSpan.FromSeconds(3),
            BackoffFactor = 10,
        };

        Equal(TimeSpan.FromSeconds(2), policy.GetDelay(1));
        Equal(TimeSpan.FromSeconds(3), policy.GetDelay(2));

        var thrown = false;
        try
        {
            _ = policy.GetDelay(3);
        }
        catch (ArgumentOutOfRangeException)
        {
            thrown = true;
        }

        True(thrown);
    }

    private static void CancelsStart()
    {
        var machine = new TerminalLifecycleMachine();
        machine.Apply(new StartOwnedTerminal());
        machine.Apply(new OwnedProcessStarted());

        var cancelled = machine.Apply(new CancelTerminalOperation());

        Equal(TerminalLifecyclePhase.Exited, cancelled.Phase);
        Equal(TerminalExitAction.LeaveTab, cancelled.PendingExitAction!.Value);
        True(!cancelled.IsReconnectOperation);
        True(cancelled.Failure is null);
    }

    private static void RejectsInvalidTransitions()
    {
        var machine = new TerminalLifecycleMachine();
        var thrown = false;

        True(!machine.CanApply(new TerminalHostingCompleted()));
        True(machine.CanApply(new StartOwnedTerminal()));

        try
        {
            machine.Apply(new TerminalHostingCompleted());
        }
        catch (InvalidTerminalLifecycleTransitionException exception)
        {
            thrown = true;
            Equal(TerminalLifecyclePhase.Created, exception.Phase);
            Equal(typeof(TerminalHostingCompleted), exception.EventType);
        }

        True(thrown);

        var firstGeneration = machine.Apply(new StartOwnedTerminal()).OperationGeneration;
        machine.Apply(new OwnedProcessStarted());
        machine.Apply(new TerminalWindowDiscovered());
        machine.Apply(new TerminalHostingCompleted());
        machine.Apply(new TerminalProcessExited(TerminalExitKind.Normal));
        var secondGeneration = machine.Apply(new RetryTerminal()).OperationGeneration;
        True(secondGeneration > firstGeneration);

        True(!machine.TryApplyForGeneration(
            firstGeneration,
            new OwnedProcessStarted(),
            out var unchanged));
        Equal(TerminalLifecyclePhase.Starting, unchanged.Phase);

        True(machine.TryApplyForGeneration(
            secondGeneration,
            new OwnedProcessStarted(),
            out var advanced));
        Equal(TerminalLifecyclePhase.DiscoveringWindow, advanced.Phase);
    }

    private static void DisposesIdempotently()
    {
        var machine = new TerminalLifecycleMachine();

        var disposing = machine.Apply(new DisposeTerminal());
        Equal(TerminalLifecyclePhase.Disposing, disposing.Phase);
        Equal(disposing, machine.Apply(new DisposeTerminal()));

        var disposed = machine.Apply(new TerminalCleanupCompleted());
        Equal(TerminalLifecyclePhase.Disposed, disposed.Phase);
        Equal(disposed, machine.Apply(new DisposeTerminal()));
    }

    private static TerminalLifecycleMachine CreateReconnectMachine(int maxAttempts)
    {
        return new TerminalLifecycleMachine(
            new TerminalReconnectPolicy
            {
                Enabled = true,
                MaxAttempts = maxAttempts,
                InitialDelay = TimeSpan.FromSeconds(1),
                MaximumDelay = TimeSpan.FromSeconds(10),
            },
            new TerminalExitPolicy
            {
                UnexpectedExit = TerminalExitAction.Reconnect,
            });
    }

    private static void MoveToRunning(TerminalLifecycleMachine machine)
    {
        machine.Apply(new StartOwnedTerminal());
        machine.Apply(new OwnedProcessStarted());
        machine.Apply(new TerminalWindowDiscovered());
        machine.Apply(new TerminalHostingCompleted());
    }

    private static TerminalLifecycleFailure NewFailure()
    {
        return new TerminalLifecycleFailure(
            TerminalFailureStage.Launch,
            TerminalLifecycleFailureCodes.LaunchFailed,
            "The terminal could not be started.",
            DateTimeOffset.UnixEpoch);
    }

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException(
                $"Expected '{expected}', but received '{actual}'.");
        }
    }

    private static void True(bool condition)
    {
        if (!condition)
        {
            throw new InvalidOperationException("Expected condition to be true.");
        }
    }
}
