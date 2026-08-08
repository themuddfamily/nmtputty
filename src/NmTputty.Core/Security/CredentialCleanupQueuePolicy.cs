namespace NmTputty.Core.Security;

public static class CredentialCleanupQueuePolicy
{
    public static IReadOnlyList<Guid> Reconcile(
        IEnumerable<Guid>? pendingProfileIds,
        IEnumerable<Guid>? liveProfileIds)
    {
        var liveIds = (liveProfileIds ?? [])
            .Where(profileId => profileId != Guid.Empty)
            .ToHashSet();
        var included = new HashSet<Guid>();
        return (pendingProfileIds ?? [])
            .Where(profileId =>
                profileId != Guid.Empty &&
                !liveIds.Contains(profileId) &&
                included.Add(profileId))
            .ToArray();
    }
}
