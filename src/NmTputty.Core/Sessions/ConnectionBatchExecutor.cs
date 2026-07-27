namespace NmTputty.Core.Sessions;

public enum ConnectionBatchOutcomeKind
{
    Connected,
    Failed,
    Cancelled,
}

public sealed record ConnectionBatchOutcome(
    Guid ProfileId,
    ConnectionBatchOutcomeKind Kind,
    string? ErrorCode = null);

public sealed record ConnectionBatchResult(
    IReadOnlyList<ConnectionBatchOutcome> Outcomes,
    IReadOnlyList<Guid> SkippedDisabledProfileIds)
{
    public int ConnectedCount =>
        Outcomes.Count(outcome => outcome.Kind == ConnectionBatchOutcomeKind.Connected);

    public int FailedCount =>
        Outcomes.Count(outcome => outcome.Kind == ConnectionBatchOutcomeKind.Failed);

    public int CancelledCount =>
        Outcomes.Count(outcome => outcome.Kind == ConnectionBatchOutcomeKind.Cancelled);
}

public sealed class ConnectionBatchExecutor
{
    public const int DefaultMaximumConcurrency = 4;
    public const int AbsoluteMaximumConcurrency = 16;
    public const string StartFailedErrorCode = "terminal.batch.connect_failed";

    private readonly int _maximumConcurrency;

    public ConnectionBatchExecutor(
        int maximumConcurrency = DefaultMaximumConcurrency)
    {
        if (maximumConcurrency is < 1 or > AbsoluteMaximumConcurrency)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maximumConcurrency),
                $"Batch concurrency must be between 1 and " +
                $"{AbsoluteMaximumConcurrency}.");
        }

        _maximumConcurrency = maximumConcurrency;
    }

    public async Task<ConnectionBatchResult> ExecuteAsync(
        ConnectionBatchPlan plan,
        Func<Guid, CancellationToken, ValueTask> connectAsync,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(connectAsync);
        ArgumentNullException.ThrowIfNull(plan.ProfileIds);
        ArgumentNullException.ThrowIfNull(plan.SkippedDisabledProfileIds);

        if (plan.ProfileIds.Any(id => id == Guid.Empty))
        {
            throw new ArgumentException(
                "A connection batch cannot contain an empty profile ID.",
                nameof(plan));
        }

        if (plan.ProfileIds.Count != plan.ProfileIds.Distinct().Count())
        {
            throw new ArgumentException(
                "A connection batch cannot contain duplicate profile IDs.",
                nameof(plan));
        }

        if (plan.ProfileIds.Count > ConnectionBatchPlanner.AbsoluteMaximumTargets)
        {
            throw new ArgumentOutOfRangeException(
                nameof(plan),
                $"A connection batch cannot exceed " +
                $"{ConnectionBatchPlanner.AbsoluteMaximumTargets} targets.");
        }

        if (plan.ProfileIds.Count == 0)
        {
            return new ConnectionBatchResult(
                [],
                plan.SkippedDisabledProfileIds.ToArray());
        }

        var outcomes = new ConnectionBatchOutcome?[plan.ProfileIds.Count];
        var nextIndex = -1;
        var workerCount = Math.Min(_maximumConcurrency, plan.ProfileIds.Count);
        var workers = Enumerable
            .Range(0, workerCount)
            .Select(_ => RunWorkerAsync())
            .ToArray();

        await Task.WhenAll(workers).ConfigureAwait(false);

        for (var index = 0; index < outcomes.Length; index++)
        {
            outcomes[index] ??= new ConnectionBatchOutcome(
                plan.ProfileIds[index],
                ConnectionBatchOutcomeKind.Cancelled);
        }

        return new ConnectionBatchResult(
            outcomes.Select(outcome => outcome!).ToArray(),
            plan.SkippedDisabledProfileIds.ToArray());

        async Task RunWorkerAsync()
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var index = Interlocked.Increment(ref nextIndex);
                if (index >= plan.ProfileIds.Count)
                {
                    return;
                }

                var profileId = plan.ProfileIds[index];
                if (cancellationToken.IsCancellationRequested)
                {
                    outcomes[index] = new ConnectionBatchOutcome(
                        profileId,
                        ConnectionBatchOutcomeKind.Cancelled);
                    return;
                }

                try
                {
                    await connectAsync(profileId, cancellationToken)
                        .ConfigureAwait(false);
                    outcomes[index] = new ConnectionBatchOutcome(
                        profileId,
                        ConnectionBatchOutcomeKind.Connected);
                }
                catch (OperationCanceledException)
                    when (cancellationToken.IsCancellationRequested)
                {
                    outcomes[index] = new ConnectionBatchOutcome(
                        profileId,
                        ConnectionBatchOutcomeKind.Cancelled);
                    return;
                }
                catch (Exception)
                {
                    outcomes[index] = new ConnectionBatchOutcome(
                        profileId,
                        ConnectionBatchOutcomeKind.Failed,
                        StartFailedErrorCode);
                }
            }
        }
    }
}
