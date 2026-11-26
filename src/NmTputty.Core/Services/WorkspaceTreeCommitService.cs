using NmTputty.Core.Models;
using NmTputty.Core.Sessions;
using NmTputty.Core.Sources;

namespace NmTputty.Core.Services;

/// <summary>
/// Applies a replacement server tree and persists it as one reversible
/// workspace mutation. View code is responsible only for choosing the
/// replacement and presenting any error.
/// </summary>
public sealed class WorkspaceTreeCommitService
{
    private readonly IWorkspaceStore _store;
    private readonly WorkspaceTransactionGate _transactions;
    private readonly ConnectionTreeOperations _treeOperations = new();
    private readonly SessionTreeManualOrderOperations _manualOrder = new();
    private readonly ConnectionSourceRefreshService _connectionSourceRefresh =
        new();

    public WorkspaceTreeCommitService(
        IWorkspaceStore store,
        WorkspaceTransactionGate? transactions = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _transactions = transactions ?? new WorkspaceTransactionGate();
    }

    public async Task CommitAsync(
        WorkspaceDocument target,
        WorkspaceDocument replacement,
        ShellPreferences? preparedShellPreferences = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(replacement);
        using var transaction = await _transactions
            .EnterAsync(cancellationToken)
            .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        ValidateUniqueTreeIds(
            target.Folders,
            target.Profiles,
            "current workspace");
        ValidateTreeGraph(
            replacement.Folders,
            replacement.Profiles,
            "replacement tree");

        var existingFolders = target.Folders.ToDictionary(folder => folder.Id);
        var existingProfiles = target.Profiles.ToDictionary(profile => profile.Id);
        var replacementFolders = replacement.Folders.ToArray();
        var replacementProfiles = replacement.Profiles.ToArray();
        var reconciledFolders = replacementFolders
            .Select(folder => existingFolders.GetValueOrDefault(folder.Id)
                ?? CopyFolder(folder))
            .ToList();
        var reconciledProfiles = replacementProfiles
            .Select(profile => existingProfiles.GetValueOrDefault(profile.Id)
                ?? profile.Copy())
            .ToList();
        cancellationToken.ThrowIfCancellationRequested();

        var previousFolders = target.Folders;
        var previousProfiles = target.Profiles;
        var previousShellPreferences = target.ShellPreferences;
        var previousFolderConfigurations = previousFolders
            .Select(folder => (Folder: folder, Copy: CopyFolder(folder)))
            .ToArray();
        var previousProfileConfigurations = previousProfiles
            .Select(profile => (Profile: profile, Copy: profile.Copy()))
            .ToArray();

        try
        {
            foreach (var source in replacementFolders)
            {
                if (existingFolders.TryGetValue(source.Id, out var existing))
                {
                    CopyFolderConfiguration(source, existing);
                }
            }

            foreach (var source in replacementProfiles)
            {
                if (existingProfiles.TryGetValue(source.Id, out var existing))
                {
                    source.CopyConfigurationTo(existing);
                }
            }

            target.Folders = reconciledFolders;
            target.Profiles = reconciledProfiles;
            if (preparedShellPreferences is not null)
            {
                target.ShellPreferences = preparedShellPreferences;
            }

            JsonWorkspaceStore.ValidateBounds(target);
            await _store
                .SaveAsync(target, cancellationToken)
                .ConfigureAwait(false);
        }
        catch
        {
            foreach (var (folder, copy) in previousFolderConfigurations)
            {
                CopyFolderConfiguration(copy, folder);
            }

            foreach (var (profile, copy) in previousProfileConfigurations)
            {
                copy.CopyConfigurationTo(profile);
            }

            target.Folders = previousFolders;
            target.Profiles = previousProfiles;
            target.ShellPreferences = previousShellPreferences;
            throw;
        }
    }

