using NmTputty.Core.Lifecycle;

namespace NmTputty.Core.Tests;

internal static class TerminalLifecycleCoordinatorScenarios
{
    public static IReadOnlyList<(string Name, Action Test)> Cases { get; } =
    [
        ("Lifecycle coordinator starts and hosts an owned terminal", StartsOwnedTerminal),
        ("Lifecycle coordinator attaches and detaches a terminal", AttachesAndDetaches),
        ("Lifecycle coordinator cleans up discovery failure", CleansUpDiscoveryFailure),
        ("Lifecycle coordinator distinguishes an early process exit", DistinguishesEarlyProcessExit),
        ("Lifecycle coordinator retries a failed owned terminal", RetriesFailedOwnedTerminal),
        ("Lifecycle coordinator reconnects after a failed attempt", ReconnectsAfterFailure),
        ("Lifecycle coordinator blocks reconnect after cleanup failure", BlocksReconnectAfterCleanupFailure),
        ("Lifecycle coordinator cancels during window discovery", CancelsDiscovery),
        ("Lifecycle coordinator disposal cancels active discovery", DisposalCancelsDiscovery),
        ("Lifecycle coordinator survives a reconnect storm without overlap", SurvivesReconnectStormWithoutOverlap),
        ("Lifecycle coordinator isolates observer failures", IsolatesObserverFailures),
    ];

    public static void RunAll()
    {
        foreach (var (_, test) in Cases)
        {
            test();
        }
    }

