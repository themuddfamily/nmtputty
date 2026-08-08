namespace NmTputty.Core.Security;

public sealed record CredentialCleanupResult(
    IReadOnlyList<Guid> CompletedProfileIds,
    IReadOnlyList<Guid> PendingProfileIds);

public sealed class CredentialCleanupService
{
    private readonly ICredentialVault _vault;

    public CredentialCleanupService(ICredentialVault vault)
    {
        _vault = vault ?? throw new ArgumentNullException(nameof(vault));
    }

    public async Task<CredentialCleanupResult> RetryAsync(
        IEnumerable<Guid> profileIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profileIds);
        var pending = profileIds.Distinct().ToArray();
        if (pending.Any(profileId => profileId == Guid.Empty))
        {
            throw new ArgumentException(
                "Pending credential cleanup contains an empty profile ID.",
                nameof(profileIds));
        }

        var completed = new List<Guid>(pending.Length);
        var failed = new List<Guid>();
        foreach (var profileId in pending)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                _ = await _vault.DeleteAsync(
                    new CredentialReference(profileId),
                    cancellationToken);
                completed.Add(profileId);
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                // The durable queue remains the source of truth. A provider
                // failure for one entry must not prevent independent cleanup.
                failed.Add(profileId);
            }
        }

        return new CredentialCleanupResult(completed, failed);
    }
}
