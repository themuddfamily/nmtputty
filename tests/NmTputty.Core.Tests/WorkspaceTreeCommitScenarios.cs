using NmTputty.Core.Models;
using NmTputty.Core.Services;

namespace NmTputty.Core.Tests;

internal static class WorkspaceTreeCommitScenarios
{
    public static IReadOnlyList<(string Name, Action Test)> Cases { get; } =
    [
        ("Workspace tree commit persists independent copies", PersistsIndependentCopies),
        ("Workspace tree commit preserves matching live objects", PreservesMatchingLiveObjects),
        ("Workspace tree commit rolls back every prepared field", RollsBackPreparedFields),
        ("Workspace tree commit restores matching live objects after failure", RestoresMatchingLiveObjectsAfterFailure),
        ("Workspace tree commit rejects ambiguous identifiers before mutation", RejectsAmbiguousIdentifiersBeforeMutation),
        ("Workspace tree commit rejects invalid graphs before mutation", RejectsInvalidGraphBeforeMutation),
        ("Workspace tree commit cancellation leaves the target unchanged", CancellationLeavesTargetUnchanged),
        ("Workspace tree append preserves existing object identity", AppendPreservesExistingIdentity),
        ("Workspace tree append rejects ID collisions before mutation", AppendRejectsIdCollisionsBeforeMutation),
        ("Workspace tree append failure removes only appended copies", AppendFailureRemovesOnlyCopies),
        ("Workspace tree removal preserves remaining object identity", RemovalPreservesRemainingIdentity),
        ("Workspace tree removal failure restores exact collections", RemovalFailureRestoresCollections),
        ("Workspace tree moves persist without replacing objects", MovesPreserveObjectIdentity),
        ("Workspace tree move failure restores exact parents", MoveFailureRestoresParents),
        ("Workspace tree edits preserve live object identity", EditsPreserveObjectIdentity),
        ("Workspace tree edit failure restores exact values", EditFailureRestoresValues),
    ];

    public static void RunAll()
    {
        foreach (var (_, test) in Cases)
        {
            test();
        }
    }

    private static void PersistsIndependentCopies()
    {
        var originalFolder = new ConnectionFolder { Name = "Original" };
        var target = new WorkspaceDocument
        {
            Folders = [originalFolder],
        };
        var importedFolder = new ConnectionFolder { Name = "Imported" };
        var importedProfile = new ConnectionProfile
        {
            Name = "Imported server",
            Host = "imported.example.test",
            FolderId = importedFolder.Id,
        };
        var replacement = new WorkspaceDocument
        {
            Folders = [importedFolder],
            Profiles = [importedProfile],
        };
        var store = new RecordingWorkspaceStore();

        new WorkspaceTreeCommitService(store)
            .CommitAsync(target, replacement)
            .GetAwaiter()
            .GetResult();

        True(store.SaveCount == 1, "The replacement tree was not saved once.");
        True(
            target.Folders.Single().Id == importedFolder.Id &&
            target.Profiles.Single().Id == importedProfile.Id,
            "The committed tree changed identity.");
        True(
            !ReferenceEquals(target.Folders, replacement.Folders) &&
            !ReferenceEquals(target.Profiles, replacement.Profiles) &&
            !ReferenceEquals(target.Folders.Single(), importedFolder) &&
            !ReferenceEquals(target.Profiles.Single(), importedProfile),
            "The committed tree retained mutable import objects.");
        Equal("Original", originalFolder.Name);
    }

