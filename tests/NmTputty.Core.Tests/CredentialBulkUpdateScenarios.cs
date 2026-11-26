using NmTputty.Core.Security;
using NmTputty.Core.Models;

namespace NmTputty.Core.Tests;

internal static class CredentialBulkUpdateScenarios
{
    private static readonly Guid FirstProfileId =
        Guid.Parse("843d2cb1-c799-4eb8-b18b-37dfcc178582");
    private static readonly Guid SecondProfileId =
        Guid.Parse("01ed3afd-e873-46c5-92c6-81a665f11e3e");

    public static IReadOnlyList<(string Name, Action Test)> Cases { get; } =
    [
        ("Bulk credential update replaces every selected credential", ReplacesAll),
        ("Bulk credential update snapshots before writing", SnapshotFailureDoesNotWrite),
        ("Bulk credential update rolls back partial writes", RollsBackPartialWrite),
        ("Bulk credential update rolls back cancellation", RollsBackCancellation),
        ("Bulk credential update reports rollback failures", ReportsRollbackFailure),
        ("Bulk credential update validates bounded unique targets", ValidatesTargets),
        ("Profile credentials restore after failed profile saves", RestoresProfileCredential),
        ("Bulk usernames and credentials recover together", UpdatesAndRestoresUsernames),
    ];

    public static void RunAll()
    {
        foreach (var (_, test) in Cases)
        {
            test();
        }
    }

    private static void RestoresProfileCredential()
    {
        var vault = new FakeCredentialVault(new Dictionary<Guid, string?> { [FirstProfileId] = "previous" });
        var service = new ProfileCredentialCommitService(vault);
        using var replacement = new CredentialLease("new-canary".AsSpan());
        var result = service.CommitAsync(FirstProfileId, ProfileCredentialChange.Replace, replacement,
            () => Task.FromResult(false)).GetAwaiter().GetResult();
        Equal(ProfileCredentialCommitOutcome.SaveFailed, result);
        Equal("previous", vault.ReadSecret(FirstProfileId));
        True(vault.RetrievedLeases.All(lease => lease.IsDisposed));
        result = service.CommitAsync(FirstProfileId, ProfileCredentialChange.Forget, null,
            () => throw new InvalidOperationException("Synthetic save failure")).GetAwaiter().GetResult();
        Equal(ProfileCredentialCommitOutcome.SaveFailed, result);
        Equal("previous", vault.ReadSecret(FirstProfileId));
        result = service.CommitAsync(FirstProfileId, ProfileCredentialChange.Replace, replacement,
            () => Task.FromResult(true)).GetAwaiter().GetResult();
        Equal(ProfileCredentialCommitOutcome.Completed, result);
        Equal("new-canary", vault.ReadSecret(FirstProfileId));
        True(!replacement.IsDisposed);
    }

    private static void UpdatesAndRestoresUsernames()
    {
        var profiles = new[]
        {
            new ConnectionProfile { Id = FirstProfileId, Username = "alpha" },
            new ConnectionProfile { Id = SecondProfileId, Username = "beta" },
        };
        var vault = new FakeCredentialVault(new Dictionary<Guid, string?>
        {
            [FirstProfileId] = "first-canary",
            [SecondProfileId] = "second-canary",
        })
        { StoreFailureCallNumbers = [2], MutateBeforeStoreFailure = true };
        using var replacement = new CredentialLease("new-canary".AsSpan());
        var saves = new List<string>();
        var result = new ProfileBulkUpdateService(vault).ApplyAsync(profiles, "new-user", replacement, () =>
        {
            saves.Add(string.Join(",", profiles.Select(profile => profile.Username)));
            return Task.FromResult(true);
        }).GetAwaiter().GetResult();
        Equal(ProfileBulkUpdateOutcome.CredentialFailed, result.Outcome);
        Equal("new-user,new-user|alpha,beta", string.Join("|", saves));
        Equal("alpha", profiles[0].Username);
        Equal("beta", profiles[1].Username);
        Equal("first-canary", vault.ReadSecret(FirstProfileId));
        Equal("second-canary", vault.ReadSecret(SecondProfileId));
        result = new ProfileBulkUpdateService(vault).ApplyAsync(profiles, string.Empty, null,
            () => Task.FromResult(true)).GetAwaiter().GetResult();
        Equal(ProfileBulkUpdateOutcome.Completed, result.Outcome);
        True(profiles.All(profile => profile.Username == string.Empty));
        result = new ProfileBulkUpdateService(vault).ApplyAsync(profiles, "must-rollback", null,
            () => Task.FromResult(false)).GetAwaiter().GetResult();
        Equal(ProfileBulkUpdateOutcome.SaveFailed, result.Outcome);
        True(profiles.All(profile => profile.Username == string.Empty));
    }