    public async Task AppendAsync(
        WorkspaceDocument target,
        IEnumerable<ConnectionFolder> folders,
        IEnumerable<ConnectionProfile> profiles,
        ShellPreferences? preparedShellPreferences = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(folders);
        ArgumentNullException.ThrowIfNull(profiles);
        using var transaction = await _transactions
            .EnterAsync(cancellationToken)
            .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        var addedFolders = folders
            .Select(CopyFolder)
            .ToArray();
        var addedProfiles = profiles
            .Select(profile => profile.Copy())
            .ToArray();
        if (addedFolders.Length == 0 && addedProfiles.Length == 0)
        {
            throw new ArgumentException(
                "A tree append must contain at least one folder or profile.");
        }

        ValidateTreeGraph(
            target.Folders.Concat(addedFolders),
            target.Profiles.Concat(addedProfiles),
            "appended workspace");
        cancellationToken.ThrowIfCancellationRequested();
        var previousShellPreferences = target.ShellPreferences;
        target.Folders.AddRange(addedFolders);
        target.Profiles.AddRange(addedProfiles);

        try
        {
            if (preparedShellPreferences is not null)
            {
                target.ShellPreferences = preparedShellPreferences;
            }

            JsonWorkspaceStore.ValidateBounds(target);
            await _store
                .SaveAsync(target, cancellationToken)
                .ConfigureAwait(false);
        }
        catch
        {
            foreach (var folder in addedFolders)
            {
                target.Folders.Remove(folder);
            }

            foreach (var profile in addedProfiles)
            {
                target.Profiles.Remove(profile);
            }

            target.ShellPreferences = previousShellPreferences;
            throw;
        }
    }

