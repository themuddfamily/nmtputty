namespace NmTputty.Core.Automation;

public readonly record struct TerminalAutomationTarget(
    Guid SessionId,
    long OperationGeneration);

public enum TerminalAutomationDeliveryStatus
{
    Delivered,
    TargetUnavailable,
    GenerationMismatch,
}

public interface ITerminalAutomationSink
{
    ValueTask<TerminalAutomationDeliveryStatus> SendTextAsync(
        TerminalAutomationTarget target,
        ReadOnlyMemory<char> text,
        CancellationToken cancellationToken);

    ValueTask<TerminalAutomationDeliveryStatus> SendKeyAsync(
        TerminalAutomationTarget target,
        TerminalAutomationKey key,
        CancellationToken cancellationToken);
}

public enum TerminalAutomationOutcomeKind
{
    Completed,
    TargetUnavailable,
    GenerationMismatch,
    Failed,
    Cancelled,
}

public sealed record TerminalAutomationTargetOutcome(
    Guid SessionId,
    long OperationGeneration,
    TerminalAutomationOutcomeKind Kind,
    string? ErrorCode = null);

public sealed record TerminalAutomationExecutionResult(
    IReadOnlyList<TerminalAutomationTargetOutcome> Outcomes)
{
    public int CompletedCount =>
        Outcomes.Count(outcome =>
            outcome.Kind == TerminalAutomationOutcomeKind.Completed);

    public int FailedCount =>
        Outcomes.Count(outcome =>
            outcome.Kind is
                TerminalAutomationOutcomeKind.Failed or
                TerminalAutomationOutcomeKind.TargetUnavailable or
                TerminalAutomationOutcomeKind.GenerationMismatch);

    public int CancelledCount =>
        Outcomes.Count(outcome =>
            outcome.Kind == TerminalAutomationOutcomeKind.Cancelled);
}

public sealed record TerminalAutomationExecutorOptions
{
    public const int AbsoluteMaximumTargets = 64;
    public const int AbsoluteMaximumConcurrency = 16;

    public int MaximumTargets { get; init; } = 32;

    public int MaximumConcurrency { get; init; } = 8;

    public TimeSpan DeliveryTimeout { get; init; } = TimeSpan.FromSeconds(5);

    public TerminalAutomationExecutorOptions Validate()
    {
        if (MaximumTargets is < 1 or > AbsoluteMaximumTargets)
        {
            throw new ArgumentOutOfRangeException(
                nameof(MaximumTargets),
                $"Automation targets must be between 1 and " +
                $"{AbsoluteMaximumTargets}.");
        }

        if (MaximumConcurrency is < 1 or > AbsoluteMaximumConcurrency)
        {
            throw new ArgumentOutOfRangeException(
                nameof(MaximumConcurrency),
                $"Automation concurrency must be between 1 and " +
                $"{AbsoluteMaximumConcurrency}.");
        }

        if (DeliveryTimeout < TimeSpan.FromMilliseconds(100) ||
            DeliveryTimeout > TimeSpan.FromSeconds(30))
        {
            throw new ArgumentOutOfRangeException(
                nameof(DeliveryTimeout),
                "Delivery timeout must be between 100 ms and 30 seconds.");
        }

        return this;
    }
}

public sealed class TerminalAutomationExecutor
{
    public const string DeliveryFailedErrorCode =
        "terminal.automation.delivery_failed";
    public const string DeliveryTimedOutErrorCode =
        "terminal.automation.delivery_timeout";
    public const string DelayFailedErrorCode =
        "terminal.automation.delay_failed";

    private readonly ITerminalAutomationSink _sink;
    private readonly TerminalAutomationExecutorOptions _options;
    private readonly Func<TimeSpan, CancellationToken, ValueTask> _delayAsync;

    public TerminalAutomationExecutor(
        ITerminalAutomationSink sink,
        TerminalAutomationExecutorOptions? options = null,
        Func<TimeSpan, CancellationToken, ValueTask>? delayAsync = null)
    {
        _sink = sink ?? throw new ArgumentNullException(nameof(sink));
        _options = (options ?? new TerminalAutomationExecutorOptions()).Validate();
        _delayAsync = delayAsync ?? DefaultDelayAsync;
    }

