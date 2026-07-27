using NmTputty.Core.Automation;

namespace NmTputty.Core.Tests;

internal static class TerminalAutomationExecutorScenarios
{
    private static readonly TerminalAutomationTarget First =
        new(Id(1), OperationGeneration: 10);
    private static readonly TerminalAutomationTarget Second =
        new(Id(2), OperationGeneration: 20);

    public static IReadOnlyList<(string Name, Action Test)> Cases { get; } =
    [
        ("Automation executor delivers compiled steps to every target", DeliversEveryStep),
        ("Automation executor isolates an unavailable target", IsolatesUnavailableTarget),
        ("Automation executor isolates slow and timed-out targets", IsolatesSlowAndTimedOutTargets),
        ("Automation executor reports a changed generation", ReportsGenerationMismatch),
        ("Automation executor reports cancellation without delivery", ReportsCancellation),
        ("Automation executor rejects invalid plans and targets", RejectsInvalidInput),
    ];

    public static void RunAll()
    {
        foreach (var (_, test) in Cases)
        {
            test();
        }
    }

    private static void DeliversEveryStep()
    {
        var sink = new FakeAutomationSink();
        var delays = new List<TimeSpan>();
        var executor = CreateExecutor(
            sink,
            (delay, _) =>
            {
                delays.Add(delay);
                return ValueTask.CompletedTask;
            });
        var plan = new TerminalScriptCompiler().Compile(
            "one\r\n_KEY:Escape\r\n_SLEEP:5\r\ntwo");

        var result = executor
            .ExecuteAsync(plan, [First, Second])
            .GetAwaiter()
            .GetResult();

        Equal(2, result.CompletedCount);
        Equal(0, result.FailedCount);
        Equal(0, result.CancelledCount);
        Equal(4, sink.CallCount(First.SessionId));
        Equal(4, sink.CallCount(Second.SessionId));
        SequenceEqual([TimeSpan.FromMilliseconds(5)], delays);
    }

    private static void IsolatesUnavailableTarget()
    {
        var sink = new FakeAutomationSink
        {
            StatusSelector = (target, callNumber) =>
                target.SessionId == First.SessionId && callNumber == 1
                    ? TerminalAutomationDeliveryStatus.TargetUnavailable
                    : TerminalAutomationDeliveryStatus.Delivered,
        };
        var executor = CreateExecutor(sink);
        var plan = new TerminalScriptCompiler().Compile("a\r\nb");

        var result = executor
            .ExecuteAsync(plan, [First, Second])
            .GetAwaiter()
            .GetResult();

        Equal(
            TerminalAutomationOutcomeKind.TargetUnavailable,
            result.Outcomes[0].Kind);
        Equal(
            TerminalAutomationOutcomeKind.Completed,
            result.Outcomes[1].Kind);
        Equal(1, sink.CallCount(First.SessionId));
        Equal(3, sink.CallCount(Second.SessionId));
    }