    private static void PreservesMatchingLiveObjects()
    {
        var liveFolder = new ConnectionFolder
        {
            Name = "Original",
            IsExpanded = false,
        };
        var liveProfile = new ConnectionProfile
        {
            Name = "Original server",
            Host = "original.example.test",
            FolderId = liveFolder.Id,
        };
        var target = new WorkspaceDocument
        {
            Folders = [liveFolder],
            Profiles = [liveProfile],
        };
        var replacementFolder = new ConnectionFolder
        {
            Id = liveFolder.Id,
            Name = "Imported",
            IsExpanded = true,
        };
        var replacementProfile = new ConnectionProfile
        {
            Id = liveProfile.Id,
            Name = "Imported server",
            Host = "imported.example.test",
            FolderId = replacementFolder.Id,
        };
        var replacement = new WorkspaceDocument
        {
            Folders = [replacementFolder],
            Profiles = [replacementProfile],
        };

        new WorkspaceTreeCommitService(new RecordingWorkspaceStore())
            .CommitAsync(target, replacement)
            .GetAwaiter()
            .GetResult();

        True(
            ReferenceEquals(target.Folders.Single(), liveFolder) &&
            ReferenceEquals(target.Profiles.Single(), liveProfile),
            "A matching replacement ID detached a live tree object.");
        True(
            !ReferenceEquals(target.Folders.Single(), replacementFolder) &&
            !ReferenceEquals(target.Profiles.Single(), replacementProfile),
            "A matching replacement retained a mutable preview object.");
        Equal("Imported", liveFolder.Name);
        True(liveFolder.IsExpanded, "The matching folder was not refreshed.");
        Equal("Imported server", liveProfile.Name);
        Equal("imported.example.test", liveProfile.Host);
    }

    private static void RollsBackPreparedFields()
    {
        var originalFolders = new List<ConnectionFolder>
        {
            new() { Name = "Original" },
        };
        var originalProfiles = new List<ConnectionProfile>
        {
            new()
            {
                Name = "Original server",
                Host = "original.example.test",
            },
        };
        var originalPreferences = new ShellPreferences
        {
            ShowSidebar = false,
        };
        var target = new WorkspaceDocument
        {
            Folders = originalFolders,
            Profiles = originalProfiles,
            ShellPreferences = originalPreferences,
        };
        var replacement = new WorkspaceDocument
        {
            Folders = [new ConnectionFolder { Name = "Replacement" }],
        };
        var store = new RecordingWorkspaceStore(
            new IOException("Injected save failure."));

        True(Throws<IOException>(() =>
            new WorkspaceTreeCommitService(store)
                .CommitAsync(
                    target,
                    replacement,
                    new ShellPreferences
                    {
                        ShowSidebar = true,
                    })
                .GetAwaiter()
                .GetResult()),
            "A failed replacement commit did not surface its save error.");

        True(
            ReferenceEquals(target.Folders, originalFolders) &&
            ReferenceEquals(target.Profiles, originalProfiles) &&
            ReferenceEquals(target.ShellPreferences, originalPreferences),
            "A failed tree commit did not restore the exact prior workspace fields.");
        True(store.SaveCount == 1, "The failing store was not called once.");
    }

    private static void RestoresMatchingLiveObjectsAfterFailure()
    {
        var liveFolder = new ConnectionFolder
        {
            Name = "Original",
            IsExpanded = false,
        };
        var liveProfile = new ConnectionProfile
        {
            Name = "Original server",
            Host = "original.example.test",
            FolderId = liveFolder.Id,
        };
        var originalFolders = new List<ConnectionFolder> { liveFolder };
        var originalProfiles = new List<ConnectionProfile> { liveProfile };
        var originalPreferences = new ShellPreferences { ShowSidebar = false };
        var target = new WorkspaceDocument
        {
            Folders = originalFolders,
            Profiles = originalProfiles,
            ShellPreferences = originalPreferences,
        };
        var replacement = new WorkspaceDocument
        {
            Folders =
            [
                new ConnectionFolder
                {
                    Id = liveFolder.Id,
                    Name = "Replacement",
                    IsExpanded = true,
                },
            ],
            Profiles =
            [
                new ConnectionProfile
                {
                    Id = liveProfile.Id,
                    Name = "Replacement server",
                    Host = "replacement.example.test",
                    FolderId = liveFolder.Id,
                },
            ],
        };

        True(Throws<IOException>(() =>
            new WorkspaceTreeCommitService(
                    new RecordingWorkspaceStore(
                        new IOException("Injected save failure.")))
                .CommitAsync(
                    target,
                    replacement,
                    new ShellPreferences { ShowSidebar = true })
                .GetAwaiter()
                .GetResult()),
            "A failed matching-ID commit did not surface its save error.");

        True(
            ReferenceEquals(target.Folders, originalFolders) &&
            ReferenceEquals(target.Profiles, originalProfiles) &&
            ReferenceEquals(target.ShellPreferences, originalPreferences) &&
            ReferenceEquals(target.Folders.Single(), liveFolder) &&
            ReferenceEquals(target.Profiles.Single(), liveProfile),
            "A failed replacement did not restore exact live workspace objects.");
        Equal("Original", liveFolder.Name);
        True(!liveFolder.IsExpanded, "A failed replacement retained folder state.");
        Equal("Original server", liveProfile.Name);
        Equal("original.example.test", liveProfile.Host);
    }