    public async Task RemoveAsync(
        WorkspaceDocument target,
        IEnumerable<Guid> folderIds,
        IEnumerable<Guid> profileIds,
        ShellPreferences? preparedShellPreferences = null,
        IEnumerable<Guid>? pendingCredentialDeletionProfileIds = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(folderIds);
        ArgumentNullException.ThrowIfNull(profileIds);
        using var transaction = await _transactions
            .EnterAsync(cancellationToken)
            .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        var foldersToRemove = folderIds.ToHashSet();
        var profilesToRemove = profileIds.ToHashSet();
        var credentialsToDelete =
            pendingCredentialDeletionProfileIds?.ToHashSet() ?? [];
        if (credentialsToDelete.Any(profileId =>
                profileId == Guid.Empty ||
                !profilesToRemove.Contains(profileId)))
        {
            throw new ArgumentException(
                "Credential cleanup IDs must name profiles in this removal.",
                nameof(pendingCredentialDeletionProfileIds));
        }
        if (foldersToRemove.Count == 0 && profilesToRemove.Count == 0)
        {
            throw new ArgumentException(
                "A tree removal must contain at least one folder or profile ID.");
        }

        var remainingFolders = target.Folders
            .Where(folder => !foldersToRemove.Contains(folder.Id))
            .ToList();
        var remainingProfiles = target.Profiles
            .Where(profile => !profilesToRemove.Contains(profile.Id))
            .ToList();
        if (remainingFolders.Count == target.Folders.Count &&
            remainingProfiles.Count == target.Profiles.Count)
        {
            throw new InvalidOperationException(
                "The requested tree items do not exist.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        var previousFolders = target.Folders;
        var previousProfiles = target.Profiles;
        var previousShellPreferences = target.ShellPreferences;
        var previousPendingCredentialDeletions =
            target.PendingCredentialDeletionProfileIds;
        target.Folders = remainingFolders;
        target.Profiles = remainingProfiles;
        target.PendingCredentialDeletionProfileIds = target
            .PendingCredentialDeletionProfileIds
            .Concat(credentialsToDelete)
            .Distinct()
            .ToList();

        try
        {
            if (preparedShellPreferences is not null)
            {
                target.ShellPreferences = preparedShellPreferences;
            }

            JsonWorkspaceStore.ValidateBounds(target);
            await _store
                .SaveAsync(target, cancellationToken)
                .ConfigureAwait(false);
        }
        catch
        {
            target.Folders = previousFolders;
            target.Profiles = previousProfiles;
            target.ShellPreferences = previousShellPreferences;
            target.PendingCredentialDeletionProfileIds =
                previousPendingCredentialDeletions;
            throw;
        }
    }

    public async Task MoveFolderAsync(
        WorkspaceDocument target,
        Guid folderId,
        Guid? newParentId,
        ShellPreferences? preparedShellPreferences = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        using var transaction = await _transactions
            .EnterAsync(cancellationToken)
            .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        var folder = target.Folders.SingleOrDefault(item => item.Id == folderId)
            ?? throw new InvalidOperationException(
                "The folder does not exist.");
        var previousParentId = folder.ParentId;
        var previousShellPreferences = target.ShellPreferences;

        try
        {
            _treeOperations.MoveFolder(
                folderId,
                newParentId,
                target.Folders);
            if (preparedShellPreferences is not null)
            {
                target.ShellPreferences = preparedShellPreferences;
            }

            JsonWorkspaceStore.ValidateBounds(target);
            await _store
                .SaveAsync(target, cancellationToken)
                .ConfigureAwait(false);
        }
        catch
        {
            folder.ParentId = previousParentId;
            target.ShellPreferences = previousShellPreferences;
            throw;
        }
    }

    public async Task MoveProfileAsync(
        WorkspaceDocument target,
        Guid profileId,
        Guid? newFolderId,
        ShellPreferences? preparedShellPreferences = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        using var transaction = await _transactions
            .EnterAsync(cancellationToken)
            .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        var profile = target.Profiles.SingleOrDefault(
                item => item.Id == profileId)
            ?? throw new InvalidOperationException(
                "The profile does not exist.");
        var previousFolderId = profile.FolderId;
        var previousShellPreferences = target.ShellPreferences;

        try
        {
            _treeOperations.MoveProfile(
                profileId,
                newFolderId,
                target.Profiles,
                target.Folders);
            if (preparedShellPreferences is not null)
            {
                target.ShellPreferences = preparedShellPreferences;
            }

            JsonWorkspaceStore.ValidateBounds(target);
            await _store
                .SaveAsync(target, cancellationToken)
                .ConfigureAwait(false);
        }
        catch
        {
            profile.FolderId = previousFolderId;
            target.ShellPreferences = previousShellPreferences;
            throw;
        }
    }

    public async Task<IReadOnlyList<Guid>> DuplicateAsync(
        WorkspaceDocument target, IEnumerable<Guid> selectedIds, Guid? destinationFolderId,
        Guid? relativeItemId = null, bool insertAfter = true, bool keepParents = false,
        CancellationToken cancellationToken = default)
    {
        using var transaction = await _transactions.EnterAsync(cancellationToken).ConfigureAwait(false);
        var roots = TreeSelectionOperations.Roots(selectedIds, target.Folders, target.Profiles);
        if (roots.Count == 0) throw new InvalidOperationException("Select a server or folder to duplicate.");
        if (destinationFolderId is Guid destination && !target.Folders.Any(folder => folder.Id == destination))
            throw new InvalidOperationException("The destination folder no longer exists.");
        var previousFolders = target.Folders.ToArray();
        var previousProfiles = target.Profiles.ToArray();
        var previousPreferences = target.ShellPreferences;
        var addedIds = new List<Guid>();
        try
        {
            var order = _manualOrder.CaptureDisplayedOrder(target.Folders, target.Profiles, previousPreferences.TreeSort, previousPreferences.SortFoldersFirst);
            foreach (var id in roots)
            {
                Guid newId;
                Guid? parent;
                if (previousFolders.SingleOrDefault(folder => folder.Id == id) is { } sourceFolder)
                {
                    var copy = _treeOperations.DuplicateFolderTree(id, previousFolders, previousProfiles);
                    var root = copy.Folders.Single(folder => folder.ParentId == sourceFolder.ParentId);
                    parent = keepParents ? sourceFolder.ParentId : destinationFolderId;
                    root.ParentId = parent;
                    root.Name = Unique(sourceFolder.Name + " copy", target.Folders.Where(folder => folder.ParentId == parent).Select(folder => folder.Name));
                    foreach (var profile in copy.Profiles) { profile.ConnectionSourceId = null; profile.ConnectionSourceItemId = null; }
                    target.Folders.AddRange(copy.Folders);
                    target.Profiles.AddRange(copy.Profiles);
                    newId = root.Id;
                }
                else
                {
                    var source = previousProfiles.Single(profile => profile.Id == id);
                    var copy = source.Copy();
                    copy.Id = Guid.NewGuid();
                    parent = keepParents ? source.FolderId : destinationFolderId;
                    copy.FolderId = parent;
                    copy.Name = Unique(source.Name + " copy", target.Profiles.Select(profile => profile.Name));
                    copy.AutoLoginEnabled = false;
                    copy.ConnectionSourceId = null;
                    copy.ConnectionSourceItemId = null;
                    target.Profiles.Add(copy);
                    newId = copy.Id;
                }
                order = _manualOrder.MoveTreeItem(target.Folders, target.Profiles, order, newId, parent,
                    keepParents ? id : relativeItemId, keepParents || insertAfter);
                if (!keepParents && insertAfter) relativeItemId = newId;
                addedIds.Add(newId);
            }
            target.ShellPreferences = previousPreferences with { TreeSort = SessionTreeSortPreference.Manual, SortFoldersFirst = false, ManualTreeItemOrder = order };
            ValidateTreeGraph(target.Folders, target.Profiles, "duplicated workspace");
            JsonWorkspaceStore.ValidateBounds(target);
            await _store.SaveAsync(target, cancellationToken).ConfigureAwait(false);
            return addedIds;
        }
        catch
        {
            target.Folders.Clear(); target.Folders.AddRange(previousFolders);
            target.Profiles.Clear(); target.Profiles.AddRange(previousProfiles);
            target.ShellPreferences = previousPreferences;
            throw;
        }

        static string Unique(string basis, IEnumerable<string> names)
        {
            var used = names.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var name = basis;
            for (var suffix = 2; used.Contains(name); suffix++) name = $"{basis} {suffix}";
            return name;
        }
    }

    public async Task ReorderTreeItemAsync(
        WorkspaceDocument target,
        Guid itemId,
        Guid? destinationFolderId,
        Guid? relativeItemId,
        bool insertAfter,
        ShellPreferences? preparedShellPreferences = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        using var transaction = await _transactions
            .EnterAsync(cancellationToken)
            .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        var movedFolder = target.Folders.SingleOrDefault(folder =>
            folder.Id == itemId);
        var movedProfile = target.Profiles.SingleOrDefault(profile =>
            profile.Id == itemId);
        if ((movedFolder is null) == (movedProfile is null))
        {
            throw new InvalidOperationException(
                "The tree item does not exist or has an ambiguous ID.");
        }

        var previousFolders = target.Folders.ToArray();
        var previousProfiles = target.Profiles.ToArray();
        var previousParentId = movedFolder?.ParentId;
        var previousFolderId = movedProfile?.FolderId;
        var previousShellPreferences = target.ShellPreferences;
        try
        {
            var manualOrder = target.ShellPreferences.TreeSort ==
                    SessionTreeSortPreference.Manual &&
                target.ShellPreferences.ManualTreeItemOrder.Count > 0
                ? target.ShellPreferences.ManualTreeItemOrder
                : _manualOrder.CaptureDisplayedOrder(
                    target.Folders,
                    target.Profiles,
                    target.ShellPreferences.TreeSort,
                    target.ShellPreferences.SortFoldersFirst);
            manualOrder = _manualOrder.MoveTreeItem(
                target.Folders,
                target.Profiles,
                manualOrder,
                itemId,
                destinationFolderId,
                relativeItemId,
                insertAfter);

            var preferences = preparedShellPreferences ??
                target.ShellPreferences;
            target.ShellPreferences = ShellPreferencesNormalizer.Normalize(
                preferences with
                {
                    TreeSort = SessionTreeSortPreference.Manual,
                    SortFoldersFirst = false,
                    ManualTreeItemOrder = manualOrder,
                });
            JsonWorkspaceStore.ValidateBounds(target);
            await _store
                .SaveAsync(target, cancellationToken)
                .ConfigureAwait(false);
        }
        catch
        {
            target.Folders.Clear();
            target.Folders.AddRange(previousFolders);
            target.Profiles.Clear();
            target.Profiles.AddRange(previousProfiles);
            if (movedFolder is not null)
            {
                movedFolder.ParentId = previousParentId;
            }

            if (movedProfile is not null)
            {
                movedProfile.FolderId = previousFolderId;
            }

            target.ShellPreferences = previousShellPreferences;
            throw;
        }
    }

    public async Task UpdateProfileAsync(
        WorkspaceDocument target,
        Guid profileId,
        ConnectionProfile configuration,
        ShellPreferences? preparedShellPreferences = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(configuration);
        using var transaction = await _transactions
            .EnterAsync(cancellationToken)
            .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        var profile = target.Profiles.SingleOrDefault(
                item => item.Id == profileId)
            ?? throw new InvalidOperationException(
                "The profile does not exist.");
        var previousConfiguration = profile.Copy();
        var previousShellPreferences = target.ShellPreferences;

        try
        {
            configuration.CopyConfigurationTo(profile);
            if (preparedShellPreferences is not null)
            {
                target.ShellPreferences = preparedShellPreferences;
            }

            JsonWorkspaceStore.ValidateBounds(target);
            await _store
                .SaveAsync(target, cancellationToken)
                .ConfigureAwait(false);
        }
        catch
        {
            previousConfiguration.CopyConfigurationTo(profile);
            target.ShellPreferences = previousShellPreferences;
            throw;
        }
    }

    public async Task RenameFolderAsync(
        WorkspaceDocument target,
        Guid folderId,
        string name,
        ShellPreferences? preparedShellPreferences = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(name);
        using var transaction = await _transactions
            .EnterAsync(cancellationToken)
            .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        var folder = target.Folders.SingleOrDefault(item => item.Id == folderId)
            ?? throw new InvalidOperationException(
                "The folder does not exist.");
        var previousName = folder.Name;
        var previousShellPreferences = target.ShellPreferences;

        try
        {
            folder.Name = name;
            if (preparedShellPreferences is not null)
            {
                target.ShellPreferences = preparedShellPreferences;
            }

            JsonWorkspaceStore.ValidateBounds(target);
            await _store
                .SaveAsync(target, cancellationToken)
                .ConfigureAwait(false);
        }
        catch
        {
            folder.Name = previousName;
            target.ShellPreferences = previousShellPreferences;
            throw;
        }
    }

    /// <summary>
    /// Renames a folder and sets its colour tag in one saved transaction,
    /// restoring both on failure.
    /// </summary>
    public async Task UpdateFolderAsync(
        WorkspaceDocument target,
        Guid folderId,
        string name,
        FolderColorTag color,
        ShellPreferences? preparedShellPreferences = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(name);
        if (!Enum.IsDefined(color))
        {
            throw new ArgumentOutOfRangeException(nameof(color), color, null);
        }

        using var transaction = await _transactions
            .EnterAsync(cancellationToken)
            .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        var folder = target.Folders.SingleOrDefault(item => item.Id == folderId)
            ?? throw new InvalidOperationException(
                "The folder does not exist.");
        var previousName = folder.Name;
        var previousColor = folder.Color;
        var previousShellPreferences = target.ShellPreferences;

        try
        {
            folder.Name = name;
            folder.Color = color;
            if (preparedShellPreferences is not null)
            {
                target.ShellPreferences = preparedShellPreferences;
            }

            JsonWorkspaceStore.ValidateBounds(target);
            await _store
                .SaveAsync(target, cancellationToken)
                .ConfigureAwait(false);
        }
        catch
        {
            folder.Name = previousName;
            folder.Color = previousColor;
            target.ShellPreferences = previousShellPreferences;
            throw;
        }
    }

    public async Task<PuttySessionRefreshResult> RefreshPuttySessionsAsync(
        WorkspaceDocument target,
        IEnumerable<ConnectionProfile> importedProfiles,
        string targetFolderName =
            PuttySessionRefreshService.DefaultFolderName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(importedProfiles);
        var source = new ConnectionSourceDescriptor(
            BuiltInConnectionSourceIds.PuttyRegistry,
            "PuTTY",
            targetFolderName,
            ConnectionSourceItemIdComparison.OrdinalIgnoreCase);
        var sourceProfiles = importedProfiles.Select(profile =>
        {
            ArgumentNullException.ThrowIfNull(profile);
            var copy = profile.Copy();
            copy.ConnectionSourceId = source.Id;
            copy.ConnectionSourceItemId = copy.PuttySessionName;
            return copy;
        });
        var result = await RefreshConnectionSourceAsync(
                target,
                source,
                sourceProfiles,
                cancellationToken)
            .ConfigureAwait(false);
        return new PuttySessionRefreshResult(
            result.AddedProfiles,
            result.RefreshedProfiles,
            result.UnchangedProfiles,
            result.SkippedImportedProfiles,
            result.FolderCreated);
    }

    public async Task<ConnectionSourceRefreshResult>
        RefreshConnectionSourceAsync(
            WorkspaceDocument target,
            ConnectionSourceDescriptor source,
            IEnumerable<ConnectionProfile> importedProfiles,
            CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(importedProfiles);
        using var transaction = await _transactions
            .EnterAsync(cancellationToken)
            .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        var folderCollection = target.Folders;
        var profileCollection = target.Profiles;
        var previousFolders = folderCollection.ToArray();
        var previousProfiles = profileCollection.ToArray();
        var previousConfigurations = previousProfiles
            .Select(profile => (Profile: profile, Copy: profile.Copy()))
            .ToArray();
        var previousShellPreferences = target.ShellPreferences;

        try
        {
            var result = _connectionSourceRefresh.Refresh(
                folderCollection,
                profileCollection,
                source,
                importedProfiles);
            target.ShellPreferences = ShellPreferencesNormalizer.Normalize(
                target.ShellPreferences with
                {
                    ExpandedFolderIds = target.Folders
                        .Where(folder => folder.IsExpanded)
                        .Select(folder => folder.Id)
                        .ToArray(),
                });
            JsonWorkspaceStore.ValidateBounds(target);
            await _store
                .SaveAsync(target, cancellationToken)
                .ConfigureAwait(false);
            return result;
        }
        catch
        {
            foreach (var (profile, copy) in previousConfigurations)
            {
                copy.CopyConfigurationTo(profile);
            }

            folderCollection.Clear();
            folderCollection.AddRange(previousFolders);
            profileCollection.Clear();
            profileCollection.AddRange(previousProfiles);
            target.Folders = folderCollection;
            target.Profiles = profileCollection;
            target.ShellPreferences = previousShellPreferences;
            throw;
        }
    }

    private static ConnectionFolder CopyFolder(ConnectionFolder source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new ConnectionFolder
        {
            Id = source.Id,
            ParentId = source.ParentId,
            Name = source.Name,
            IsExpanded = source.IsExpanded,
            Color = source.Color,
        };
    }

    private static void CopyFolderConfiguration(
        ConnectionFolder source,
        ConnectionFolder target)
    {
        target.ParentId = source.ParentId;
        target.Name = source.Name;
        target.IsExpanded = source.IsExpanded;
        target.Color = source.Color;
    }

    private static void ValidateUniqueTreeIds(
        IEnumerable<ConnectionFolder> folders,
        IEnumerable<ConnectionProfile> profiles,
        string treeName)
    {
        var ids = new HashSet<Guid>();
        foreach (var folder in folders)
        {
            if (folder is null)
            {
                throw new InvalidDataException(
                    $"The {treeName} contains a null folder.");
            }

            ValidateUniqueTreeId(folder.Id, "folder", treeName, ids);
        }

        foreach (var profile in profiles)
        {
            if (profile is null)
            {
                throw new InvalidDataException(
                    $"The {treeName} contains a null profile.");
            }

            ValidateUniqueTreeId(profile.Id, "profile", treeName, ids);
        }
    }

    private static void ValidateTreeGraph(
        IEnumerable<ConnectionFolder> folders,
        IEnumerable<ConnectionProfile> profiles,
        string treeName)
    {
        var folderArray = folders.ToArray();
        var profileArray = profiles.ToArray();
        ValidateUniqueTreeIds(folderArray, profileArray, treeName);

        var foldersById = folderArray.ToDictionary(folder => folder.Id);
        foreach (var folder in folderArray)
        {
            if (folder.ParentId is Guid parentId &&
                !foldersById.ContainsKey(parentId))
            {
                throw new InvalidDataException(
                    $"The {treeName} folder '{folder.Id}' references missing " +
                    $"parent '{parentId}'.");
            }
        }

        var visitState = new Dictionary<Guid, byte>();
        foreach (var folder in folderArray)
        {
            var chain = new List<Guid>();
            var current = folder;
            while (true)
            {
                if (visitState.TryGetValue(current.Id, out var state))
                {
                    if (state == 1)
                    {
                        throw new InvalidDataException(
                            $"The {treeName} contains a folder cycle at " +
                            $"'{current.Id}'.");
                    }

                    break;
                }

                visitState[current.Id] = 1;
                chain.Add(current.Id);
                if (current.ParentId is not Guid parentId)
                {
                    break;
                }

                current = foldersById[parentId];
            }

            foreach (var id in chain)
            {
                visitState[id] = 2;
            }
        }

        foreach (var profile in profileArray)
        {
            if (profile.FolderId is Guid folderId &&
                !foldersById.ContainsKey(folderId))
            {
                throw new InvalidDataException(
                    $"The {treeName} profile '{profile.Id}' references " +
                    $"missing folder '{folderId}'.");
            }
        }
    }

    private static void ValidateUniqueTreeId(
        Guid id,
        string itemKind,
        string treeName,
        ISet<Guid> ids)
    {
        if (id == Guid.Empty)
        {
            throw new InvalidDataException(
                $"The {treeName} contains a {itemKind} with an empty ID.");
        }

        if (!ids.Add(id))
        {
            throw new InvalidDataException(
                $"The {treeName} contains duplicate or cross-kind ID '{id}'.");
        }
    }
}
