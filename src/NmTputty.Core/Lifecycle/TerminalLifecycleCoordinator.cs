namespace NmTputty.Core.Lifecycle;

public interface ITerminalLifecycleAdapter
{
    ValueTask StartProcessAsync(
        long operationGeneration,
        CancellationToken cancellationToken);

    ValueTask DiscoverWindowAsync(
        long operationGeneration,
        CancellationToken cancellationToken);

    ValueTask HostWindowAsync(
        long operationGeneration,
        TerminalHostOwnership ownership,
        CancellationToken cancellationToken);

    ValueTask DetachWindowAsync(
        long operationGeneration,
        CancellationToken cancellationToken);

    ValueTask CleanupAttemptAsync(
        long operationGeneration,
        TerminalHostOwnership ownership,
        CancellationToken cancellationToken);

    ValueTask CleanupSessionAsync(
        TerminalHostOwnership? ownership,
        CancellationToken cancellationToken);
}

public sealed class TerminalLifecycleAdapterException : Exception
{
    public TerminalLifecycleAdapterException(
        TerminalFailureStage stage,
        string code,
        string message,
        Exception? innerException = null)
        : base(message, innerException)
    {
        if (!Enum.IsDefined(stage))
        {
            throw new ArgumentOutOfRangeException(nameof(stage));
        }

        if (string.IsNullOrWhiteSpace(code))
        {
            throw new ArgumentException(
                "A stable adapter failure code is required.",
                nameof(code));
        }

        if (string.IsNullOrWhiteSpace(message))
        {
            throw new ArgumentException(
                "A safe adapter failure message is required.",
                nameof(message));
        }

        Stage = stage;
        Code = code.Trim();
    }

    public TerminalFailureStage Stage { get; }

    public string Code { get; }
}

public sealed record TerminalLifecycleCoordinatorOptions
{
    public TimeSpan CleanupTimeout { get; init; } = TimeSpan.FromSeconds(5);

    public TerminalLifecycleCoordinatorOptions Validate()
    {
        if (CleanupTimeout < TimeSpan.FromMilliseconds(100) ||
            CleanupTimeout > TimeSpan.FromSeconds(30))
        {
            throw new ArgumentOutOfRangeException(
                nameof(CleanupTimeout),
                "Cleanup timeout must be between 100 ms and 30 seconds.");
        }

        return this;
    }
}

public sealed class TerminalLifecycleCoordinator : IAsyncDisposable
{
    private readonly object _stateGate = new();
    private readonly SemaphoreSlim _operationGate = new(1, 1);
    private readonly ITerminalLifecycleAdapter _adapter;
    private readonly TerminalLifecycleMachine _machine;
    private readonly TerminalLifecycleCoordinatorOptions _options;
    private readonly Func<TimeSpan, CancellationToken, ValueTask> _delayAsync;
    private readonly Func<DateTimeOffset> _utcNow;
    private CancellationTokenSource? _activeCancellation;
    private bool _disposeRequested;
    private bool _disposed;

    public TerminalLifecycleCoordinator(
        ITerminalLifecycleAdapter adapter,
        TerminalLifecycleMachine? machine = null,
        TerminalLifecycleCoordinatorOptions? options = null,
        Func<TimeSpan, CancellationToken, ValueTask>? delayAsync = null,
        Func<DateTimeOffset>? utcNow = null)
    {
        _adapter = adapter ?? throw new ArgumentNullException(nameof(adapter));
        _machine = machine ?? new TerminalLifecycleMachine();
        _options = (options ?? new TerminalLifecycleCoordinatorOptions()).Validate();
        _delayAsync = delayAsync ?? DefaultDelayAsync;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
    }

    public event Action<TerminalLifecycleFailure>? FailureObserved;

    public TerminalLifecycleMachine Machine => _machine;

    public TerminalLifecycleSnapshot Snapshot => _machine.Snapshot;

    public async Task<TerminalLifecycleSnapshot> StartOwnedAsync(
        CancellationToken cancellationToken = default)
    {
        using var operation = await BeginOperationAsync(cancellationToken)
            .ConfigureAwait(false);

        var starting = _machine.Apply(new StartOwnedTerminal());
        await RunOwnedAttemptAsync(
                starting.OperationGeneration,
                operation.Token)
            .ConfigureAwait(false);
        return _machine.Snapshot;
    }

    public async Task<TerminalLifecycleSnapshot> AttachAsync(
        CancellationToken cancellationToken = default)
    {
        using var operation = await BeginOperationAsync(cancellationToken)
            .ConfigureAwait(false);

        var hosting = _machine.Apply(new AttachTerminal());
        await RunHostingAsync(
                hosting.OperationGeneration,
                TerminalHostOwnership.Attached,
                operation.Token)
            .ConfigureAwait(false);
        return _machine.Snapshot;
    }