    public async Task<TerminalAutomationExecutionResult> ExecuteAsync(
        TerminalAutomationPlan plan,
        IEnumerable<TerminalAutomationTarget> targets,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(targets);
        ValidatePlan(plan);

        var targetArray = targets.ToArray();
        ValidateTargets(targetArray);

        if (targetArray.Length == 0)
        {
            return new TerminalAutomationExecutionResult([]);
        }

        var outcomes =
            new TerminalAutomationTargetOutcome?[targetArray.Length];
        var active = Enumerable
            .Repeat(true, targetArray.Length)
            .ToArray();

        foreach (var step in plan.Steps)
        {
            if (cancellationToken.IsCancellationRequested ||
                !active.Any(isActive => isActive))
            {
                break;
            }

            if (step is DelayTerminalAutomation delay)
            {
                try
                {
                    await _delayAsync(delay.Delay, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                    when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception)
                {
                    for (var index = 0; index < active.Length; index++)
                    {
                        if (!active[index])
                        {
                            continue;
                        }

                        active[index] = false;
                        outcomes[index] = Outcome(
                            targetArray[index],
                            TerminalAutomationOutcomeKind.Failed,
                            DelayFailedErrorCode);
                    }

                    break;
                }

                continue;
            }

            await DeliverStepAsync(
                    step,
                    targetArray,
                    active,
                    outcomes,
                    cancellationToken)
                .ConfigureAwait(false);
        }

        for (var index = 0; index < targetArray.Length; index++)
        {
            if (outcomes[index] is not null)
            {
                continue;
            }

            outcomes[index] = Outcome(
                targetArray[index],
                cancellationToken.IsCancellationRequested
                    ? TerminalAutomationOutcomeKind.Cancelled
                    : TerminalAutomationOutcomeKind.Completed);
        }

        return new TerminalAutomationExecutionResult(
            outcomes.Select(outcome => outcome!).ToArray());
    }

    private async Task DeliverStepAsync(
        TerminalAutomationStep step,
        IReadOnlyList<TerminalAutomationTarget> targets,
        bool[] active,
        TerminalAutomationTargetOutcome?[] outcomes,
        CancellationToken cancellationToken)
    {
        var activeIndices = Enumerable
            .Range(0, targets.Count)
            .Where(index => active[index])
            .ToArray();
        var nextIndex = -1;
        var workerCount = Math.Min(
            _options.MaximumConcurrency,
            activeIndices.Length);
        // A sink is allowed to complete synchronously. Starting a worker
        // inline would then perform native delivery on the caller (often
        // WPF's dispatcher thread) and could prevent the other workers from
        // starting until a hung-window timeout elapsed.
        var workers = Enumerable
            .Range(0, workerCount)
            .Select(_ => Task.Run(RunWorkerAsync))
            .ToArray();

        await Task.WhenAll(workers).ConfigureAwait(false);
        return;

        async Task RunWorkerAsync()
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var activeIndex = Interlocked.Increment(ref nextIndex);
                if (activeIndex >= activeIndices.Length)
                {
                    return;
                }

                var targetIndex = activeIndices[activeIndex];
                var target = targets[targetIndex];

                using var deliveryCancellation =
                    CancellationTokenSource.CreateLinkedTokenSource(
                        cancellationToken);
                deliveryCancellation.CancelAfter(_options.DeliveryTimeout);

                try
                {
                    var status = step switch
                    {
                        SendTerminalText text => await _sink.SendTextAsync(
                                target,
                                text.Text.AsMemory(),
                                deliveryCancellation.Token)
                            .ConfigureAwait(false),
                        SendTerminalKey key => await _sink.SendKeyAsync(
                                target,
                                key.Key,
                                deliveryCancellation.Token)
                            .ConfigureAwait(false),
                        _ => throw new InvalidOperationException(
                            $"Unsupported automation step '{step.GetType().Name}'."),
                    };

                    switch (status)
                    {
                        case TerminalAutomationDeliveryStatus.Delivered:
                            break;
                        case TerminalAutomationDeliveryStatus.TargetUnavailable:
                            CompleteTarget(
                                targetIndex,
                                TerminalAutomationOutcomeKind.TargetUnavailable);
                            break;
                        case TerminalAutomationDeliveryStatus.GenerationMismatch:
                            CompleteTarget(
                                targetIndex,
                                TerminalAutomationOutcomeKind.GenerationMismatch);
                            break;
                        default:
                            CompleteTarget(
                                targetIndex,
                                TerminalAutomationOutcomeKind.Failed,
                                DeliveryFailedErrorCode);
                            break;
                    }
                }
                catch (OperationCanceledException)
                    when (cancellationToken.IsCancellationRequested)
                {
                    CompleteTarget(
                        targetIndex,
                        TerminalAutomationOutcomeKind.Cancelled);
                    return;
                }
                catch (OperationCanceledException)
                {
                    CompleteTarget(
                        targetIndex,
                        TerminalAutomationOutcomeKind.Failed,
                        DeliveryTimedOutErrorCode);
                }
                catch (TimeoutException)
                {
                    CompleteTarget(
                        targetIndex,
                        TerminalAutomationOutcomeKind.Failed,
                        DeliveryTimedOutErrorCode);
                }
                catch (Exception)
                {
                    CompleteTarget(
                        targetIndex,
                        TerminalAutomationOutcomeKind.Failed,
                        DeliveryFailedErrorCode);
                }
            }
        }