    private static void IsolatesSlowAndTimedOutTargets()
    {
        var coordinated = new CoordinatedAutomationSink();
        var callerThreadId = Environment.CurrentManagedThreadId;
        var executor = new TerminalAutomationExecutor(
            coordinated,
            new TerminalAutomationExecutorOptions
            {
                MaximumConcurrency = 2,
                DeliveryTimeout = TimeSpan.FromSeconds(5),
            });
        var plan = new TerminalScriptCompiler().Compile("parallel");

        var execution = executor.ExecuteAsync(plan, [First, Second]);
        coordinated.SlowStarted.Task
            .WaitAsync(TimeSpan.FromSeconds(2))
            .GetAwaiter()
            .GetResult();
        coordinated.FastDelivered.Task
            .WaitAsync(TimeSpan.FromSeconds(2))
            .GetAwaiter()
            .GetResult();

        True(!execution.IsCompleted);
        True(coordinated.SlowThreadId != callerThreadId);
        coordinated.ReleaseSlow();

        var completed = execution.GetAwaiter().GetResult();
        Equal(2, completed.CompletedCount);
        Equal(0, completed.FailedCount);

        var timed = new CoordinatedAutomationSink(
            leaveSlowBlocked: true);
        var timedResult = new TerminalAutomationExecutor(
                timed,
                new TerminalAutomationExecutorOptions
                {
                    MaximumConcurrency = 2,
                    DeliveryTimeout = TimeSpan.FromMilliseconds(100),
                })
            .ExecuteAsync(plan, [First, Second])
            .GetAwaiter()
            .GetResult();

        Equal(
            TerminalAutomationOutcomeKind.Failed,
            timedResult.Outcomes[0].Kind);
        Equal(
            TerminalAutomationExecutor.DeliveryTimedOutErrorCode,
            timedResult.Outcomes[0].ErrorCode);
        Equal(
            TerminalAutomationOutcomeKind.Completed,
            timedResult.Outcomes[1].Kind);
        True(timed.FastDelivered.Task.IsCompletedSuccessfully);

        var nativeTimeout = new FakeAutomationSink
        {
            StatusSelector = (target, _) =>
                target.SessionId == First.SessionId
                    ? throw new TimeoutException(
                        "Synthetic native window timeout.")
                    : TerminalAutomationDeliveryStatus.Delivered,
        };
        var nativeTimeoutResult = new TerminalAutomationExecutor(
                nativeTimeout,
                new TerminalAutomationExecutorOptions
                {
                    MaximumConcurrency = 2,
                    DeliveryTimeout = TimeSpan.FromSeconds(1),
                })
            .ExecuteAsync(plan, [First, Second])
            .GetAwaiter()
            .GetResult();
        Equal(
            TerminalAutomationExecutor.DeliveryTimedOutErrorCode,
            nativeTimeoutResult.Outcomes[0].ErrorCode);
        Equal(
            TerminalAutomationOutcomeKind.Completed,
            nativeTimeoutResult.Outcomes[1].Kind);
    }

    private static void ReportsGenerationMismatch()
    {
        var sink = new FakeAutomationSink
        {
            StatusSelector = (_, _) =>
                TerminalAutomationDeliveryStatus.GenerationMismatch,
        };
        var result = CreateExecutor(sink)
            .ExecuteAsync(
                new TerminalScriptCompiler().Compile("whoami"),
                [First])
            .GetAwaiter()
            .GetResult();

        Equal(1, result.FailedCount);
        Equal(
            TerminalAutomationOutcomeKind.GenerationMismatch,
            result.Outcomes[0].Kind);
        Equal(First.OperationGeneration, result.Outcomes[0].OperationGeneration);
    }

    private static void ReportsCancellation()
    {
        var sink = new FakeAutomationSink();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var result = CreateExecutor(sink)
            .ExecuteAsync(
                new TerminalScriptCompiler().Compile("never sent"),
                [First, Second],
                cancellation.Token)
            .GetAwaiter()
            .GetResult();

        Equal(0, sink.TotalCallCount);
        Equal(2, result.CancelledCount);
    }

    private static void RejectsInvalidInput()
    {
        var sink = new FakeAutomationSink();
        var executor = CreateExecutor(sink);
        var invalidPlan = new TerminalAutomationPlan(
            [new DelayTerminalAutomation(TimeSpan.FromSeconds(1))],
            TotalDelay: TimeSpan.Zero,
            EncodedScriptBytes: 0);

        True(Throws<ArgumentException>(
            () => executor
                .ExecuteAsync(invalidPlan, [First])
                .GetAwaiter()
                .GetResult()));
        True(Throws<ArgumentException>(
            () => executor
                .ExecuteAsync(
                    new TerminalScriptCompiler().Compile("test"),
                    [First, First])
                .GetAwaiter()
                .GetResult()));
        True(Throws<ArgumentException>(
            () => executor
                .ExecuteAsync(
                    new TerminalScriptCompiler().Compile("test"),
                    [new TerminalAutomationTarget(Id(3), 0)])
                .GetAwaiter()
                .GetResult()));
    }

