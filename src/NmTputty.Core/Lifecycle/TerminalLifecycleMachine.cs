namespace NmTputty.Core.Lifecycle;

public enum TerminalLifecyclePhase
{
    Created,
    Starting,
    DiscoveringWindow,
    Hosting,
    Running,
    Reconnecting,
    Detached,
    Exited,
    Failed,
    Disposing,
    Disposed,
}

public enum TerminalHostOwnership
{
    Owned,
    Attached,
}

public enum TerminalFailureStage
{
    Validation,
    Launch,
    Discovery,
    Hosting,
    Runtime,
    Cleanup,
}

public enum TerminalExitKind
{
    Normal,
    Unexpected,
}

public enum TerminalExitAction
{
    CloseTab,
    LeaveTab,
    Reconnect,
}

public static class TerminalLifecycleFailureCodes
{
    public const string InvalidConfiguration = "terminal.configuration.invalid";
    public const string LaunchFailed = "terminal.launch.failed";
    public const string ProcessExitedBeforeWindow = "terminal.discovery.process_exited";
    public const string WindowDiscoveryTimedOut = "terminal.discovery.timeout";
    public const string HostingFailed = "terminal.hosting.failed";
    public const string WindowClassMismatch = "terminal.hosting.window_class_mismatch";
    public const string RuntimeFailed = "terminal.runtime.failed";
    public const string CleanupFailed = "terminal.cleanup.failed";
}

public sealed record TerminalLifecycleFailure(
    TerminalFailureStage Stage,
    string Code,
    string Message,
    DateTimeOffset OccurredAt,
    int Attempt = 0)
{
    public TerminalLifecycleFailure Validate()
    {
        if (string.IsNullOrWhiteSpace(Code))
        {
            throw new ArgumentException("A stable failure code is required.", nameof(Code));
        }

        if (string.IsNullOrWhiteSpace(Message))
        {
            throw new ArgumentException("A safe user-facing failure message is required.", nameof(Message));
        }

        if (Attempt < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(Attempt));
        }

        return this with
        {
            Code = Code.Trim(),
            Message = Message.Trim(),
        };
    }
}

public sealed record TerminalReconnectPolicy
{
    public bool Enabled { get; init; }

    public int MaxAttempts { get; init; } = 3;

    public TimeSpan InitialDelay { get; init; } = TimeSpan.FromSeconds(1);

    public TimeSpan MaximumDelay { get; init; } = TimeSpan.FromMinutes(5);

    public double BackoffFactor { get; init; } = 2;

    public TerminalReconnectPolicy Validate()
    {
        if (MaxAttempts is < 1 or > 20)
        {
            throw new ArgumentOutOfRangeException(
                nameof(MaxAttempts),
                "Reconnect attempts must be between 1 and 20.");
        }

        var maximumInitialDelay = BackoffFactor == 1 ? TimeSpan.FromHours(1) : TimeSpan.FromMinutes(1);
        if (InitialDelay < TimeSpan.FromMilliseconds(250) ||
            InitialDelay > maximumInitialDelay)
        {
            throw new ArgumentOutOfRangeException(
                nameof(InitialDelay),
                "Reconnect delay must be at least 250 ms, with a maximum of 1 hour for fixed intervals or 1 minute for backoff.");
        }

        if (MaximumDelay < InitialDelay || MaximumDelay > (BackoffFactor == 1 ? TimeSpan.FromHours(1) : TimeSpan.FromMinutes(5)))
        {
            throw new ArgumentOutOfRangeException(
                nameof(MaximumDelay),
                "Maximum reconnect delay must be at least the initial delay and no more than 5 minutes.");
        }

        if (!double.IsFinite(BackoffFactor) || BackoffFactor is < 1 or > 10)
        {
            throw new ArgumentOutOfRangeException(
                nameof(BackoffFactor),
                "Reconnect backoff factor must be between 1 and 10.");
        }

        return this;
    }