        void CompleteTarget(
            int targetIndex,
            TerminalAutomationOutcomeKind kind,
            string? errorCode = null)
        {
            active[targetIndex] = false;
            outcomes[targetIndex] = Outcome(
                targets[targetIndex],
                kind,
                errorCode);
        }
    }

    private void ValidateTargets(
        IReadOnlyList<TerminalAutomationTarget> targets)
    {
        if (targets.Count > _options.MaximumTargets)
        {
            throw new ArgumentOutOfRangeException(
                nameof(targets),
                $"Automation cannot target more than " +
                $"{_options.MaximumTargets} sessions.");
        }

        var sessionIds = new HashSet<Guid>();
        foreach (var target in targets)
        {
            if (target.SessionId == Guid.Empty)
            {
                throw new ArgumentException(
                    "An automation target requires a non-empty session ID.",
                    nameof(targets));
            }

            if (target.OperationGeneration <= 0)
            {
                throw new ArgumentException(
                    "An automation target requires a positive operation generation.",
                    nameof(targets));
            }

            if (!sessionIds.Add(target.SessionId))
            {
                throw new ArgumentException(
                    $"Automation session '{target.SessionId}' was selected more than once.",
                    nameof(targets));
            }
        }
    }

    private static void ValidatePlan(TerminalAutomationPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan.Steps);

        if (plan.Steps.Count > TerminalScriptCompiler.MaximumSteps)
        {
            throw new ArgumentOutOfRangeException(
                nameof(plan),
                $"An automation plan cannot exceed " +
                $"{TerminalScriptCompiler.MaximumSteps} steps.");
        }

        if (plan.EncodedScriptBytes is < 0 or >
            TerminalScriptCompiler.MaximumEncodedBytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(plan),
                "Automation plan encoded size is outside the allowed range.");
        }

        var totalDelay = TimeSpan.Zero;
        var totalTextCharacters = 0L;
        foreach (var step in plan.Steps)
        {
            switch (step)
            {
                case SendTerminalText text
                    when string.IsNullOrEmpty(text.Text) ||
                         text.Text.Length >
                         TerminalScriptCompiler.MaximumLineCharacters:
                    throw new ArgumentException(
                        "An automation text step is empty or too long.",
                        nameof(plan));
                case SendTerminalText text:
                    totalTextCharacters += text.Text.Length;
                    if (totalTextCharacters >
                        TerminalScriptCompiler
                            .MaximumCompiledTextCharacters)
                    {
                        throw new ArgumentException(
                            "Automation plan text exceeds the allowed total.",
                            nameof(plan));
                    }

                    break;
                case SendTerminalKey key
                    when !Enum.IsDefined(key.Key):
                    throw new ArgumentException(
                        "An automation key step is invalid.",
                        nameof(plan));
                case SendTerminalKey:
                    break;
                case DelayTerminalAutomation delay
                    when delay.Delay < TimeSpan.Zero ||
                         delay.Delay >
                         TimeSpan.FromMilliseconds(
                             TerminalScriptCompiler.MaximumDelayMilliseconds):
                    throw new ArgumentException(
                        "An automation delay step is outside the allowed range.",
                        nameof(plan));
                case DelayTerminalAutomation delay:
                    if (totalDelay >
                        TerminalScriptCompiler.MaximumTotalDelay - delay.Delay)
                    {
                        throw new ArgumentException(
                            "Automation plan delay exceeds the allowed total.",
                            nameof(plan));
                    }

                    totalDelay += delay.Delay;
                    break;
                case null:
                    throw new ArgumentException(
                        "An automation plan contains a null step.",
                        nameof(plan));
                default:
                    throw new ArgumentException(
                        $"Unsupported automation step '{step.GetType().Name}'.",
                        nameof(plan));
            }
        }

        if (totalDelay != plan.TotalDelay)
        {
            throw new ArgumentException(
                "Automation plan delay metadata does not match its steps.",
                nameof(plan));
        }
    }

    private static TerminalAutomationTargetOutcome Outcome(
        TerminalAutomationTarget target,
        TerminalAutomationOutcomeKind kind,
        string? errorCode = null)
    {
        return new TerminalAutomationTargetOutcome(
            target.SessionId,
            target.OperationGeneration,
            kind,
            errorCode);
    }

    private static ValueTask DefaultDelayAsync(
        TimeSpan delay,
        CancellationToken cancellationToken)
    {
        return new ValueTask(Task.Delay(delay, cancellationToken));
    }
}