    private static void ReplacesAll()
    {
        var vault = new FakeCredentialVault(
            new Dictionary<Guid, string?>
            {
                [FirstProfileId] = "old-first",
                [SecondProfileId] = null,
            });
        using var replacement = new CredentialLease("replacement-canary".AsSpan());

        var result = new CredentialBulkUpdateService(vault)
            .ReplaceAsync([FirstProfileId, SecondProfileId], replacement)
            .GetAwaiter()
            .GetResult();

        Equal(CredentialBulkUpdateOutcomeKind.Completed, result.Kind);
        Equal(2, result.UpdatedCount);
        Equal("replacement-canary", vault.ReadSecret(FirstProfileId));
        Equal("replacement-canary", vault.ReadSecret(SecondProfileId));
        True(!replacement.IsDisposed);
        True(!result.ToString().Contains("replacement-canary", StringComparison.Ordinal));
        True(vault.RetrievedLeases.All(lease => lease.IsDisposed));
    }

    private static void SnapshotFailureDoesNotWrite()
    {
        var vault = new FakeCredentialVault(
            new Dictionary<Guid, string?>
            {
                [FirstProfileId] = "old-first",
                [SecondProfileId] = "old-second",
            })
        {
            RetrieveFailureProfileId = SecondProfileId,
        };
        using var replacement = new CredentialLease("replacement".AsSpan());

        var result = new CredentialBulkUpdateService(vault)
            .ReplaceAsync([FirstProfileId, SecondProfileId], replacement)
            .GetAwaiter()
            .GetResult();

        Equal(CredentialBulkUpdateOutcomeKind.FailedNoChanges, result.Kind);
        Equal(CredentialBulkUpdateService.ReadFailedErrorCode, result.ErrorCode!);
        Equal(0, vault.StoreCallCount);
        Equal("old-first", vault.ReadSecret(FirstProfileId));
        Equal("old-second", vault.ReadSecret(SecondProfileId));
        True(vault.RetrievedLeases.All(lease => lease.IsDisposed));
    }

    private static void RollsBackPartialWrite()
    {
        var vault = new FakeCredentialVault(
            new Dictionary<Guid, string?>
            {
                [FirstProfileId] = "old-first",
                [SecondProfileId] = null,
            })
        {
            StoreFailureCallNumbers = [2],
            MutateBeforeStoreFailure = true,
        };
        using var replacement = new CredentialLease("replacement".AsSpan());

        var result = new CredentialBulkUpdateService(vault)
            .ReplaceAsync([FirstProfileId, SecondProfileId], replacement)
            .GetAwaiter()
            .GetResult();

        Equal(CredentialBulkUpdateOutcomeKind.RolledBack, result.Kind);
        Equal(CredentialBulkUpdateService.StoreFailedErrorCode, result.ErrorCode!);
        Equal(2, result.RolledBackCount);
        Equal("old-first", vault.ReadSecret(FirstProfileId));
        True(vault.ReadSecret(SecondProfileId) is null);
    }

    private static void ReportsRollbackFailure()
    {
        var vault = new FakeCredentialVault(
            new Dictionary<Guid, string?>
            {
                [FirstProfileId] = "old-first",
                [SecondProfileId] = "old-second",
            })
        {
            StoreFailureCallNumbers = [2, 4],
            MutateBeforeStoreFailure = true,
        };
        using var replacement = new CredentialLease("replacement".AsSpan());

        var result = new CredentialBulkUpdateService(vault)
            .ReplaceAsync([FirstProfileId, SecondProfileId], replacement)
            .GetAwaiter()
            .GetResult();

        Equal(CredentialBulkUpdateOutcomeKind.RollbackFailed, result.Kind);
        Equal(
            CredentialBulkUpdateService.RollbackFailedErrorCode,
            result.ErrorCode!);
        Equal(1, result.RollbackFailedCount);
        Equal(
            CredentialBulkUpdateItemStatus.RollbackFailed,
            result.Items.Single(item => item.ProfileId == FirstProfileId).Status);
        Equal("old-second", vault.ReadSecret(SecondProfileId));
    }

    private static void RollsBackCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        var vault = new FakeCredentialVault(
            new Dictionary<Guid, string?>
            {
                [FirstProfileId] = "old-first",
                [SecondProfileId] = "old-second",
            })
        {
            CancelOnStoreCallNumber = 2,
            CancellationSource = cancellation,
        };
        using var replacement = new CredentialLease("replacement".AsSpan());

