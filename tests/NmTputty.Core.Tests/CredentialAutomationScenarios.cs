using NmTputty.Core.Automation;
using NmTputty.Core.Security;

namespace NmTputty.Core.Tests;

internal static class CredentialAutomationScenarios
{
    private static readonly Guid ProfileId =
        Guid.Parse("56642482-d6b5-4ead-b7d6-7e2fff98b91d");
    private static readonly TerminalAutomationTarget Target =
        new(
            Guid.Parse("b0d9dfb2-27be-437f-af75-38ef59909415"),
            OperationGeneration: 7);

    public static IReadOnlyList<(string Name, Action Test)> Cases { get; } =
    [
        ("Credential automation clears every secret buffer", ClearsSecretBuffers),
        ("Credential automation sends a prompt-only lease", SendsPromptOnlyLease),
        ("Credential automation reports missing credentials", ReportsMissingCredential),
        ("Credential automation reports partial submit failure", ReportsPartialSubmitFailure),
        ("Credential automation reports generation mismatch", ReportsGenerationMismatch),
        ("Credential automation cancels before vault retrieval", CancelsBeforeRetrieval),
        ("Credential automation reports unavailable vault", ReportsUnavailableVault),
    ];

    public static void RunAll()
    {
        foreach (var (_, test) in Cases)
        {
            test();
        }
    }

    private static void ClearsSecretBuffers()
    {
        var vault = new FakeCredentialVault("test-secret");
        var sink = new FakeCredentialSink();
        var service = new CredentialAutomationService(vault, sink);

        var result = service
            .SendStoredCredentialAsync(ProfileId, Target)
            .GetAwaiter()
            .GetResult();

        Equal(CredentialAutomationOutcomeKind.Delivered, result.Kind);
        True(result.MayHaveDeliveredText);
        Equal(1, sink.TextCallCount);
        Equal(1, sink.KeyCallCount);
        Equal(TerminalAutomationKey.Enter, sink.LastKey!.Value);
        True(vault.LastLease!.IsDisposed);
        True(sink.CapturedText.Span.ToArray().All(character => character == '\0'));
    }

    private static void SendsPromptOnlyLease()
    {
        var vault = new FakeCredentialVault(secret: null);
        var sink = new FakeCredentialSink();
        var service = new CredentialAutomationService(vault, sink);
        using var credential = new CredentialLease("one-shot".AsSpan());

        var result = service
            .SendCredentialAsync(credential, Target)
            .GetAwaiter()
            .GetResult();

        Equal(CredentialAutomationOutcomeKind.Delivered, result.Kind);
        Equal(0, vault.RetrieveCallCount);
        True(!credential.IsDisposed);
        True(sink.CapturedText.Span.ToArray().All(character => character == '\0'));
    }

    private static void ReportsMissingCredential()
    {
        var vault = new FakeCredentialVault(secret: null);
        var sink = new FakeCredentialSink();

        var result = new CredentialAutomationService(vault, sink)
            .SendStoredCredentialAsync(ProfileId, Target)
            .GetAwaiter()
            .GetResult();

        Equal(CredentialAutomationOutcomeKind.NoStoredCredential, result.Kind);
        Equal(0, sink.TextCallCount);
        True(!result.MayHaveDeliveredText);
    }

    private static void ReportsPartialSubmitFailure()
    {
        var vault = new FakeCredentialVault("test-secret");
        var sink = new FakeCredentialSink
        {
            KeyStatus = TerminalAutomationDeliveryStatus.TargetUnavailable,
        };

        var result = new CredentialAutomationService(vault, sink)
            .SendStoredCredentialAsync(ProfileId, Target)
            .GetAwaiter()
            .GetResult();

        Equal(
            CredentialAutomationOutcomeKind.TextDeliveredButSubmitFailed,
            result.Kind);
        Equal(CredentialAutomationService.SubmitFailedErrorCode, result.ErrorCode!);
        True(result.MayHaveDeliveredText);
    }