    private static void RetriesFailedOwnedTerminal()
    {
        var adapter = new FakeLifecycleAdapter
        {
            StartFailuresRemaining = 1,
        };
        var coordinator = CreateCoordinator(adapter);

        var failed = coordinator
            .StartOwnedAsync()
            .GetAwaiter()
            .GetResult();
        Equal(TerminalLifecyclePhase.Failed, failed.Phase);

        var running = coordinator
            .RetryAsync()
            .GetAwaiter()
            .GetResult();
        Equal(TerminalLifecyclePhase.Running, running.Phase);
        Equal(2, adapter.StartCallCount);

        coordinator.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    private static void StartsOwnedTerminal()
    {
        var adapter = new FakeLifecycleAdapter();
        var coordinator = CreateCoordinator(adapter);

        var snapshot = coordinator
            .StartOwnedAsync()
            .GetAwaiter()
            .GetResult();

        Equal(TerminalLifecyclePhase.Running, snapshot.Phase);
        Equal(TerminalHostOwnership.Owned, snapshot.Ownership!.Value);
        SequenceEqual(
            ["start:1", "discover:1", "host:Owned:1"],
            adapter.Calls);

        coordinator.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    private static void AttachesAndDetaches()
    {
        var adapter = new FakeLifecycleAdapter();
        var coordinator = CreateCoordinator(adapter);

        var attached = coordinator
            .AttachAsync()
            .GetAwaiter()
            .GetResult();
        Equal(TerminalLifecyclePhase.Running, attached.Phase);
        Equal(TerminalHostOwnership.Attached, attached.Ownership!.Value);

        var detached = coordinator
            .DetachAsync()
            .GetAwaiter()
            .GetResult();
        Equal(TerminalLifecyclePhase.Detached, detached.Phase);
        SequenceEqual(
            ["host:Attached:1", "detach:1"],
            adapter.Calls);

        coordinator.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    private static void CleansUpDiscoveryFailure()
    {
        var adapter = new FakeLifecycleAdapter
        {
            DiscoveryFailuresRemaining = 1,
        };
        var coordinator = CreateCoordinator(adapter);
        TerminalLifecycleFailure? observedFailure = null;
        coordinator.FailureObserved += failure => observedFailure = failure;

        var snapshot = coordinator
            .StartOwnedAsync()
            .GetAwaiter()
            .GetResult();

        Equal(TerminalLifecyclePhase.Failed, snapshot.Phase);
        Equal(TerminalFailureStage.Discovery, snapshot.Failure!.Stage);
        Equal(
            TerminalLifecycleFailureCodes.WindowDiscoveryTimedOut,
            snapshot.Failure.Code);
        Equal(TerminalFailureStage.Discovery, observedFailure!.Stage);
        SequenceEqual(
            ["start:1", "discover:1", "cleanup-attempt:Owned:1"],
            adapter.Calls);

        coordinator.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    private static void DistinguishesEarlyProcessExit()
    {
        var adapter = new FakeLifecycleAdapter
        {
            NextDiscoveryFailure = new TerminalLifecycleAdapterException(
                TerminalFailureStage.Discovery,
                TerminalLifecycleFailureCodes.ProcessExitedBeforeWindow,
                "The terminal process exited before its window was available."),
        };
        var coordinator = CreateCoordinator(adapter);

        var snapshot = coordinator
            .StartOwnedAsync()
            .GetAwaiter()
            .GetResult();

        Equal(TerminalLifecyclePhase.Failed, snapshot.Phase);
        Equal(TerminalFailureStage.Discovery, snapshot.Failure!.Stage);
        Equal(
            TerminalLifecycleFailureCodes.ProcessExitedBeforeWindow,
            snapshot.Failure.Code);
        SequenceEqual(
            ["start:1", "discover:1", "cleanup-attempt:Owned:1"],
            adapter.Calls);

        coordinator.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    private static void ReconnectsAfterFailure()
    {
        var adapter = new FakeLifecycleAdapter();
        var machine = new TerminalLifecycleMachine(
            new TerminalReconnectPolicy
            {
                Enabled = true,
                MaxAttempts = 3,
                InitialDelay = TimeSpan.FromSeconds(1),
                MaximumDelay = TimeSpan.FromSeconds(4),
            },
            new TerminalExitPolicy
            {
                UnexpectedExit = TerminalExitAction.Reconnect,
            });
        var delays = new List<TimeSpan>();
        var coordinator = CreateCoordinator(
            adapter,
            machine,
            (delay, _) =>
            {
                delays.Add(delay);
                return ValueTask.CompletedTask;
            });

        coordinator.StartOwnedAsync().GetAwaiter().GetResult();
        adapter.StartFailuresRemaining = 1;

        var snapshot = coordinator
            .HandleProcessExitAsync(TerminalExitKind.Unexpected)
            .GetAwaiter()
            .GetResult();

        Equal(TerminalLifecyclePhase.Running, snapshot.Phase);
        Equal(0, snapshot.ReconnectAttempt);
        Equal(3, adapter.StartCallCount);
        SequenceEqual(
            [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)],
            delays);
        True(
            adapter.Calls.IndexOf("cleanup-attempt:Owned:1") <
            adapter.Calls.IndexOf("start:2"));

        coordinator.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    private static void BlocksReconnectAfterCleanupFailure()
    {
        var adapter = new FakeLifecycleAdapter();
        var machine = new TerminalLifecycleMachine(
            new TerminalReconnectPolicy
            {
                Enabled = true,
                MaxAttempts = 3,
            },
            new TerminalExitPolicy
            {
                UnexpectedExit = TerminalExitAction.Reconnect,
            });
        var delayCallCount = 0;
        var coordinator = CreateCoordinator(
            adapter,
            machine,
            (_, _) =>
            {
                delayCallCount++;
                return ValueTask.CompletedTask;
            });

        coordinator.StartOwnedAsync().GetAwaiter().GetResult();
        adapter.CleanupFailuresRemaining = 1;

        var snapshot = coordinator
            .HandleProcessExitAsync(TerminalExitKind.Unexpected)
            .GetAwaiter()
            .GetResult();

        Equal(TerminalLifecyclePhase.Failed, snapshot.Phase);
        Equal(TerminalFailureStage.Cleanup, snapshot.Failure!.Stage);
        Equal(1, adapter.StartCallCount);
        Equal(0, delayCallCount);

        coordinator.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    private static void CancelsDiscovery()
    {
        var adapter = new FakeLifecycleAdapter
        {
            BlockDiscovery = true,
        };
        var coordinator = CreateCoordinator(adapter);
        var startTask = coordinator.StartOwnedAsync();

        adapter.DiscoveryEntered.Task.GetAwaiter().GetResult();
        coordinator.CancelCurrentOperation();
        var snapshot = startTask.GetAwaiter().GetResult();

        Equal(TerminalLifecyclePhase.Exited, snapshot.Phase);
        Equal(TerminalExitAction.LeaveTab, snapshot.PendingExitAction!.Value);
        True(adapter.Calls.Contains("cleanup-attempt:Owned:1"));

        coordinator.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    private static void DisposalCancelsDiscovery()
    {
        var adapter = new FakeLifecycleAdapter
        {
            BlockDiscovery = true,
        };
        var coordinator = CreateCoordinator(adapter);
        var startTask = coordinator.StartOwnedAsync();

        adapter.DiscoveryEntered.Task.GetAwaiter().GetResult();
        var disposeTask = coordinator.DisposeAsync().AsTask();

        _ = startTask.GetAwaiter().GetResult();
        disposeTask.GetAwaiter().GetResult();

        Equal(TerminalLifecyclePhase.Disposed, coordinator.Snapshot.Phase);
        True(adapter.Calls.Contains("cleanup-attempt:Owned:1"));
        True(adapter.Calls.Contains("cleanup-session:Owned"));
    }

    private static void SurvivesReconnectStormWithoutOverlap()
    {
        const int reconnectCount = 128;
        var adapter = new ResourceTrackingLifecycleAdapter();
        var machine = new TerminalLifecycleMachine(
            new TerminalReconnectPolicy
            {
                Enabled = true,
                MaxAttempts = 1,
                InitialDelay = TimeSpan.FromMilliseconds(250),
                MaximumDelay = TimeSpan.FromMilliseconds(250),
                BackoffFactor = 1,
            },
            new TerminalExitPolicy
            {
                UnexpectedExit = TerminalExitAction.Reconnect,
            });
        var coordinator = new TerminalLifecycleCoordinator(
            adapter,
            machine,
            new TerminalLifecycleCoordinatorOptions
            {
                CleanupTimeout = TimeSpan.FromSeconds(1),
            },
            (_, cancellationToken) =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return ValueTask.CompletedTask;
            },
            () => DateTimeOffset.UnixEpoch);

        var initial = coordinator
            .StartOwnedAsync()
            .GetAwaiter()
            .GetResult();
        Equal(TerminalLifecyclePhase.Running, initial.Phase);

        using var startGate = new ManualResetEventSlim(false);
        var storm = Enumerable
            .Range(0, reconnectCount)
            .Select(_ => Task.Run(async () =>
            {
                startGate.Wait();
                return await coordinator
                    .HandleProcessExitAsync(
                        TerminalExitKind.Unexpected)
                    .ConfigureAwait(false);
            }))
            .ToArray();
        startGate.Set();
        var snapshots = Task
            .WhenAll(storm)
            .GetAwaiter()
            .GetResult();

        True(snapshots.All(snapshot =>
            snapshot.Phase == TerminalLifecyclePhase.Running));
        Equal(reconnectCount + 1, adapter.StartCount);
        Equal(reconnectCount, adapter.AttemptCleanupCount);
        Equal(1, adapter.ActiveResources);
        Equal(1, adapter.MaximumActiveResources);

        var disposals = Enumerable
            .Range(0, 8)
            .Select(_ => coordinator.DisposeAsync().AsTask())
            .ToArray();
        Task.WhenAll(disposals).GetAwaiter().GetResult();

        Equal(TerminalLifecyclePhase.Disposed, coordinator.Snapshot.Phase);
        Equal(0, adapter.ActiveResources);
        Equal(1, adapter.SessionCleanupCount);
    }

    private static void IsolatesObserverFailures()
    {
        var adapter = new FakeLifecycleAdapter
        {
            DiscoveryFailuresRemaining = 1,
        };
        var machine = new TerminalLifecycleMachine();
        machine.Changed += _ =>
            throw new InvalidOperationException("Synthetic state observer failure.");
        var coordinator = CreateCoordinator(adapter, machine);
        coordinator.FailureObserved += _ =>
            throw new InvalidOperationException("Synthetic failure observer failure.");

        var snapshot = coordinator
            .StartOwnedAsync()
            .GetAwaiter()
            .GetResult();

        Equal(TerminalLifecyclePhase.Failed, snapshot.Phase);
        coordinator.DisposeAsync().AsTask().GetAwaiter().GetResult();
        Equal(TerminalLifecyclePhase.Disposed, coordinator.Snapshot.Phase);
    }

    private static TerminalLifecycleCoordinator CreateCoordinator(
        FakeLifecycleAdapter adapter,
        TerminalLifecycleMachine? machine = null,
        Func<TimeSpan, CancellationToken, ValueTask>? delay = null)
    {
        return new TerminalLifecycleCoordinator(
            adapter,
            machine,
            new TerminalLifecycleCoordinatorOptions
            {
                CleanupTimeout = TimeSpan.FromSeconds(1),
            },
            delay,
            () => DateTimeOffset.UnixEpoch);
    }

    private static void SequenceEqual<T>(
        IReadOnlyList<T> expected,
        IReadOnlyList<T> actual)
    {
        if (!expected.SequenceEqual(actual))
        {
            throw new InvalidOperationException(
                $"Expected '{string.Join(", ", expected)}', but received " +
                $"'{string.Join(", ", actual)}'.");
        }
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

    private sealed class FakeLifecycleAdapter : ITerminalLifecycleAdapter
    {
        public List<string> Calls { get; } = [];

        public TaskCompletionSource<bool> DiscoveryEntered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int StartFailuresRemaining { get; set; }

        public int DiscoveryFailuresRemaining { get; set; }

        public Exception? NextDiscoveryFailure { get; set; }

        public int CleanupFailuresRemaining { get; set; }

        public bool BlockDiscovery { get; set; }

        public int StartCallCount { get; private set; }

        public ValueTask StartProcessAsync(
            long operationGeneration,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            StartCallCount++;
            Calls.Add($"start:{operationGeneration}");

            if (StartFailuresRemaining > 0)
            {
                StartFailuresRemaining--;
                throw new InvalidOperationException("Synthetic start failure.");
            }

            return ValueTask.CompletedTask;
        }

        public ValueTask DiscoverWindowAsync(
            long operationGeneration,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls.Add($"discover:{operationGeneration}");
            DiscoveryEntered.TrySetResult(true);

            if (NextDiscoveryFailure is { } discoveryFailure)
            {
                NextDiscoveryFailure = null;
                throw discoveryFailure;
            }

            if (DiscoveryFailuresRemaining > 0)
            {
                DiscoveryFailuresRemaining--;
                throw new InvalidOperationException("Synthetic discovery failure.");
            }

            return BlockDiscovery
                ? new ValueTask(Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken))
                : ValueTask.CompletedTask;
        }

        public ValueTask HostWindowAsync(
            long operationGeneration,
            TerminalHostOwnership ownership,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls.Add($"host:{ownership}:{operationGeneration}");
            return ValueTask.CompletedTask;
        }

        public ValueTask DetachWindowAsync(
            long operationGeneration,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls.Add($"detach:{operationGeneration}");
            return ValueTask.CompletedTask;
        }

        public ValueTask CleanupAttemptAsync(
            long operationGeneration,
            TerminalHostOwnership ownership,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls.Add($"cleanup-attempt:{ownership}:{operationGeneration}");

            if (CleanupFailuresRemaining > 0)
            {
                CleanupFailuresRemaining--;
                throw new InvalidOperationException("Synthetic cleanup failure.");
            }

            return ValueTask.CompletedTask;
        }

        public ValueTask CleanupSessionAsync(
            TerminalHostOwnership? ownership,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls.Add($"cleanup-session:{ownership}");
            return ValueTask.CompletedTask;
        }
    }

    private sealed class ResourceTrackingLifecycleAdapter
        : ITerminalLifecycleAdapter
    {
        public int StartCount { get; private set; }

        public int AttemptCleanupCount { get; private set; }

        public int SessionCleanupCount { get; private set; }

        public int ActiveResources { get; private set; }

        public int MaximumActiveResources { get; private set; }

        public ValueTask StartProcessAsync(
            long operationGeneration,
            CancellationToken cancellationToken)
        {
            _ = operationGeneration;
            cancellationToken.ThrowIfCancellationRequested();
            StartCount++;
            ActiveResources++;
            MaximumActiveResources = Math.Max(
                MaximumActiveResources,
                ActiveResources);
            if (ActiveResources != 1)
            {
                throw new InvalidOperationException(
                    "A reconnect started before the prior attempt was cleaned.");
            }

            return ValueTask.CompletedTask;
        }

        public ValueTask DiscoverWindowAsync(
            long operationGeneration,
            CancellationToken cancellationToken)
        {
            _ = operationGeneration;
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.CompletedTask;
        }

        public ValueTask HostWindowAsync(
            long operationGeneration,
            TerminalHostOwnership ownership,
            CancellationToken cancellationToken)
        {
            _ = operationGeneration;
            Equal(TerminalHostOwnership.Owned, ownership);
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.CompletedTask;
        }

        public ValueTask DetachWindowAsync(
            long operationGeneration,
            CancellationToken cancellationToken)
        {
            _ = operationGeneration;
            cancellationToken.ThrowIfCancellationRequested();
            throw new NotSupportedException();
        }

        public ValueTask CleanupAttemptAsync(
            long operationGeneration,
            TerminalHostOwnership ownership,
            CancellationToken cancellationToken)
        {
            _ = operationGeneration;
            Equal(TerminalHostOwnership.Owned, ownership);
            cancellationToken.ThrowIfCancellationRequested();
            AttemptCleanupCount++;
            ReleaseOneResource();
            return ValueTask.CompletedTask;
        }

        public ValueTask CleanupSessionAsync(
            TerminalHostOwnership? ownership,
            CancellationToken cancellationToken)
        {
            Equal(
                TerminalHostOwnership.Owned,
                ownership!.Value);
            cancellationToken.ThrowIfCancellationRequested();
            SessionCleanupCount++;
            ReleaseOneResource();
            return ValueTask.CompletedTask;
        }

        private void ReleaseOneResource()
        {
            if (ActiveResources != 1)
            {
                throw new InvalidOperationException(
                    "Lifecycle cleanup did not own exactly one resource set.");
            }

            ActiveResources--;
        }
    }
}