    private static void RejectsAmbiguousIdentifiersBeforeMutation()
    {
        var originalFolder = new ConnectionFolder { Name = "Original" };
        var originalFolders = new List<ConnectionFolder> { originalFolder };
        var target = new WorkspaceDocument
        {
            Folders = originalFolders,
        };
        var ambiguousId = Guid.NewGuid();
        var replacement = new WorkspaceDocument
        {
            Folders =
            [
                new ConnectionFolder
                {
                    Id = ambiguousId,
                    Name = "Ambiguous folder",
                },
            ],
            Profiles =
            [
                new ConnectionProfile
                {
                    Id = ambiguousId,
                    Name = "Ambiguous profile",
                    Host = "ambiguous.example.test",
                },
            ],
        };
        var store = new RecordingWorkspaceStore();

        True(Throws<InvalidDataException>(() =>
            new WorkspaceTreeCommitService(store)
                .CommitAsync(target, replacement)
                .GetAwaiter()
                .GetResult()),
            "An ambiguous replacement was accepted.");
        True(
            ReferenceEquals(target.Folders, originalFolders) &&
            ReferenceEquals(target.Folders.Single(), originalFolder) &&
            originalFolder.Name == "Original",
            "An ambiguous replacement mutated the current tree.");
        True(store.SaveCount == 0, "An ambiguous replacement reached the store.");
    }

    private static void RejectsInvalidGraphBeforeMutation()
    {
        var originalFolder = new ConnectionFolder { Name = "Original" };
        var originalFolders = new List<ConnectionFolder> { originalFolder };
        var target = new WorkspaceDocument
        {
            Folders = originalFolders,
        };
        var replacement = new WorkspaceDocument
        {
            Folders =
            [
                new ConnectionFolder
                {
                    Name = "Dangling",
                    ParentId = Guid.NewGuid(),
                },
            ],
        };
        var store = new RecordingWorkspaceStore();

        True(Throws<InvalidDataException>(() =>
            new WorkspaceTreeCommitService(store)
                .CommitAsync(target, replacement)
                .GetAwaiter()
                .GetResult()),
            "A replacement with a dangling folder reference was accepted.");
        True(
            ReferenceEquals(target.Folders, originalFolders) &&
            ReferenceEquals(target.Folders.Single(), originalFolder),
            "An invalid replacement graph mutated the current tree.");
        True(store.SaveCount == 0, "An invalid replacement graph reached the store.");

        var cycleFirst = new ConnectionFolder { Name = "Cycle one" };
        var cycleSecond = new ConnectionFolder
        {
            Name = "Cycle two",
            ParentId = cycleFirst.Id,
        };
        cycleFirst.ParentId = cycleSecond.Id;
        replacement.Folders = [cycleFirst, cycleSecond];

        True(Throws<InvalidDataException>(() =>
            new WorkspaceTreeCommitService(store)
                .CommitAsync(target, replacement)
                .GetAwaiter()
                .GetResult()),
            "A cyclic replacement was accepted.");
        True(
            ReferenceEquals(target.Folders, originalFolders) &&
            ReferenceEquals(target.Folders.Single(), originalFolder),
            "A cyclic replacement graph mutated the current tree.");
        True(store.SaveCount == 0, "A cyclic replacement graph reached the store.");
    }