    public async Task<TerminalLifecycleSnapshot> RetryAsync(
        CancellationToken cancellationToken = default)
    {
        using var operation = await BeginOperationAsync(cancellationToken)
            .ConfigureAwait(false);

        var starting = _machine.Apply(new RetryTerminal());
        await RunOwnedAttemptAsync(
                starting.OperationGeneration,
                operation.Token)
            .ConfigureAwait(false);
        return _machine.Snapshot;
    }

    public async Task<TerminalLifecycleSnapshot> DetachAsync(
        CancellationToken cancellationToken = default)
    {
        using var operation = await BeginOperationAsync(cancellationToken)
            .ConfigureAwait(false);

        var before = _machine.Snapshot;
        if (before.Phase != TerminalLifecyclePhase.Running)
        {
            throw new InvalidTerminalLifecycleTransitionException(
                before.Phase,
                typeof(DetachTerminal));
        }

        try
        {
            await _adapter.DetachWindowAsync(
                    before.OperationGeneration,
                    operation.Token)
                .ConfigureAwait(false);

            _machine.TryApplyForGeneration(
                before.OperationGeneration,
                new DetachTerminal(),
                out _);
        }
        catch (OperationCanceledException)
            when (operation.Token.IsCancellationRequested)
        {
            // Detach is best-effort. The adapter must leave the existing host
            // valid if cancellation occurs before it commits the native change.
        }
        catch (Exception)
        {
            ObserveFailure(
                TerminalFailureStage.Runtime,
                TerminalLifecycleFailureCodes.RuntimeFailed,
                before.ReconnectAttempt);
        }

        return _machine.Snapshot;
    }

