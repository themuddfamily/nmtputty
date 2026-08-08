using NmTputty.Core.Security;
using NmTputty.Core.Models;
using NmTputty.Core.Services;

namespace NmTputty.Core.Tests;

internal static class CredentialCleanupScenarios
{
    public static void RunAll()
    {
        FailedEntriesRemainRetryable();
        LiveProfilesAreNeverQueuedForDeletion();
        WorkspacePersistenceReconcilesAndRollsBackTheQueue();
    }

    private static void LiveProfilesAreNeverQueuedForDeletion()
    {
        var liveId = Guid.NewGuid();
        var removedId = Guid.NewGuid();
        Equal(
            [removedId],
            CredentialCleanupQueuePolicy.Reconcile(
                [Guid.Empty, liveId, removedId, removedId],
                [liveId]));
    }

    private static void WorkspacePersistenceReconcilesAndRollsBackTheQueue()
    {
        var root = Path.Combine(
            Path.GetTempPath(),
            $"nmtputty-credential-queue-{Guid.NewGuid():N}");
        var path = Path.Combine(root, "workspace.json");
        Directory.CreateDirectory(root);
        try
        {
            var liveId = Guid.NewGuid();
            var removedId = Guid.NewGuid();
            var document = new WorkspaceDocument
            {
                Profiles =
                [
                    new ConnectionProfile
                    {
                        Id = liveId,
                        Name = "Live",
                        Host = "live.invalid",
                    },
                ],
                PendingCredentialDeletionProfileIds =
                    [liveId, removedId],
            };
            var store = new JsonWorkspaceStore(path);
            store.SaveAsync(document).GetAwaiter().GetResult();
            Equal([removedId], document.PendingCredentialDeletionProfileIds);
            var loaded = store.LoadAsync().GetAwaiter().GetResult();
            Equal([removedId], loaded.PendingCredentialDeletionProfileIds);

            var originalQueue = new List<Guid> { liveId };
            document.PendingCredentialDeletionProfileIds = originalQueue;
            document.Profiles[0].Name = "invalid\nname";
            try
            {
                store.SaveAsync(document).GetAwaiter().GetResult();
                throw new InvalidOperationException(
                    "An invalid workspace save unexpectedly succeeded.");
            }
            catch (InvalidDataException)
            {
            }

            if (!ReferenceEquals(
                    originalQueue,
                    document.PendingCredentialDeletionProfileIds))
            {
                throw new InvalidOperationException(
                    "A failed save did not restore the exact cleanup queue.");
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static void FailedEntriesRemainRetryable()
    {
        var completedId = Guid.NewGuid();
        var failedId = Guid.NewGuid();
        var vault = new RecordingVault([failedId]);
        var service = new CredentialCleanupService(vault);

        var first = service.RetryAsync(
                [completedId, failedId, completedId])
            .GetAwaiter()
            .GetResult();
        Equal([completedId], first.CompletedProfileIds);
        Equal([failedId], first.PendingProfileIds);
        Equal([completedId, failedId], vault.Attempts);

        vault.FailingIds.Clear();
        var second = service.RetryAsync(first.PendingProfileIds)
            .GetAwaiter()
            .GetResult();
        Equal([failedId], second.CompletedProfileIds);
        Equal([], second.PendingProfileIds);
    }

    private static void Equal<T>(
        IEnumerable<T> expected,
        IEnumerable<T> actual)
    {
        if (!expected.SequenceEqual(actual))
        {
            throw new InvalidOperationException(
                $"Expected [{string.Join(", ", expected)}], got " +
                $"[{string.Join(", ", actual)}].");
        }
    }

    private sealed class RecordingVault(IEnumerable<Guid> failingIds)
        : ICredentialVault
    {
        public HashSet<Guid> FailingIds { get; } = failingIds.ToHashSet();

        public List<Guid> Attempts { get; } = [];

        public ValueTask<bool> ExistsAsync(
            CredentialReference reference,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public ValueTask StoreAsync(
            CredentialReference reference,
            CredentialLease credential,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public ValueTask<CredentialLease?> RetrieveAsync(
            CredentialReference reference,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public ValueTask<bool> DeleteAsync(
            CredentialReference reference,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Attempts.Add(reference.ProfileId);
            if (FailingIds.Contains(reference.ProfileId))
            {
                throw new CredentialVaultUnavailableException(
                    "Injected cleanup failure.");
            }

            return ValueTask.FromResult(true);
        }
    }
}