    private static void CancellationLeavesTargetUnchanged()
    {
        var originalFolders = new List<ConnectionFolder>
        {
            new() { Name = "Original" },
        };
        var target = new WorkspaceDocument
        {
            Folders = originalFolders,
        };
        var replacement = new WorkspaceDocument
        {
            Folders = [new ConnectionFolder { Name = "Replacement" }],
        };
        var store = new RecordingWorkspaceStore();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        True(Throws<OperationCanceledException>(() =>
            new WorkspaceTreeCommitService(store)
                .CommitAsync(
                    target,
                    replacement,
                    cancellationToken: cancellation.Token)
                .GetAwaiter()
                .GetResult()),
            "A pre-cancelled replacement commit was not cancelled.");
        True(
            ReferenceEquals(target.Folders, originalFolders),
            "A cancelled tree commit replaced the target tree.");
        True(store.SaveCount == 0, "A pre-cancelled tree commit reached the store.");
    }

    private static void AppendPreservesExistingIdentity()
    {
        var existingFolder = new ConnectionFolder { Name = "Existing" };
        var existingProfile = new ConnectionProfile
        {
            Name = "Existing server",
            Host = "existing.example.test",
            FolderId = existingFolder.Id,
        };
        var target = new WorkspaceDocument
        {
            Folders = [existingFolder],
            Profiles = [existingProfile],
        };
        var appendedFolder = new ConnectionFolder
        {
            Name = "Appended",
        };
        var appendedProfile = new ConnectionProfile
        {
            Name = "Appended server",
            Host = "appended.example.test",
            FolderId = appendedFolder.Id,
        };

        new WorkspaceTreeCommitService(new RecordingWorkspaceStore())
            .AppendAsync(
                target,
                [appendedFolder],
                [appendedProfile])
            .GetAwaiter()
            .GetResult();

        True(
            ReferenceEquals(target.Folders[0], existingFolder) &&
            ReferenceEquals(target.Profiles[0], existingProfile),
            "Appending a tree replaced existing mutable objects.");
        True(
            !ReferenceEquals(target.Folders[1], appendedFolder) &&
            !ReferenceEquals(target.Profiles[1], appendedProfile),
            "Appending a tree retained mutable source objects.");
        True(
            target.Folders[1].Id == appendedFolder.Id &&
            target.Profiles[1].Id == appendedProfile.Id,
            "Appending independent copies changed their identities.");
    }

    private static void AppendRejectsIdCollisionsBeforeMutation()
    {
        var existingFolder = new ConnectionFolder { Name = "Existing" };
        var existingFolders = new List<ConnectionFolder> { existingFolder };
        var target = new WorkspaceDocument
        {
            Folders = existingFolders,
        };
        var collidingProfile = new ConnectionProfile
        {
            Id = existingFolder.Id,
            Name = "Collision",
            Host = "collision.example.test",
        };
        var store = new RecordingWorkspaceStore();

        True(Throws<InvalidDataException>(() =>
            new WorkspaceTreeCommitService(store)
                .AppendAsync(target, [], [collidingProfile])
                .GetAwaiter()
                .GetResult()),
            "An append with a cross-kind ID collision was accepted.");
        True(
            ReferenceEquals(target.Folders, existingFolders) &&
            target.Profiles.Count == 0,
            "A colliding append mutated the current tree.");
        True(store.SaveCount == 0, "A colliding append reached the store.");
    }

    private static void AppendFailureRemovesOnlyCopies()
    {
        var existingFolder = new ConnectionFolder { Name = "Existing" };
        var existingProfile = new ConnectionProfile
        {
            Name = "Existing server",
            Host = "existing.example.test",
        };
        var preferences = new ShellPreferences { ShowToolbar = false };
        var target = new WorkspaceDocument
        {
            Folders = [existingFolder],
            Profiles = [existingProfile],
            ShellPreferences = preferences,
        };

        True(Throws<IOException>(() =>
            new WorkspaceTreeCommitService(
                    new RecordingWorkspaceStore(
                        new IOException("Injected append failure.")))
                .AppendAsync(
                    target,
                    [new ConnectionFolder { Name = "Must roll back" }],
                    [new ConnectionProfile
                    {
                        Name = "Must roll back",
                        Host = "rollback.example.test",
                    }],
                    new ShellPreferences { ShowToolbar = true })
                .GetAwaiter()
                .GetResult()),
            "A failed append did not surface its save error.");

        True(
            target.Folders.Count == 1 &&
            target.Profiles.Count == 1 &&
            ReferenceEquals(target.Folders[0], existingFolder) &&
            ReferenceEquals(target.Profiles[0], existingProfile) &&
            ReferenceEquals(target.ShellPreferences, preferences),
            "A failed append changed existing tree objects or shell preferences.");
    }

