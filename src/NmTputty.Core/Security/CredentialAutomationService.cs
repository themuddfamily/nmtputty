using NmTputty.Core.Automation;

namespace NmTputty.Core.Security;

public enum CredentialAutomationOutcomeKind
{
    Delivered,
    TextDeliveredButSubmitFailed,
    NoStoredCredential,
    TargetUnavailable,
    GenerationMismatch,
    VaultUnavailable,
    Failed,
    Cancelled,
}

public sealed record CredentialAutomationResult(
    Guid SessionId,
    long OperationGeneration,
    CredentialAutomationOutcomeKind Kind,
    bool MayHaveDeliveredText,
    string? ErrorCode = null);

public sealed record CredentialAutomationOptions
{
    public TimeSpan PreSendDelay { get; init; }

    public TimeSpan DeliveryTimeout { get; init; } = TimeSpan.FromSeconds(5);

    public bool SendEnter { get; init; } = true;

    public CredentialAutomationOptions Validate()
    {
        if (PreSendDelay < TimeSpan.Zero ||
            PreSendDelay > TimeSpan.FromMinutes(5))
        {
            throw new ArgumentOutOfRangeException(
                nameof(PreSendDelay),
                "Credential pre-send delay must be between 0 and 5 minutes.");
        }

        if (DeliveryTimeout < TimeSpan.FromMilliseconds(100) ||
            DeliveryTimeout > TimeSpan.FromSeconds(30))
        {
            throw new ArgumentOutOfRangeException(
                nameof(DeliveryTimeout),
                "Credential delivery timeout must be between 100 ms and 30 seconds.");
        }

        return this;
    }
}

public sealed class CredentialAutomationService
{
    public const string VaultUnavailableErrorCode =
        "credential.vault.unavailable";
    public const string VaultReadFailedErrorCode =
        "credential.vault.read_failed";
    public const string DeliveryFailedErrorCode =
        "credential.delivery.failed";
    public const string DeliveryTimedOutErrorCode =
        "credential.delivery.timeout";
    public const string SubmitFailedErrorCode =
        "credential.submit.failed";
    public const string DelayFailedErrorCode =
        "credential.delay.failed";

    private readonly ICredentialVault _vault;
    private readonly ITerminalAutomationSink _sink;
    private readonly CredentialAutomationOptions _options;
    private readonly Func<TimeSpan, CancellationToken, ValueTask> _delayAsync;

    public CredentialAutomationService(
        ICredentialVault vault,
        ITerminalAutomationSink sink,
        CredentialAutomationOptions? options = null,
        Func<TimeSpan, CancellationToken, ValueTask>? delayAsync = null)
    {
        _vault = vault ?? throw new ArgumentNullException(nameof(vault));
        _sink = sink ?? throw new ArgumentNullException(nameof(sink));
        _options = (options ?? new CredentialAutomationOptions()).Validate();
        _delayAsync = delayAsync ?? DefaultDelayAsync;
    }