    public TimeSpan GetDelay(int attempt, double jitterFactor = 1)
    {
        Validate();

        if (attempt < 1 || attempt > MaxAttempts)
        {
            throw new ArgumentOutOfRangeException(
                nameof(attempt),
                "Reconnect attempt must be within the configured retry budget.");
        }

        if (!double.IsFinite(jitterFactor) || jitterFactor is < 0.5 or > 1.5)
        {
            throw new ArgumentOutOfRangeException(
                nameof(jitterFactor),
                "Jitter factor must be between 0.5 and 1.5.");
        }

        var exponentialFactor = Math.Pow(BackoffFactor, attempt - 1);
        var delayedMilliseconds = InitialDelay.TotalMilliseconds * exponentialFactor * jitterFactor;
        var cappedMilliseconds = Math.Min(delayedMilliseconds, MaximumDelay.TotalMilliseconds);
        return TimeSpan.FromMilliseconds(cappedMilliseconds);
    }
}

public sealed record TerminalExitPolicy
{
    public TerminalExitAction NormalExit { get; init; } = TerminalExitAction.CloseTab;

    public TerminalExitAction UnexpectedExit { get; init; } = TerminalExitAction.LeaveTab;

    public TerminalExitPolicy Validate()
    {
        if (NormalExit is not (
                TerminalExitAction.CloseTab or
                TerminalExitAction.LeaveTab))
        {
            throw new ArgumentOutOfRangeException(
                nameof(NormalExit));
        }

        if (UnexpectedExit is not (
                TerminalExitAction.CloseTab or
                TerminalExitAction.LeaveTab or
                TerminalExitAction.Reconnect))
        {
            throw new ArgumentOutOfRangeException(
                nameof(UnexpectedExit));
        }

        return this;
    }
}

public sealed record TerminalLifecycleSnapshot
{
    public TerminalLifecyclePhase Phase { get; init; } = TerminalLifecyclePhase.Created;

    public TerminalHostOwnership? Ownership { get; init; }

    public long OperationGeneration { get; init; }

    public int ReconnectAttempt { get; init; }

    public bool IsReconnectOperation { get; init; }

    public bool WasEverRunning { get; init; }

    public TerminalExitKind? LastExitKind { get; init; }

    public TerminalExitAction? PendingExitAction { get; init; }

    public TerminalLifecycleFailure? Failure { get; init; }
}

public abstract record TerminalLifecycleEvent;

public sealed record StartOwnedTerminal() : TerminalLifecycleEvent;

public sealed record AttachTerminal() : TerminalLifecycleEvent;

public sealed record OwnedProcessStarted() : TerminalLifecycleEvent;

public sealed record TerminalWindowDiscovered() : TerminalLifecycleEvent;

public sealed record TerminalHostingCompleted() : TerminalLifecycleEvent;

public sealed record DetachTerminal() : TerminalLifecycleEvent;

public sealed record TerminalProcessExited(TerminalExitKind Kind) : TerminalLifecycleEvent;

public sealed record ReconnectDelayElapsed() : TerminalLifecycleEvent;

public sealed record CancelReconnect() : TerminalLifecycleEvent;

public sealed record CancelTerminalOperation() : TerminalLifecycleEvent;

public sealed record RetryTerminal() : TerminalLifecycleEvent;

public sealed record FailTerminal(TerminalLifecycleFailure Failure) : TerminalLifecycleEvent;

public sealed record DisposeTerminal() : TerminalLifecycleEvent;

public sealed record TerminalCleanupCompleted() : TerminalLifecycleEvent;

public sealed class InvalidTerminalLifecycleTransitionException(
    TerminalLifecyclePhase phase,
    Type eventType)
    : InvalidOperationException(
        $"Terminal lifecycle event '{eventType.Name}' is invalid in phase '{phase}'.")
{
    public TerminalLifecyclePhase Phase { get; } = phase;

    public Type EventType { get; } = eventType;
}