    private static void RemovalPreservesRemainingIdentity()
    {
        var keptFolder = new ConnectionFolder { Name = "Keep folder" };
        var removedFolder = new ConnectionFolder { Name = "Remove folder" };
        var keptProfile = new ConnectionProfile
        {
            Name = "Keep server",
            Host = "keep.example.test",
            FolderId = keptFolder.Id,
        };
        var removedProfile = new ConnectionProfile
        {
            Name = "Remove server",
            Host = "remove.example.test",
            FolderId = removedFolder.Id,
        };
        var target = new WorkspaceDocument
        {
            Folders = [keptFolder, removedFolder],
            Profiles = [keptProfile, removedProfile],
        };

        new WorkspaceTreeCommitService(new RecordingWorkspaceStore())
            .RemoveAsync(
                target,
                [removedFolder.Id],
                [removedProfile.Id])
            .GetAwaiter()
            .GetResult();

        True(
            target.Folders.Count == 1 &&
            target.Profiles.Count == 1 &&
            ReferenceEquals(target.Folders[0], keptFolder) &&
            ReferenceEquals(target.Profiles[0], keptProfile),
            "Tree removal replaced an object that should have remained.");
    }

    private static void RemovalFailureRestoresCollections()
    {
        var folder = new ConnectionFolder { Name = "Folder" };
        var profile = new ConnectionProfile
        {
            Name = "Server",
            Host = "server.example.test",
            FolderId = folder.Id,
        };
        var folders = new List<ConnectionFolder> { folder };
        var profiles = new List<ConnectionProfile> { profile };
        var preferences = new ShellPreferences { ShowStartPage = false };
        var target = new WorkspaceDocument
        {
            Folders = folders,
            Profiles = profiles,
            ShellPreferences = preferences,
        };

        True(Throws<IOException>(() =>
            new WorkspaceTreeCommitService(
                    new RecordingWorkspaceStore(
                        new IOException("Injected removal failure.")))
                .RemoveAsync(
                    target,
                    [folder.Id],
                    [profile.Id],
                    new ShellPreferences { ShowStartPage = true })
                .GetAwaiter()
                .GetResult()),
            "A failed removal did not surface its save error.");

        True(
            ReferenceEquals(target.Folders, folders) &&
            ReferenceEquals(target.Profiles, profiles) &&
            ReferenceEquals(target.ShellPreferences, preferences),
            "A failed removal did not restore exact workspace collections.");
    }

    private static void MovesPreserveObjectIdentity()
    {
        var parent = new ConnectionFolder { Name = "Parent" };
        var child = new ConnectionFolder { Name = "Child" };
        var profile = new ConnectionProfile
        {
            Name = "Server",
            Host = "server.example.test",
        };
        var target = new WorkspaceDocument
        {
            Folders = [parent, child],
            Profiles = [profile],
        };
        var service = new WorkspaceTreeCommitService(
            new RecordingWorkspaceStore());

        service.MoveFolderAsync(target, child.Id, parent.Id)
            .GetAwaiter()
            .GetResult();
        service.MoveProfileAsync(target, profile.Id, child.Id)
            .GetAwaiter()
            .GetResult();

        True(
            ReferenceEquals(target.Folders[1], child) &&
            ReferenceEquals(target.Profiles[0], profile) &&
            child.ParentId == parent.Id &&
            profile.FolderId == child.Id,
            "A persisted tree move replaced objects or changed its destination.");
    }