    public async Task<CredentialAutomationResult> SendStoredCredentialAsync(
        Guid profileId,
        TerminalAutomationTarget target,
        CancellationToken cancellationToken = default)
    {
        var reference = new CredentialReference(profileId).Validate();
        ValidateTarget(target);

        var delayedResult = await WaitBeforeSendAsync(
                target,
                cancellationToken)
            .ConfigureAwait(false);
        if (delayedResult is not null)
        {
            return delayedResult;
        }

        try
        {
            using var credential = await _vault
                .RetrieveAsync(reference, cancellationToken)
                .ConfigureAwait(false);
            if (credential is null)
            {
                return Result(
                    target,
                    CredentialAutomationOutcomeKind.NoStoredCredential);
            }

            return await DeliverCredentialAsync(
                    credential,
                    target,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            return Result(
                target,
                CredentialAutomationOutcomeKind.Cancelled);
        }
        catch (OperationCanceledException)
        {
            return Result(
                target,
                CredentialAutomationOutcomeKind.VaultUnavailable,
                errorCode: VaultUnavailableErrorCode);
        }
        catch (CredentialVaultUnavailableException)
        {
            return Result(
                target,
                CredentialAutomationOutcomeKind.VaultUnavailable,
                errorCode: VaultUnavailableErrorCode);
        }
        catch (Exception)
        {
            return Result(
                target,
                CredentialAutomationOutcomeKind.Failed,
                errorCode: VaultReadFailedErrorCode);
        }
    }

    public async Task<CredentialAutomationResult> SendCredentialAsync(
        CredentialLease credential,
        TerminalAutomationTarget target,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(credential);
        ValidateTarget(target);

        var delayedResult = await WaitBeforeSendAsync(
                target,
                cancellationToken)
            .ConfigureAwait(false);
        if (delayedResult is not null)
        {
            return delayedResult;
        }

        return await DeliverCredentialAsync(
                credential,
                target,
                cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<CredentialAutomationResult?> WaitBeforeSendAsync(
        TerminalAutomationTarget target,
        CancellationToken cancellationToken)
    {
        if (_options.PreSendDelay <= TimeSpan.Zero)
        {
            return null;
        }

        try
        {
            await _delayAsync(_options.PreSendDelay, cancellationToken)
                .ConfigureAwait(false);
            return null;
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            return Result(
                target,
                CredentialAutomationOutcomeKind.Cancelled);
        }
        catch (Exception)
        {
            return Result(
                target,
                CredentialAutomationOutcomeKind.Failed,
                errorCode: DelayFailedErrorCode);
        }
    }

    private async Task<CredentialAutomationResult> DeliverCredentialAsync(
        CredentialLease credential,
        TerminalAutomationTarget target,
        CancellationToken cancellationToken)
    {
        char[]? deliveryBuffer = null;
        var deliveryStarted = false;
        var textDelivered = false;

        try
        {
            deliveryBuffer = new char[credential.Length];
            credential.CopyTo(deliveryBuffer);

            using var deliveryCancellation =
                CancellationTokenSource.CreateLinkedTokenSource(
                    cancellationToken);
            deliveryCancellation.CancelAfter(_options.DeliveryTimeout);

            deliveryStarted = true;
            var textStatus = await _sink.SendTextAsync(
                    target,
                    deliveryBuffer.AsMemory(),
                    deliveryCancellation.Token)
                .ConfigureAwait(false);
            if (textStatus != TerminalAutomationDeliveryStatus.Delivered)
            {
                return FromDeliveryStatus(target, textStatus);
            }

            textDelivered = true;
            if (!_options.SendEnter)
            {
                return Result(
                    target,
                    CredentialAutomationOutcomeKind.Delivered,
                    mayHaveDeliveredText: true);
            }

            var submitStatus = await _sink.SendKeyAsync(
                    target,
                    TerminalAutomationKey.Enter,
                    deliveryCancellation.Token)
                .ConfigureAwait(false);
            if (submitStatus != TerminalAutomationDeliveryStatus.Delivered)
            {
                return Result(
                    target,
                    CredentialAutomationOutcomeKind.TextDeliveredButSubmitFailed,
                    mayHaveDeliveredText: true,
                    errorCode: SubmitFailedErrorCode);
            }

            return Result(
                target,
                CredentialAutomationOutcomeKind.Delivered,
                mayHaveDeliveredText: true);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            return Result(
                target,
                CredentialAutomationOutcomeKind.Cancelled,
                mayHaveDeliveredText: deliveryStarted);
        }
        catch (OperationCanceledException)
        {
            return Result(
                target,
                textDelivered
                    ? CredentialAutomationOutcomeKind.TextDeliveredButSubmitFailed
                    : CredentialAutomationOutcomeKind.Failed,
                mayHaveDeliveredText: deliveryStarted,
                errorCode: textDelivered
                    ? SubmitFailedErrorCode
                    : DeliveryTimedOutErrorCode);
        }
        catch (Exception)
        {
            return Result(
                target,
                textDelivered
                    ? CredentialAutomationOutcomeKind.TextDeliveredButSubmitFailed
                    : CredentialAutomationOutcomeKind.Failed,
                mayHaveDeliveredText: deliveryStarted,
                errorCode: textDelivered
                    ? SubmitFailedErrorCode
                    : DeliveryFailedErrorCode);
        }
        finally
        {
            if (deliveryBuffer is not null)
            {
                Array.Clear(deliveryBuffer, 0, deliveryBuffer.Length);
            }
        }
    }

    private static CredentialAutomationResult FromDeliveryStatus(
        TerminalAutomationTarget target,
        TerminalAutomationDeliveryStatus status)
    {
        return status switch
        {
            TerminalAutomationDeliveryStatus.TargetUnavailable => Result(
                target,
                CredentialAutomationOutcomeKind.TargetUnavailable),
            TerminalAutomationDeliveryStatus.GenerationMismatch => Result(
                target,
                CredentialAutomationOutcomeKind.GenerationMismatch),
            _ => Result(
                target,
                CredentialAutomationOutcomeKind.Failed,
                errorCode: DeliveryFailedErrorCode),
        };
    }

    private static void ValidateTarget(TerminalAutomationTarget target)
    {
        if (target.SessionId == Guid.Empty)
        {
            throw new ArgumentException(
                "A credential target requires a non-empty session ID.",
                nameof(target));
        }

        if (target.OperationGeneration <= 0)
        {
            throw new ArgumentException(
                "A credential target requires a positive operation generation.",
                nameof(target));
        }
    }

    private static CredentialAutomationResult Result(
        TerminalAutomationTarget target,
        CredentialAutomationOutcomeKind kind,
        bool mayHaveDeliveredText = false,
        string? errorCode = null)
    {
        return new CredentialAutomationResult(
            target.SessionId,
            target.OperationGeneration,
            kind,
            mayHaveDeliveredText,
            errorCode);
    }

    private static ValueTask DefaultDelayAsync(
        TimeSpan delay,
        CancellationToken cancellationToken)
    {
        return new ValueTask(Task.Delay(delay, cancellationToken));
    }
}