public sealed class TerminalLifecycleMachine
{
    private readonly object _gate = new();
    private TerminalReconnectPolicy _reconnectPolicy;
    private TerminalExitPolicy _exitPolicy;
    private TerminalLifecycleSnapshot _snapshot = new();

    public TerminalLifecycleMachine(
        TerminalReconnectPolicy? reconnectPolicy = null,
        TerminalExitPolicy? exitPolicy = null)
    {
        _reconnectPolicy = (reconnectPolicy ?? new TerminalReconnectPolicy()).Validate();
        _exitPolicy = (exitPolicy ?? new TerminalExitPolicy()).Validate();
    }

    public event Action<TerminalLifecycleSnapshot>? Changed;

    public void UpdatePolicies(TerminalReconnectPolicy policy, TerminalExitPolicy exitPolicy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        policy.Validate();
        ArgumentNullException.ThrowIfNull(exitPolicy);
        exitPolicy.Validate();
        lock (_gate)
        {
            _reconnectPolicy = policy;
            _exitPolicy = exitPolicy;
        }
    }

    public TerminalLifecycleSnapshot Snapshot
    {
        get
        {
            lock (_gate)
            {
                return _snapshot;
            }
        }
    }

    public TerminalLifecycleSnapshot Apply(TerminalLifecycleEvent lifecycleEvent)
    {
        ArgumentNullException.ThrowIfNull(lifecycleEvent);

        TerminalLifecycleSnapshot before;
        TerminalLifecycleSnapshot after;

        lock (_gate)
        {
            before = _snapshot;
            after = Reduce(before, lifecycleEvent, _reconnectPolicy, _exitPolicy);
            _snapshot = after;
        }

        if (!ReferenceEquals(before, after))
        {
            NotifyChanged(after);
        }

        return after;
    }

    public bool CanApply(TerminalLifecycleEvent lifecycleEvent)
    {
        ArgumentNullException.ThrowIfNull(lifecycleEvent);

        try
        {
            lock (_gate) { _ = Reduce(_snapshot, lifecycleEvent, _reconnectPolicy, _exitPolicy); }
            return true;
        }
        catch (InvalidTerminalLifecycleTransitionException)
        {
            return false;
        }
    }

    public bool TryApplyForGeneration(
        long expectedGeneration,
        TerminalLifecycleEvent lifecycleEvent,
        out TerminalLifecycleSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(lifecycleEvent);

        TerminalLifecycleSnapshot before;
        TerminalLifecycleSnapshot after;

        lock (_gate)
        {
            before = _snapshot;
            if (before.OperationGeneration != expectedGeneration)
            {
                snapshot = before;
                return false;
            }

            after = Reduce(before, lifecycleEvent, _reconnectPolicy, _exitPolicy);
            _snapshot = after;
            snapshot = after;
        }

        if (!ReferenceEquals(before, after))
        {
            NotifyChanged(after);
        }

        return true;
    }

    public TimeSpan GetCurrentReconnectDelay(double jitterFactor = 1)
    {
        var snapshot = Snapshot;
        if (snapshot.Phase != TerminalLifecyclePhase.Reconnecting ||
            snapshot.ReconnectAttempt < 1)
        {
            throw new InvalidOperationException("The terminal is not waiting to reconnect.");
        }

        lock (_gate)
        {
            return _reconnectPolicy.GetDelay(Math.Min(snapshot.ReconnectAttempt, _reconnectPolicy.MaxAttempts), jitterFactor);
        }
    }

    public static TerminalLifecycleSnapshot Reduce(
        TerminalLifecycleSnapshot snapshot,
        TerminalLifecycleEvent lifecycleEvent,
        TerminalReconnectPolicy reconnectPolicy,
        TerminalExitPolicy exitPolicy)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(lifecycleEvent);
        ArgumentNullException.ThrowIfNull(reconnectPolicy);
        ArgumentNullException.ThrowIfNull(exitPolicy);

