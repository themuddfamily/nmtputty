using NmTputty.Core.Sessions;

namespace NmTputty.Core.Tests;

internal static class ConnectionBatchExecutorScenarios
{
    private static readonly Guid First = Id(1);
    private static readonly Guid Second = Id(2);
    private static readonly Guid Third = Id(3);
    private static readonly Guid Disabled = Id(4);

    public static IReadOnlyList<(string Name, Action Test)> Cases { get; } =
    [
        ("Connection batch execution isolates failures", IsolatesFailures),
        ("Connection batch execution preserves result order", PreservesOrder),
        ("Connection batch execution reports cancellation", ReportsCancellation),
        ("Connection batch execution rejects duplicate targets", RejectsDuplicates),
    ];

    public static void RunAll()
    {
        foreach (var (_, test) in Cases)
        {
            test();
        }
    }

    private static void IsolatesFailures()
    {
        var plan = new ConnectionBatchPlan(
            [First, Second, Third],
            [Disabled]);
        var executor = new ConnectionBatchExecutor(maximumConcurrency: 2);

        var result = executor
            .ExecuteAsync(plan, Connect)
            .GetAwaiter()
            .GetResult();

        Equal(2, result.ConnectedCount);
        Equal(1, result.FailedCount);
        Equal(0, result.CancelledCount);
        Equal(ConnectionBatchOutcomeKind.Connected, result.Outcomes[0].Kind);
        Equal(ConnectionBatchOutcomeKind.Failed, result.Outcomes[1].Kind);
        Equal(
            ConnectionBatchExecutor.StartFailedErrorCode,
            result.Outcomes[1].ErrorCode!);
        Equal(ConnectionBatchOutcomeKind.Connected, result.Outcomes[2].Kind);
        SequenceEqual([Disabled], result.SkippedDisabledProfileIds);
        return;

        static ValueTask Connect(Guid profileId, CancellationToken _)
        {
            if (profileId == Second)
            {
                throw new InvalidOperationException("Synthetic connection failure.");
            }

            return ValueTask.CompletedTask;
        }
    }

    private static void PreservesOrder()
    {
        var plan = new ConnectionBatchPlan(
            [Third, First, Second],
            []);
        var executor = new ConnectionBatchExecutor(maximumConcurrency: 3);

        var result = executor
            .ExecuteAsync(
                plan,
                static (_, _) => ValueTask.CompletedTask)
            .GetAwaiter()
            .GetResult();

        SequenceEqual(
            [Third, First, Second],
            result.Outcomes.Select(outcome => outcome.ProfileId).ToArray());
    }

    private static void ReportsCancellation()
    {
        var plan = new ConnectionBatchPlan(
            [First, Second, Third],
            []);
        var executor = new ConnectionBatchExecutor();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var callCount = 0;

        var result = executor
            .ExecuteAsync(
                plan,
                (_, _) =>
                {
                    callCount++;
                    return ValueTask.CompletedTask;
                },
                cancellation.Token)
            .GetAwaiter()
            .GetResult();

        Equal(0, callCount);
        Equal(0, result.ConnectedCount);
        Equal(0, result.FailedCount);
        Equal(3, result.CancelledCount);
    }

    private static void RejectsDuplicates()
    {
        var plan = new ConnectionBatchPlan(
            [First, First],
            []);
        var executor = new ConnectionBatchExecutor();

        var thrown = false;
        try
        {
            _ = executor
                .ExecuteAsync(
                    plan,
                    static (_, _) => ValueTask.CompletedTask)
                .GetAwaiter()
                .GetResult();
        }
        catch (ArgumentException)
        {
            thrown = true;
        }

        True(thrown);
    }

    private static Guid Id(int value)
    {
        return Guid.Parse($"10000000-0000-0000-0000-{value:D12}");
    }

    private static void SequenceEqual(
        IReadOnlyList<Guid> expected,
        IReadOnlyList<Guid> actual)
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
}