    private static TerminalAutomationExecutor CreateExecutor(
        FakeAutomationSink sink,
        Func<TimeSpan, CancellationToken, ValueTask>? delay = null)
    {
        return new TerminalAutomationExecutor(
            sink,
            new TerminalAutomationExecutorOptions
            {
                MaximumConcurrency = 1,
                DeliveryTimeout = TimeSpan.FromSeconds(1),
            },
            delay);
    }

    private static Guid Id(int value)
    {
        return Guid.Parse($"40000000-0000-0000-0000-{value:D12}");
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

    private static bool Throws<TException>(Action action)
        where TException : Exception
    {
        try
        {
            action();
            return false;
        }
        catch (TException)
        {
            return true;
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

    private sealed class FakeAutomationSink : ITerminalAutomationSink
    {
        private readonly Dictionary<Guid, int> _callCounts = [];

        public Func<
            TerminalAutomationTarget,
            int,
            TerminalAutomationDeliveryStatus>? StatusSelector
        { get; init; }

        public int TotalCallCount => _callCounts.Values.Sum();

        public int CallCount(Guid sessionId)
        {
            return _callCounts.GetValueOrDefault(sessionId);
        }

        public ValueTask<TerminalAutomationDeliveryStatus> SendTextAsync(
            TerminalAutomationTarget target,
            ReadOnlyMemory<char> text,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            True(text.Length > 0);
            return ValueTask.FromResult(Deliver(target));
        }

        public ValueTask<TerminalAutomationDeliveryStatus> SendKeyAsync(
            TerminalAutomationTarget target,
            TerminalAutomationKey key,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            True(Enum.IsDefined(key));
            return ValueTask.FromResult(Deliver(target));
        }

        private TerminalAutomationDeliveryStatus Deliver(
            TerminalAutomationTarget target)
        {
            var callNumber = _callCounts.GetValueOrDefault(target.SessionId) + 1;
            _callCounts[target.SessionId] = callNumber;
            return StatusSelector?.Invoke(target, callNumber) ??
                TerminalAutomationDeliveryStatus.Delivered;
        }
    }

    private sealed class CoordinatedAutomationSink(
        bool leaveSlowBlocked = false)
        : ITerminalAutomationSink
    {
        private readonly TaskCompletionSource _releaseSlow =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly bool _leaveSlowBlocked = leaveSlowBlocked;

        public TaskCompletionSource SlowStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource FastDelivered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int SlowThreadId { get; private set; }

        public void ReleaseSlow()
        {
            _releaseSlow.TrySetResult();
        }

        public ValueTask<TerminalAutomationDeliveryStatus> SendTextAsync(
            TerminalAutomationTarget target,
            ReadOnlyMemory<char> text,
            CancellationToken cancellationToken)
        {
            True(text.Length > 0);
            return DeliverAsync(target, cancellationToken);
        }

        public ValueTask<TerminalAutomationDeliveryStatus> SendKeyAsync(
            TerminalAutomationTarget target,
            TerminalAutomationKey key,
            CancellationToken cancellationToken)
        {
            True(Enum.IsDefined(key));
            return DeliverAsync(target, cancellationToken);
        }

        private async ValueTask<TerminalAutomationDeliveryStatus> DeliverAsync(
            TerminalAutomationTarget target,
            CancellationToken cancellationToken)
        {
            if (target.SessionId == First.SessionId)
            {
                SlowThreadId = Environment.CurrentManagedThreadId;
                SlowStarted.TrySetResult();
                if (_leaveSlowBlocked)
                {
                    await Task.Delay(
                            Timeout.InfiniteTimeSpan,
                            cancellationToken)
                        .ConfigureAwait(false);
                }
                else
                {
                    await _releaseSlow.Task
                        .WaitAsync(cancellationToken)
                        .ConfigureAwait(false);
                }
            }
            else
            {
                FastDelivered.TrySetResult();
            }

            return TerminalAutomationDeliveryStatus.Delivered;
        }
    }
}
