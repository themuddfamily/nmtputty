using NmTputty.Core.Models;

namespace NmTputty.Core.Services;

public sealed class ConnectionTreeOperations
{
    public IReadOnlyList<ConnectionTreeMoveDestination>
        GetFolderMoveDestinations(
            Guid folderId,
            IReadOnlyCollection<ConnectionFolder> folders)
    {
        ArgumentNullException.ThrowIfNull(folders);
        var source = folders.SingleOrDefault(folder => folder.Id == folderId)
            ?? throw new InvalidOperationException(
                "The folder does not exist.");
        var paths = BuildFolderPaths(folders);
        var invalidTargets = GetDescendantFolderIds(
            folderId,
            folders);

        var destinations = folders
            .Where(folder =>
                folder.Id != source.ParentId &&
                !invalidTargets.Contains(folder.Id))
            .Select(folder => new ConnectionTreeMoveDestination(
                folder.Id,
                paths[folder.Id]))
            .OrderBy(
                destination => destination.DisplayName,
                StringComparer.OrdinalIgnoreCase)
            .ThenBy(destination => destination.FolderId)
            .ToList();
        if (source.ParentId is not null)
        {
            destinations.Insert(
                0,
                new ConnectionTreeMoveDestination(
                    null,
                    "Top level"));
        }

        return destinations;
    }

    public IReadOnlyList<ConnectionTreeMoveDestination>
        GetProfileMoveDestinations(
            Guid profileId,
            IReadOnlyCollection<ConnectionProfile> profiles,
            IReadOnlyCollection<ConnectionFolder> folders)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        ArgumentNullException.ThrowIfNull(folders);
        var source = profiles.SingleOrDefault(profile => profile.Id == profileId)
            ?? throw new InvalidOperationException(
                "The profile does not exist.");
        var paths = BuildFolderPaths(folders);

        var destinations = folders
            .Where(folder => folder.Id != source.FolderId)
            .Select(folder => new ConnectionTreeMoveDestination(
                folder.Id,
                paths[folder.Id]))
            .OrderBy(
                destination => destination.DisplayName,
                StringComparer.OrdinalIgnoreCase)
            .ThenBy(destination => destination.FolderId)
            .ToList();
        if (source.FolderId is not null)
        {
            destinations.Insert(
                0,
                new ConnectionTreeMoveDestination(
                    null,
                    "Top level"));
        }