    public async Task<TerminalLifecycleSnapshot> HandleProcessExitAsync(
        TerminalExitKind exitKind,
        CancellationToken cancellationToken = default)
    {
        using var operation = await BeginOperationAsync(cancellationToken)
            .ConfigureAwait(false);

        var beforeExit = _machine.Snapshot;
        var snapshot = _machine.Apply(new TerminalProcessExited(exitKind));

        if (beforeExit.Ownership is TerminalHostOwnership ownership)
        {
            var cleanupFailure = await TryCleanupAttemptAsync(
                    beforeExit.OperationGeneration,
                    ownership)
                .ConfigureAwait(false);

            if (cleanupFailure is not null)
            {
                if (snapshot.Phase == TerminalLifecyclePhase.Reconnecting)
                {
                    ApplyFailure(
                        beforeExit.OperationGeneration,
                        cleanupFailure.Stage,
                        cleanupFailure.Code);
                }
                else
                {
                    NotifyFailure(cleanupFailure);
                }

                snapshot = _machine.Snapshot;
            }
        }

        while (snapshot.Phase == TerminalLifecyclePhase.Reconnecting)
        {
            try
            {
                var delay = _machine.GetCurrentReconnectDelay();
                await _delayAsync(delay, operation.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
                when (operation.Token.IsCancellationRequested)
            {
                TryCancelCurrentPhase();
                return _machine.Snapshot;
            }
            catch (Exception)
            {
                ApplyFailure(
                    snapshot.OperationGeneration,
                    TerminalFailureStage.Runtime,
                    TerminalLifecycleFailureCodes.RuntimeFailed);
                snapshot = _machine.Snapshot;
                continue;
            }

            snapshot = _machine.Apply(new ReconnectDelayElapsed());
            await RunOwnedAttemptAsync(
                    snapshot.OperationGeneration,
                    operation.Token)
                .ConfigureAwait(false);
            snapshot = _machine.Snapshot;
        }

        return snapshot;
    }

    public void CancelCurrentOperation()
    {
        CancellationTokenSource? activeCancellation;
        lock (_stateGate)
        {
            activeCancellation = _activeCancellation;
        }

        CancelSafely(activeCancellation);
    }

    public ValueTask DisposeAsync()
    {
        return new ValueTask(DisposeAsync(CancellationToken.None));
    }

    public async Task DisposeAsync(CancellationToken cancellationToken)
    {
        CancellationTokenSource? activeCancellation;
        lock (_stateGate)
        {
            if (_disposed)
            {
                return;
            }

            _disposeRequested = true;
            activeCancellation = _activeCancellation;
        }

        CancelSafely(activeCancellation);

        await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (_stateGate)
            {
                if (_disposed)
                {
                    return;
                }
            }

            _machine.Apply(new DisposeTerminal());

            using var cleanupCancellation =
                CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cleanupCancellation.CancelAfter(_options.CleanupTimeout);

            try
            {
                await _adapter.CleanupSessionAsync(
                        _machine.Snapshot.Ownership,
                        cleanupCancellation.Token)
                    .ConfigureAwait(false);
                _machine.Apply(new TerminalCleanupCompleted());

                lock (_stateGate)
                {
                    _disposed = true;
                }
            }
            catch (Exception)
            {
                ObserveFailure(
                    TerminalFailureStage.Cleanup,
                    TerminalLifecycleFailureCodes.CleanupFailed,
                    _machine.Snapshot.ReconnectAttempt);
                throw;
            }
        }
        finally
        {
            _operationGate.Release();
        }
    }

    private async Task RunOwnedAttemptAsync(
        long generation,
        CancellationToken cancellationToken)
    {
        try
        {
            await _adapter.StartProcessAsync(generation, cancellationToken)
                .ConfigureAwait(false);

            if (!_machine.TryApplyForGeneration(
                    generation,
                    new OwnedProcessStarted(),
                    out _))
            {
                return;
            }

            await _adapter.DiscoverWindowAsync(generation, cancellationToken)
                .ConfigureAwait(false);

            if (!_machine.TryApplyForGeneration(
                    generation,
                    new TerminalWindowDiscovered(),
                    out _))
            {
                return;
            }

            await RunHostingAsync(
                    generation,
                    TerminalHostOwnership.Owned,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            await CancelAttemptAsync(generation, TerminalHostOwnership.Owned)
                .ConfigureAwait(false);
        }
        catch (TerminalLifecycleAdapterException exception)
        {
            var currentStage =
                _machine.Snapshot.Phase ==
                TerminalLifecyclePhase.DiscoveringWindow
                    ? TerminalFailureStage.Discovery
                    : TerminalFailureStage.Launch;
            var fallbackCode =
                currentStage == TerminalFailureStage.Discovery
                    ? TerminalLifecycleFailureCodes.WindowDiscoveryTimedOut
                    : TerminalLifecycleFailureCodes.LaunchFailed;
            await FailAttemptAsync(
                    generation,
                    TerminalHostOwnership.Owned,
                    currentStage,
                    exception.Stage == currentStage
                        ? exception.Code
                        : fallbackCode)
                .ConfigureAwait(false);
        }
        catch (Exception)
        {
            var phase = _machine.Snapshot.Phase;
            var stage = phase == TerminalLifecyclePhase.DiscoveringWindow
                ? TerminalFailureStage.Discovery
                : TerminalFailureStage.Launch;
            var code = stage == TerminalFailureStage.Discovery
                ? TerminalLifecycleFailureCodes.WindowDiscoveryTimedOut
                : TerminalLifecycleFailureCodes.LaunchFailed;

            await FailAttemptAsync(
                    generation,
                    TerminalHostOwnership.Owned,
                    stage,
                    code)
                .ConfigureAwait(false);
        }
    }

    private async Task RunHostingAsync(
        long generation,
        TerminalHostOwnership ownership,
        CancellationToken cancellationToken)
    {
        try
        {
            await _adapter.HostWindowAsync(
                    generation,
                    ownership,
                    cancellationToken)
                .ConfigureAwait(false);

            _machine.TryApplyForGeneration(
                generation,
                new TerminalHostingCompleted(),
                out _);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            await CancelAttemptAsync(generation, ownership).ConfigureAwait(false);
        }
        catch (TerminalLifecycleAdapterException exception)
        {
            await FailAttemptAsync(
                    generation,
                    ownership,
                    TerminalFailureStage.Hosting,
                    exception.Stage == TerminalFailureStage.Hosting
                        ? exception.Code
                        : TerminalLifecycleFailureCodes.HostingFailed)
                .ConfigureAwait(false);
        }
        catch (Exception)
        {
            await FailAttemptAsync(
                    generation,
                    ownership,
                    TerminalFailureStage.Hosting,
                    TerminalLifecycleFailureCodes.HostingFailed)
                .ConfigureAwait(false);
        }
    }

    private async Task CancelAttemptAsync(
        long generation,
        TerminalHostOwnership ownership)
    {
        var cleanupFailure = await TryCleanupAttemptAsync(generation, ownership)
            .ConfigureAwait(false);

        if (cleanupFailure is not null)
        {
            ApplyFailure(
                generation,
                cleanupFailure.Stage,
                cleanupFailure.Code);
            return;
        }

        if (_machine.Snapshot.OperationGeneration == generation &&
            _machine.CanApply(new CancelTerminalOperation()))
        {
            _machine.TryApplyForGeneration(
                generation,
                new CancelTerminalOperation(),
                out _);
        }
    }

    private async Task FailAttemptAsync(
        long generation,
        TerminalHostOwnership ownership,
        TerminalFailureStage stage,
        string code)
    {
        var cleanupFailure = await TryCleanupAttemptAsync(generation, ownership)
            .ConfigureAwait(false);

        if (cleanupFailure is not null)
        {
            ApplyFailure(
                generation,
                cleanupFailure.Stage,
                cleanupFailure.Code);
            return;
        }

        ApplyFailure(generation, stage, code);
    }

    private async Task<TerminalLifecycleFailure?> TryCleanupAttemptAsync(
        long generation,
        TerminalHostOwnership ownership)
    {
        using var cleanupCancellation = new CancellationTokenSource(
            _options.CleanupTimeout);

        try
        {
            await _adapter.CleanupAttemptAsync(
                    generation,
                    ownership,
                    cleanupCancellation.Token)
                .ConfigureAwait(false);
            return null;
        }
        catch (Exception)
        {
            return CreateFailure(
                TerminalFailureStage.Cleanup,
                TerminalLifecycleFailureCodes.CleanupFailed,
                _machine.Snapshot.ReconnectAttempt);
        }
    }

    private void ApplyFailure(
        long generation,
        TerminalFailureStage stage,
        string code)
    {
        var failure = CreateFailure(
            stage,
            code,
            _machine.Snapshot.ReconnectAttempt);

        if (_machine.TryApplyForGeneration(
                generation,
                new FailTerminal(failure),
                out _))
        {
            NotifyFailure(failure);
        }
    }

    private void ObserveFailure(
        TerminalFailureStage stage,
        string code,
        int attempt)
    {
        NotifyFailure(CreateFailure(stage, code, attempt));
    }

    private TerminalLifecycleFailure CreateFailure(
        TerminalFailureStage stage,
        string code,
        int attempt)
    {
        var message = stage switch
        {
            TerminalFailureStage.Validation =>
                "The terminal configuration is invalid.",
            TerminalFailureStage.Launch =>
                "The terminal process could not be started.",
            TerminalFailureStage.Discovery =>
                "The terminal window could not be found.",
            TerminalFailureStage.Hosting =>
                "The terminal window could not be hosted.",
            TerminalFailureStage.Runtime =>
                "The terminal operation failed.",
            TerminalFailureStage.Cleanup =>
                "The terminal could not be cleaned up safely.",
            _ => "The terminal operation failed.",
        };

        return new TerminalLifecycleFailure(
            stage,
            code,
            message,
            _utcNow(),
            attempt);
    }

    private void NotifyFailure(TerminalLifecycleFailure failure)
    {
        var handlers = FailureObserved;
        if (handlers is null)
        {
            return;
        }

        foreach (var handler in handlers
                     .GetInvocationList()
                     .Cast<Action<TerminalLifecycleFailure>>())
        {
            try
            {
                handler(failure);
            }
            catch
            {
                // Diagnostics observers must not alter terminal lifecycle.
            }
        }
    }

    private void TryCancelCurrentPhase()
    {
        if (_machine.CanApply(new CancelTerminalOperation()))
        {
            _machine.Apply(new CancelTerminalOperation());
        }
    }

    private async Task<OperationLease> BeginOperationAsync(
        CancellationToken cancellationToken)
    {
        await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);

        lock (_stateGate)
        {
            if (_disposeRequested || _disposed)
            {
                _operationGate.Release();
                throw new ObjectDisposedException(
                    nameof(TerminalLifecycleCoordinator));
            }

            var linkedCancellation =
                CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _activeCancellation = linkedCancellation;
            return new OperationLease(this, linkedCancellation);
        }
    }

    private void EndOperation(CancellationTokenSource cancellation)
    {
        lock (_stateGate)
        {
            if (ReferenceEquals(_activeCancellation, cancellation))
            {
                _activeCancellation = null;
            }
        }

        cancellation.Dispose();
        _operationGate.Release();
    }

    private static ValueTask DefaultDelayAsync(
        TimeSpan delay,
        CancellationToken cancellationToken)
    {
        return new ValueTask(Task.Delay(delay, cancellationToken));
    }

    private static void CancelSafely(CancellationTokenSource? cancellation)
    {
        if (cancellation is null)
        {
            return;
        }

        try
        {
            cancellation.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The operation completed between capturing the source and
            // requesting cancellation.
        }
    }

    private sealed class OperationLease(
        TerminalLifecycleCoordinator owner,
        CancellationTokenSource cancellation)
        : IDisposable
    {
        private TerminalLifecycleCoordinator? _owner = owner;

        public CancellationToken Token => cancellation.Token;

        public void Dispose()
        {
            Interlocked.Exchange(ref _owner, null)?.EndOperation(cancellation);
        }
    }
}
