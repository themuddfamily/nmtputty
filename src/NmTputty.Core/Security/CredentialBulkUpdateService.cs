namespace NmTputty.Core.Security;

public enum CredentialBulkUpdateOutcomeKind
{
    Completed,
    FailedNoChanges,
    Cancelled,
    RolledBack,
    RollbackFailed,
}

public enum CredentialBulkUpdateItemStatus
{
    NotChanged,
    Updated,
    RolledBack,
    RollbackFailed,
}

public sealed record CredentialBulkUpdateItem(
    Guid ProfileId,
    CredentialBulkUpdateItemStatus Status);

public sealed record CredentialBulkUpdateResult(
    CredentialBulkUpdateOutcomeKind Kind,
    IReadOnlyList<CredentialBulkUpdateItem> Items,
    Guid? FailureProfileId = null,
    string? ErrorCode = null)
{
    public int UpdatedCount =>
        Items.Count(item => item.Status == CredentialBulkUpdateItemStatus.Updated);

    public int RolledBackCount =>
        Items.Count(item => item.Status == CredentialBulkUpdateItemStatus.RolledBack);

    public int RollbackFailedCount =>
        Items.Count(item => item.Status == CredentialBulkUpdateItemStatus.RollbackFailed);
}

public sealed class CredentialBulkUpdateService
{
    public const int MaximumTargets = 64;
    public const string ReadFailedErrorCode = "credential.bulk.read_failed";
    public const string StoreFailedErrorCode = "credential.bulk.store_failed";
    public const string RollbackFailedErrorCode = "credential.bulk.rollback_failed";

    private readonly ICredentialVault _vault;

    public CredentialBulkUpdateService(ICredentialVault vault)
    {
        _vault = vault ?? throw new ArgumentNullException(nameof(vault));
    }

    public async Task<CredentialBulkUpdateResult> ReplaceAsync(
        IEnumerable<Guid> profileIds,
        CredentialLease credential,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profileIds);
        ArgumentNullException.ThrowIfNull(credential);
        _ = credential.Length;

        var targets = profileIds.ToArray();
        ValidateTargets(targets);

        var snapshots = new Dictionary<Guid, CredentialLease?>(targets.Length);
        try
        {
            foreach (var profileId in targets)
            {
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    snapshots.Add(
                        profileId,
                        await _vault.RetrieveAsync(
                                new CredentialReference(profileId),
                                cancellationToken)
                            .ConfigureAwait(false));
                }
                catch (OperationCanceledException)
                    when (cancellationToken.IsCancellationRequested)
                {
                    return CreateResult(
                        CredentialBulkUpdateOutcomeKind.Cancelled,
                        targets,
                        [],
                        [],
                        profileId);
                }
                catch (Exception)
                {
                    return CreateResult(
                        CredentialBulkUpdateOutcomeKind.FailedNoChanges,
                        targets,
                        [],
                        [],
                        profileId,
                        ReadFailedErrorCode);
                }
            }

            return await ApplyAndRollbackOnFailureAsync(
                    targets,
                    snapshots,
                    credential,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            foreach (var snapshot in snapshots.Values)
            {
                snapshot?.Dispose();
            }
        }
    }

    private async Task<CredentialBulkUpdateResult> ApplyAndRollbackOnFailureAsync(
        IReadOnlyList<Guid> targets,
        IReadOnlyDictionary<Guid, CredentialLease?> snapshots,
        CredentialLease credential,
        CancellationToken cancellationToken)
    {
        var attempted = new List<Guid>(targets.Count);
        Guid? failureProfileId = null;
        var cancelled = false;

        try
        {
            foreach (var profileId in targets)
            {
                failureProfileId = profileId;
                cancellationToken.ThrowIfCancellationRequested();

                // A vault write can fail after changing persistent state, so the
                // current target participates in rollback even when StoreAsync throws.
                attempted.Add(profileId);
                await _vault.StoreAsync(
                        new CredentialReference(profileId),
                        credential,
                        cancellationToken)
                    .ConfigureAwait(false);
            }

            return CreateResult(
                CredentialBulkUpdateOutcomeKind.Completed,
                targets,
                targets,
                []);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            cancelled = true;
        }
        catch (Exception)
        {
            // The rollback below deliberately uses CancellationToken.None so a
            // cancelled or failed foreground operation cannot interrupt recovery.
        }

        var rollbackFailures = new HashSet<Guid>();
        for (var index = attempted.Count - 1; index >= 0; index--)
        {
            var profileId = attempted[index];
            try
            {
                var reference = new CredentialReference(profileId);
                var snapshot = snapshots[profileId];
                if (snapshot is null)
                {
                    await _vault.DeleteAsync(
                            reference,
                            CancellationToken.None)
                        .ConfigureAwait(false);
                }
                else
                {
                    await _vault.StoreAsync(
                            reference,
                            snapshot,
                            CancellationToken.None)
                        .ConfigureAwait(false);
                }
            }
            catch (Exception)
            {
                rollbackFailures.Add(profileId);
            }
        }

        if (rollbackFailures.Count > 0)
        {
            return CreateResult(
                CredentialBulkUpdateOutcomeKind.RollbackFailed,
                targets,
                [],
                attempted,
                failureProfileId,
                RollbackFailedErrorCode,
                rollbackFailures);
        }

        return CreateResult(
            cancelled
                ? CredentialBulkUpdateOutcomeKind.Cancelled
                : CredentialBulkUpdateOutcomeKind.RolledBack,
            targets,
            [],
            attempted,
            failureProfileId,
            cancelled ? null : StoreFailedErrorCode);
    }

    private static CredentialBulkUpdateResult CreateResult(
        CredentialBulkUpdateOutcomeKind kind,
        IReadOnlyList<Guid> targets,
        IReadOnlyCollection<Guid> updated,
        IReadOnlyCollection<Guid> rolledBack,
        Guid? failureProfileId = null,
        string? errorCode = null,
        IReadOnlySet<Guid>? rollbackFailures = null)
    {
        var updatedIds = updated as IReadOnlySet<Guid> ?? updated.ToHashSet();
        var rolledBackIds =
            rolledBack as IReadOnlySet<Guid> ?? rolledBack.ToHashSet();
        rollbackFailures ??= new HashSet<Guid>();

        return new CredentialBulkUpdateResult(
            kind,
            targets
                .Select(profileId => new CredentialBulkUpdateItem(
                    profileId,
                    rollbackFailures.Contains(profileId)
                        ? CredentialBulkUpdateItemStatus.RollbackFailed
                        : updatedIds.Contains(profileId)
                            ? CredentialBulkUpdateItemStatus.Updated
                            : rolledBackIds.Contains(profileId)
                                ? CredentialBulkUpdateItemStatus.RolledBack
                                : CredentialBulkUpdateItemStatus.NotChanged))
                .ToArray(),
            failureProfileId,
            errorCode);
    }

    private static void ValidateTargets(IReadOnlyCollection<Guid> targets)
    {
        if (targets.Count == 0)
        {
            throw new ArgumentException(
                "Select at least one profile to update.",
                nameof(targets));
        }

        if (targets.Count > MaximumTargets)
        {
            throw new ArgumentOutOfRangeException(
                nameof(targets),
                $"Credential updates are limited to {MaximumTargets} profiles.");
        }

        if (targets.Contains(Guid.Empty))
        {
            throw new ArgumentException(
                "Credential targets require non-empty profile IDs.",
                nameof(targets));
        }

        if (targets.Distinct().Count() != targets.Count)
        {
            throw new ArgumentException(
                "Credential targets must be unique.",
                nameof(targets));
        }
    }
}