    private static void MoveFailureRestoresParents()
    {
        var originalParent = new ConnectionFolder { Name = "Original parent" };
        var destination = new ConnectionFolder { Name = "Destination" };
        var child = new ConnectionFolder
        {
            Name = "Child",
            ParentId = originalParent.Id,
        };
        var profile = new ConnectionProfile
        {
            Name = "Server",
            Host = "server.example.test",
            FolderId = originalParent.Id,
        };
        var preferences = new ShellPreferences { ShowSidebar = false };
        var target = new WorkspaceDocument
        {
            Folders = [originalParent, destination, child],
            Profiles = [profile],
            ShellPreferences = preferences,
        };
        var service = new WorkspaceTreeCommitService(
            new RecordingWorkspaceStore(
                new IOException("Injected move failure.")));

        True(Throws<IOException>(() =>
            service.MoveFolderAsync(
                    target,
                    child.Id,
                    destination.Id,
                    new ShellPreferences { ShowSidebar = true })
                .GetAwaiter()
                .GetResult()),
            "A failed folder move did not surface its save error.");
        True(Throws<IOException>(() =>
            service.MoveProfileAsync(
                    target,
                    profile.Id,
                    destination.Id,
                    new ShellPreferences { ShowSidebar = true })
                .GetAwaiter()
                .GetResult()),
            "A failed profile move did not surface its save error.");

        True(
            child.ParentId == originalParent.Id &&
            profile.FolderId == originalParent.Id &&
            ReferenceEquals(target.ShellPreferences, preferences),
            "A failed tree move did not restore its exact parents and preferences.");
    }

    private static void EditsPreserveObjectIdentity()
    {
        var folder = new ConnectionFolder { Name = "Old folder" };
        var profile = new ConnectionProfile
        {
            Name = "Old server",
            Host = "old.example.test",
            FolderId = folder.Id,
        };
        var target = new WorkspaceDocument
        {
            Folders = [folder],
            Profiles = [profile],
        };
        var replacement = profile.Copy();
        replacement.Name = "New server";
        replacement.Host = "new.example.test";
        var service = new WorkspaceTreeCommitService(
            new RecordingWorkspaceStore());

        service.UpdateProfileAsync(target, profile.Id, replacement)
            .GetAwaiter()
            .GetResult();
        service.RenameFolderAsync(target, folder.Id, "New folder")
            .GetAwaiter()
            .GetResult();

        True(
            ReferenceEquals(target.Folders[0], folder) &&
            ReferenceEquals(target.Profiles[0], profile) &&
            folder.Name == "New folder" &&
            profile.Name == "New server" &&
            profile.Host == "new.example.test",
            "A tree edit replaced a live object or lost configuration.");
    }

    private static void EditFailureRestoresValues()
    {
        var folder = new ConnectionFolder { Name = "Original folder" };
        var profile = new ConnectionProfile
        {
            Name = "Original server",
            Host = "original.example.test",
            FolderId = folder.Id,
        };
        var preferences = new ShellPreferences { ShowMainMenu = false };
        var target = new WorkspaceDocument
        {
            Folders = [folder],
            Profiles = [profile],
            ShellPreferences = preferences,
        };
        var replacement = profile.Copy();
        replacement.Name = "Must roll back";
        replacement.Host = "rollback.example.test";
        var service = new WorkspaceTreeCommitService(
            new RecordingWorkspaceStore(
                new IOException("Injected edit failure.")));

        True(Throws<IOException>(() =>
            service.UpdateProfileAsync(
                    target,
                    profile.Id,
                    replacement,
                    new ShellPreferences { ShowMainMenu = true })
                .GetAwaiter()
                .GetResult()),
            "A failed profile edit did not surface its save error.");
        True(Throws<IOException>(() =>
            service.RenameFolderAsync(
                    target,
                    folder.Id,
                    "Must roll back",
                    new ShellPreferences { ShowMainMenu = true })
                .GetAwaiter()
                .GetResult()),
            "A failed folder rename did not surface its save error.");

        True(
            profile.Name == "Original server" &&
            profile.Host == "original.example.test" &&
            folder.Name == "Original folder" &&
            ReferenceEquals(target.ShellPreferences, preferences),
            "A failed tree edit did not restore exact values and preferences.");
    }

    private static bool Throws<TException>(Action action)
        where TException : Exception
    {
        try
        {
            action();
            return false;
        }
        catch (TException)
        {
            return true;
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

    private static void True(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private sealed class RecordingWorkspaceStore(Exception? failure = null)
        : IWorkspaceStore
    {
        public string FilePath => "recording-workspace.json";

        public int SaveCount { get; private set; }

        public Task<WorkspaceDocument> LoadAsync(
            CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public Task SaveAsync(
            WorkspaceDocument document,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SaveCount++;
            return failure is null
                ? Task.CompletedTask
                : Task.FromException(failure);
        }
    }
}