    private static void ReportsGenerationMismatch()
    {
        var vault = new FakeCredentialVault("test-secret");
        var sink = new FakeCredentialSink
        {
            TextStatus = TerminalAutomationDeliveryStatus.GenerationMismatch,
        };

        var result = new CredentialAutomationService(vault, sink)
            .SendStoredCredentialAsync(ProfileId, Target)
            .GetAwaiter()
            .GetResult();

        Equal(CredentialAutomationOutcomeKind.GenerationMismatch, result.Kind);
        True(!result.MayHaveDeliveredText);
        Equal(0, sink.KeyCallCount);
    }

    private static void CancelsBeforeRetrieval()
    {
        var vault = new FakeCredentialVault("test-secret");
        var sink = new FakeCredentialSink();
        var service = new CredentialAutomationService(
            vault,
            sink,
            new CredentialAutomationOptions
            {
                PreSendDelay = TimeSpan.FromSeconds(1),
            });
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var result = service
            .SendStoredCredentialAsync(
                ProfileId,
                Target,
                cancellation.Token)
            .GetAwaiter()
            .GetResult();

        Equal(CredentialAutomationOutcomeKind.Cancelled, result.Kind);
        Equal(0, vault.RetrieveCallCount);
        Equal(0, sink.TextCallCount);
    }

    private static void ReportsUnavailableVault()
    {
        var vault = new FakeCredentialVault("test-secret")
        {
            IsUnavailable = true,
        };
        var result = new CredentialAutomationService(
                vault,
                new FakeCredentialSink())
            .SendStoredCredentialAsync(ProfileId, Target)
            .GetAwaiter()
            .GetResult();

        Equal(CredentialAutomationOutcomeKind.VaultUnavailable, result.Kind);
        Equal(
            CredentialAutomationService.VaultUnavailableErrorCode,
            result.ErrorCode!);
        True(!result.MayHaveDeliveredText);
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

    private sealed class FakeCredentialVault(string? secret) : ICredentialVault
    {
        public bool IsUnavailable { get; init; }

        public int RetrieveCallCount { get; private set; }

        public CredentialLease? LastLease { get; private set; }

        public ValueTask<bool> ExistsAsync(
            CredentialReference reference,
            CancellationToken cancellationToken = default)
        {
            return ValueTask.FromResult(secret is not null);
        }

        public ValueTask StoreAsync(
            CredentialReference reference,
            CredentialLease credential,
            CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public ValueTask<CredentialLease?> RetrieveAsync(
            CredentialReference reference,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RetrieveCallCount++;

            if (IsUnavailable)
            {
                throw new CredentialVaultUnavailableException(
                    "Synthetic unavailable vault.");
            }

            LastLease = secret is null
                ? null
                : new CredentialLease(secret.AsSpan());
            return ValueTask.FromResult(LastLease);
        }

        public ValueTask<bool> DeleteAsync(
            CredentialReference reference,
            CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }
    }

    private sealed class FakeCredentialSink : ITerminalAutomationSink
    {
        public TerminalAutomationDeliveryStatus TextStatus { get; init; } =
            TerminalAutomationDeliveryStatus.Delivered;

        public TerminalAutomationDeliveryStatus KeyStatus { get; init; } =
            TerminalAutomationDeliveryStatus.Delivered;

        public int TextCallCount { get; private set; }

        public int KeyCallCount { get; private set; }

        public ReadOnlyMemory<char> CapturedText { get; private set; }

        public TerminalAutomationKey? LastKey { get; private set; }

        public ValueTask<TerminalAutomationDeliveryStatus> SendTextAsync(
            TerminalAutomationTarget target,
            ReadOnlyMemory<char> text,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            TextCallCount++;
            CapturedText = text;
            return ValueTask.FromResult(TextStatus);
        }

        public ValueTask<TerminalAutomationDeliveryStatus> SendKeyAsync(
            TerminalAutomationTarget target,
            TerminalAutomationKey key,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            KeyCallCount++;
            LastKey = key;
            return ValueTask.FromResult(KeyStatus);
        }
    }
}