        reconnectPolicy.Validate();
        exitPolicy.Validate();

        if (lifecycleEvent is DisposeTerminal)
        {
            return snapshot.Phase switch
            {
                TerminalLifecyclePhase.Disposed or TerminalLifecyclePhase.Disposing => snapshot,
                _ => snapshot with
                {
                    Phase = TerminalLifecyclePhase.Disposing,
                    PendingExitAction = null,
                },
            };
        }

        if (lifecycleEvent is TerminalCleanupCompleted)
        {
            return RequirePhase(snapshot, lifecycleEvent, TerminalLifecyclePhase.Disposing) with
            {
                Phase = TerminalLifecyclePhase.Disposed,
                Failure = null,
            };
        }

        return lifecycleEvent switch
        {
            StartOwnedTerminal => StartOwned(snapshot, lifecycleEvent),
            AttachTerminal => Attach(snapshot, lifecycleEvent),
            OwnedProcessStarted => RequirePhase(
                    snapshot,
                    lifecycleEvent,
                    TerminalLifecyclePhase.Starting)
                with
            {
                Phase = TerminalLifecyclePhase.DiscoveringWindow,
            },
            TerminalWindowDiscovered => RequirePhase(
                    snapshot,
                    lifecycleEvent,
                    TerminalLifecyclePhase.DiscoveringWindow)
                with
            {
                Phase = TerminalLifecyclePhase.Hosting,
            },
            TerminalHostingCompleted => RequirePhase(
                    snapshot,
                    lifecycleEvent,
                    TerminalLifecyclePhase.Hosting)
                with
            {
                Phase = TerminalLifecyclePhase.Running,
                ReconnectAttempt = 0,
                IsReconnectOperation = false,
                WasEverRunning = true,
                LastExitKind = null,
                PendingExitAction = null,
                Failure = null,
            },
            DetachTerminal => RequirePhase(
                    snapshot,
                    lifecycleEvent,
                    TerminalLifecyclePhase.Running)
                with
            {
                Phase = TerminalLifecyclePhase.Detached,
                PendingExitAction = null,
            },
            TerminalProcessExited exited => Exit(
                snapshot,
                lifecycleEvent,
                exited,
                reconnectPolicy,
                exitPolicy),
            ReconnectDelayElapsed => RequirePhase(
                    snapshot,
                    lifecycleEvent,
                    TerminalLifecyclePhase.Reconnecting)
                with
            {
                Phase = TerminalLifecyclePhase.Starting,
                OperationGeneration = NextGeneration(snapshot.OperationGeneration),
                Failure = null,
            },
            CancelReconnect => RequirePhase(
                    snapshot,
                    lifecycleEvent,
                    TerminalLifecyclePhase.Reconnecting)
                with
            {
                Phase = TerminalLifecyclePhase.Exited,
                IsReconnectOperation = false,
                PendingExitAction = TerminalExitAction.LeaveTab,
            },
            CancelTerminalOperation => CancelOperation(snapshot, lifecycleEvent),
            RetryTerminal => Retry(snapshot, lifecycleEvent),
            FailTerminal failed => Fail(
                snapshot,
                lifecycleEvent,
                failed.Failure.Validate(),
                reconnectPolicy),
            _ => throw Invalid(snapshot, lifecycleEvent),
        };
    }

    private static TerminalLifecycleSnapshot StartOwned(
        TerminalLifecycleSnapshot snapshot,
        TerminalLifecycleEvent lifecycleEvent)
    {
        if (snapshot.Phase != TerminalLifecyclePhase.Created)
        {
            throw Invalid(snapshot, lifecycleEvent);
        }

        return snapshot with
        {
            Phase = TerminalLifecyclePhase.Starting,
            Ownership = TerminalHostOwnership.Owned,
            OperationGeneration = NextGeneration(snapshot.OperationGeneration),
            ReconnectAttempt = 0,
            IsReconnectOperation = false,
            LastExitKind = null,
            PendingExitAction = null,
            Failure = null,
        };
    }

    private static TerminalLifecycleSnapshot Attach(
        TerminalLifecycleSnapshot snapshot,
        TerminalLifecycleEvent lifecycleEvent)
    {
        if (snapshot.Phase == TerminalLifecyclePhase.Created)
        {
            return snapshot with
            {
                Phase = TerminalLifecyclePhase.Hosting,
                Ownership = TerminalHostOwnership.Attached,
                OperationGeneration = NextGeneration(snapshot.OperationGeneration),
                Failure = null,
            };
        }

        if (snapshot.Phase == TerminalLifecyclePhase.Detached)
        {
            return snapshot with
            {
                Phase = TerminalLifecyclePhase.Hosting,
                OperationGeneration = NextGeneration(snapshot.OperationGeneration),
                Failure = null,
            };
        }

        throw Invalid(snapshot, lifecycleEvent);
    }

    private static TerminalLifecycleSnapshot Exit(
        TerminalLifecycleSnapshot snapshot,
        TerminalLifecycleEvent lifecycleEvent,
        TerminalProcessExited exited,
        TerminalReconnectPolicy reconnectPolicy,
        TerminalExitPolicy exitPolicy)
    {
        if (snapshot.Phase is not (
            TerminalLifecyclePhase.Starting or
            TerminalLifecyclePhase.DiscoveringWindow or
            TerminalLifecyclePhase.Hosting or
            TerminalLifecyclePhase.Running or
            TerminalLifecyclePhase.Detached))
        {
            throw Invalid(snapshot, lifecycleEvent);
        }

        var configuredAction = exited.Kind == TerminalExitKind.Normal
            ? exitPolicy.NormalExit
            : exitPolicy.UnexpectedExit;

        var canReconnect =
            exited.Kind == TerminalExitKind.Unexpected &&
            configuredAction == TerminalExitAction.Reconnect &&
            reconnectPolicy.Enabled &&
            snapshot.Ownership == TerminalHostOwnership.Owned;

        if (canReconnect)
        {
            return snapshot with
            {
                Phase = TerminalLifecyclePhase.Reconnecting,
                ReconnectAttempt = 1,
                IsReconnectOperation = true,
                LastExitKind = exited.Kind,
                PendingExitAction = TerminalExitAction.Reconnect,
                Failure = null,
            };
        }

        var effectiveAction = configuredAction switch
        {
            TerminalExitAction.Reconnect => TerminalExitAction.LeaveTab,
            _ => configuredAction,
        };

        return snapshot with
        {
            Phase = TerminalLifecyclePhase.Exited,
            IsReconnectOperation = false,
            LastExitKind = exited.Kind,
            PendingExitAction = effectiveAction,
        };
    }

    private static TerminalLifecycleSnapshot Retry(
        TerminalLifecycleSnapshot snapshot,
        TerminalLifecycleEvent lifecycleEvent)
    {
        if (snapshot.Phase is not (
            TerminalLifecyclePhase.Failed or
            TerminalLifecyclePhase.Exited))
        {
            throw Invalid(snapshot, lifecycleEvent);
        }

        if (snapshot.Ownership != TerminalHostOwnership.Owned)
        {
            throw Invalid(snapshot, lifecycleEvent);
        }

        return snapshot with
        {
            Phase = TerminalLifecyclePhase.Starting,
            OperationGeneration = NextGeneration(snapshot.OperationGeneration),
            ReconnectAttempt = 0,
            IsReconnectOperation = false,
            LastExitKind = null,
            PendingExitAction = null,
            Failure = null,
        };
    }

    private static TerminalLifecycleSnapshot CancelOperation(
        TerminalLifecycleSnapshot snapshot,
        TerminalLifecycleEvent lifecycleEvent)
    {
        if (snapshot.Phase == TerminalLifecyclePhase.Reconnecting)
        {
            return snapshot with
            {
                Phase = TerminalLifecyclePhase.Exited,
                IsReconnectOperation = false,
                PendingExitAction = TerminalExitAction.LeaveTab,
                Failure = null,
            };
        }

        if (snapshot.Phase is not (
            TerminalLifecyclePhase.Starting or
            TerminalLifecyclePhase.DiscoveringWindow or
            TerminalLifecyclePhase.Hosting))
        {
            throw Invalid(snapshot, lifecycleEvent);
        }

        return snapshot with
        {
            Phase = TerminalLifecyclePhase.Exited,
            IsReconnectOperation = false,
            PendingExitAction = TerminalExitAction.LeaveTab,
            Failure = null,
        };
    }

    private static TerminalLifecycleSnapshot Fail(
        TerminalLifecycleSnapshot snapshot,
        TerminalLifecycleEvent lifecycleEvent,
        TerminalLifecycleFailure failure,
        TerminalReconnectPolicy reconnectPolicy)
    {
        if (snapshot.Phase is not (
            TerminalLifecyclePhase.Starting or
            TerminalLifecyclePhase.DiscoveringWindow or
            TerminalLifecyclePhase.Hosting or
            TerminalLifecyclePhase.Running or
            TerminalLifecyclePhase.Reconnecting))
        {
            throw Invalid(snapshot, lifecycleEvent);
        }

        if (failure.Stage == TerminalFailureStage.Cleanup)
        {
            return snapshot with
            {
                Phase = TerminalLifecyclePhase.Failed,
                IsReconnectOperation = false,
                PendingExitAction = null,
                Failure = failure with { Attempt = snapshot.ReconnectAttempt },
            };
        }

        if (snapshot.IsReconnectOperation &&
            reconnectPolicy.Enabled &&
            snapshot.ReconnectAttempt < reconnectPolicy.MaxAttempts)
        {
            var nextAttempt = snapshot.ReconnectAttempt + 1;
            return snapshot with
            {
                Phase = TerminalLifecyclePhase.Reconnecting,
                ReconnectAttempt = nextAttempt,
                PendingExitAction = TerminalExitAction.Reconnect,
                Failure = failure with { Attempt = snapshot.ReconnectAttempt },
            };
        }

        return snapshot with
        {
            Phase = TerminalLifecyclePhase.Failed,
            IsReconnectOperation = false,
            PendingExitAction = null,
            Failure = failure with { Attempt = snapshot.ReconnectAttempt },
        };
    }

    private static TerminalLifecycleSnapshot RequirePhase(
        TerminalLifecycleSnapshot snapshot,
        TerminalLifecycleEvent lifecycleEvent,
        TerminalLifecyclePhase required)
    {
        if (snapshot.Phase != required)
        {
            throw Invalid(snapshot, lifecycleEvent);
        }

        return snapshot;
    }

    private static long NextGeneration(long current)
    {
        return current == long.MaxValue ? 1 : current + 1;
    }

    private static InvalidTerminalLifecycleTransitionException Invalid(
        TerminalLifecycleSnapshot snapshot,
        TerminalLifecycleEvent lifecycleEvent)
    {
        return new InvalidTerminalLifecycleTransitionException(
            snapshot.Phase,
            lifecycleEvent.GetType());
    }

    private void NotifyChanged(TerminalLifecycleSnapshot snapshot)
    {
        var handlers = Changed;
        if (handlers is null)
        {
            return;
        }

        foreach (var handler in handlers
                     .GetInvocationList()
                     .Cast<Action<TerminalLifecycleSnapshot>>())
        {
            try
            {
                handler(snapshot);
            }
            catch
            {
                // State observers must not alter lifecycle transitions.
            }
        }
    }
}