        return destinations;
    }

    public bool CanMoveFolder(
        Guid folderId,
        Guid? newParentId,
        IReadOnlyCollection<ConnectionFolder> folders)
    {
        ArgumentNullException.ThrowIfNull(folders);
        if (newParentId is null)
        {
            return folders.Any(folder => folder.Id == folderId);
        }

        if (folderId == newParentId ||
            folders.All(folder => folder.Id != folderId) ||
            folders.All(folder => folder.Id != newParentId))
        {
            return false;
        }

        var byId = folders.ToDictionary(folder => folder.Id);
        var seen = new HashSet<Guid>();
        var currentId = newParentId;
        while (currentId is Guid id)
        {
            if (!seen.Add(id) || id == folderId)
            {
                return false;
            }

            currentId = byId[id].ParentId;
        }

        return true;
    }

    public void MoveFolder(
        Guid folderId,
        Guid? newParentId,
        IList<ConnectionFolder> folders)
    {
        ArgumentNullException.ThrowIfNull(folders);
        if (!CanMoveFolder(folderId, newParentId, folders.ToArray()))
        {
            throw new InvalidOperationException(
                "A folder cannot be moved into itself, one of its descendants, or a missing folder.");
        }

        var folder = folders.Single(item => item.Id == folderId);
        folder.ParentId = newParentId;
    }

    public void MoveProfile(
        Guid profileId,
        Guid? newFolderId,
        IList<ConnectionProfile> profiles,
        IReadOnlyCollection<ConnectionFolder> folders)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        ArgumentNullException.ThrowIfNull(folders);
        if (newFolderId is Guid folderId && folders.All(folder => folder.Id != folderId))
        {
            throw new InvalidOperationException("The target folder does not exist.");
        }

        var profile = profiles.SingleOrDefault(item => item.Id == profileId)
            ?? throw new InvalidOperationException("The profile does not exist.");
        profile.FolderId = newFolderId;
    }

    public ConnectionTreeImport DuplicateFolderTree(
        Guid rootFolderId,
        IReadOnlyCollection<ConnectionFolder> folders,
        IReadOnlyCollection<ConnectionProfile> profiles)
    {
        ArgumentNullException.ThrowIfNull(folders);
        ArgumentNullException.ThrowIfNull(profiles);
        var root = folders.SingleOrDefault(folder => folder.Id == rootFolderId)
            ?? throw new InvalidOperationException("The folder does not exist.");

        var includedIds = new HashSet<Guid> { rootFolderId };
        var pending = new Queue<Guid>();
        pending.Enqueue(rootFolderId);
        while (pending.TryDequeue(out var parentId))
        {
            foreach (var child in folders.Where(folder => folder.ParentId == parentId))
            {
                if (includedIds.Add(child.Id))
                {
                    pending.Enqueue(child.Id);
                }
            }
        }

        var idMap = includedIds.ToDictionary(id => id, _ => Guid.NewGuid());
        var duplicatedFolders = folders
            .Where(folder => includedIds.Contains(folder.Id))
            .Select(folder => new ConnectionFolder
            {
                Id = idMap[folder.Id],
                ParentId = folder.Id == rootFolderId
                    ? root.ParentId
                    : idMap[folder.ParentId!.Value],
                Name = folder.Name,
                IsExpanded = folder.IsExpanded,
                Color = folder.Color,
            })
            .ToArray();
        var duplicatedProfiles = profiles
            .Where(profile => profile.FolderId is Guid id && includedIds.Contains(id))
            .Select(profile =>
            {
                var duplicate = profile.Copy();
                duplicate.Id = Guid.NewGuid();
                duplicate.FolderId = idMap[profile.FolderId!.Value];
                duplicate.AutoLoginEnabled = false;
                return duplicate;
            })
            .ToArray();

        return new ConnectionTreeImport(duplicatedFolders, duplicatedProfiles);
    }

    private static IReadOnlyDictionary<Guid, string> BuildFolderPaths(
        IReadOnlyCollection<ConnectionFolder> folders)
    {
        var byId = folders.ToDictionary(item => item.Id);
        var paths = new Dictionary<Guid, string>();
        foreach (var startingFolder in folders)
        {
            if (paths.ContainsKey(startingFolder.Id))
            {
                continue;
            }

            var chain = new List<ConnectionFolder>();
            var seen = new HashSet<Guid>();
            var current = startingFolder;
            while (!paths.ContainsKey(current.Id))
            {
                if (!seen.Add(current.Id))
                {
                    throw new InvalidOperationException(
                        "The folder hierarchy contains a cycle.");
                }

                chain.Add(current);
                if (current.ParentId is not Guid parentId)
                {
                    break;
                }

                current = byId.GetValueOrDefault(parentId)
                    ?? throw new InvalidOperationException(
                        "The folder hierarchy contains a missing parent.");
            }

            var prefix = paths.GetValueOrDefault(current.Id);
            for (var index = chain.Count - 1; index >= 0; index--)
            {
                var folder = chain[index];
                prefix = string.IsNullOrEmpty(prefix)
                    ? folder.Name
                    : $"{prefix} / {folder.Name}";
                paths[folder.Id] = prefix;
            }
        }

        return paths;
    }

    private static HashSet<Guid> GetDescendantFolderIds(
        Guid rootId,
        IReadOnlyCollection<ConnectionFolder> folders)
    {
        var childrenByParent = folders
            .Where(folder => folder.ParentId is not null)
            .ToLookup(folder => folder.ParentId!.Value);
        var result = new HashSet<Guid> { rootId };
        var pending = new Queue<Guid>();
        pending.Enqueue(rootId);
        while (pending.TryDequeue(out var parentId))
        {
            foreach (var child in childrenByParent[parentId])
            {
                if (result.Add(child.Id))
                {
                    pending.Enqueue(child.Id);
                }
            }
        }

        return result;
    }
}