        var result = new CredentialBulkUpdateService(vault)
            .ReplaceAsync(
                [FirstProfileId, SecondProfileId],
                replacement,
                cancellation.Token)
            .GetAwaiter()
            .GetResult();

        Equal(CredentialBulkUpdateOutcomeKind.Cancelled, result.Kind);
        Equal(2, result.RolledBackCount);
        Equal("old-first", vault.ReadSecret(FirstProfileId));
        Equal("old-second", vault.ReadSecret(SecondProfileId));
    }

    private static void ValidatesTargets()
    {
        var service = new CredentialBulkUpdateService(
            new FakeCredentialVault(new Dictionary<Guid, string?>()));
        using var replacement = new CredentialLease("replacement".AsSpan());

        Throws<ArgumentException>(() =>
            service.ReplaceAsync([], replacement).GetAwaiter().GetResult());
        Throws<ArgumentException>(() =>
            service.ReplaceAsync([Guid.Empty], replacement).GetAwaiter().GetResult());
        Throws<ArgumentException>(() =>
            service.ReplaceAsync(
                    [FirstProfileId, FirstProfileId],
                    replacement)
                .GetAwaiter()
                .GetResult());
        Throws<ArgumentOutOfRangeException>(() =>
            service.ReplaceAsync(
                    Enumerable.Range(
                            0,
                            CredentialBulkUpdateService.MaximumTargets + 1)
                        .Select(_ => Guid.NewGuid()),
                    replacement)
                .GetAwaiter()
                .GetResult());
    }

    private static void Throws<TException>(Action action)
        where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException)
        {
            return;
        }

        throw new InvalidOperationException(
            $"Expected {typeof(TException).Name}.");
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

    private sealed class FakeCredentialVault : ICredentialVault
    {
        private readonly Dictionary<Guid, string> _credentials;

        public FakeCredentialVault(IReadOnlyDictionary<Guid, string?> credentials)
        {
            _credentials = credentials
                .Where(pair => pair.Value is not null)
                .ToDictionary(pair => pair.Key, pair => pair.Value!);
        }

        public Guid? RetrieveFailureProfileId { get; init; }

        public HashSet<int> StoreFailureCallNumbers { get; init; } = [];

        public bool MutateBeforeStoreFailure { get; init; }

        public int? CancelOnStoreCallNumber { get; init; }

        public CancellationTokenSource? CancellationSource { get; init; }

        public int StoreCallCount { get; private set; }

        public List<CredentialLease> RetrievedLeases { get; } = [];

        public string? ReadSecret(Guid profileId)
        {
            return _credentials.GetValueOrDefault(profileId);
        }

        public ValueTask<bool> ExistsAsync(
            CredentialReference reference,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(
                _credentials.ContainsKey(reference.ProfileId));
        }

        public ValueTask StoreAsync(
            CredentialReference reference,
            CredentialLease credential,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            StoreCallCount++;

            char[]? copy = null;
            try
            {
                copy = new char[credential.Length];
                credential.CopyTo(copy);
                if (!StoreFailureCallNumbers.Contains(StoreCallCount) ||
                    MutateBeforeStoreFailure)
                {
                    _credentials[reference.ProfileId] = new string(copy);
                }

                if (CancelOnStoreCallNumber == StoreCallCount)
                {
                    CancellationSource?.Cancel();
                    cancellationToken.ThrowIfCancellationRequested();
                }
            }
            finally
            {
                if (copy is not null)
                {
                    Array.Clear(copy, 0, copy.Length);
                }
            }

            if (StoreFailureCallNumbers.Contains(StoreCallCount))
            {
                throw new InvalidOperationException("Synthetic store failure.");
            }

            return ValueTask.CompletedTask;
        }

        public ValueTask<CredentialLease?> RetrieveAsync(
            CredentialReference reference,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (RetrieveFailureProfileId == reference.ProfileId)
            {
                throw new InvalidOperationException("Synthetic retrieval failure.");
            }

            if (!_credentials.TryGetValue(reference.ProfileId, out var secret))
            {
                return ValueTask.FromResult<CredentialLease?>(null);
            }

            var lease = new CredentialLease(secret.AsSpan());
            RetrievedLeases.Add(lease);
            return ValueTask.FromResult<CredentialLease?>(lease);
        }

        public ValueTask<bool> DeleteAsync(
            CredentialReference reference,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(
                _credentials.Remove(reference.ProfileId));
        }
    }
}
