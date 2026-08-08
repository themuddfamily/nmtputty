using NmTputty.Core.Models;
using NmTputty.Core.Services;

namespace NmTputty.Core.Sessions;

public sealed class SessionTreeManualOrderOperations
{
    public IReadOnlyList<Guid> CaptureDisplayedOrder(
        IReadOnlyList<ConnectionFolder> folders,
        IReadOnlyList<ConnectionProfile> profiles,
        SessionTreeSortPreference preference,
        bool foldersFirst)
    {
        ArgumentNullException.ThrowIfNull(folders);
        ArgumentNullException.ThrowIfNull(profiles);

        var folderNodes = folders
            .Select((folder, order) => new ConnectionFolderNode(
                folder.Id,
                folder.ParentId,
                order,
                folder.Name));
        var profileOrderOffset = folders.Count;
        var profileNodes = profiles
            .Select((profile, order) => new ConnectionProfileNode(
                profile.Id,
                profile.FolderId,
                profileOrderOffset + order,
                profile.IncludeInBatch,
                profile.Name));
        var sorted = new SessionTreeSorter().Sort(
            folderNodes,
            profileNodes,
            preference,
            foldersFirst);
        var folderRanks = sorted.Folders.ToDictionary(
            folder => folder.Id,
            folder => folder.Order);
        var profileRanks = sorted.Profiles.ToDictionary(
            profile => profile.Id,
            profile => profile.Order);
        var foldersByParent = folders.ToLookup(folder => folder.ParentId);
        var profilesByFolder = profiles.ToLookup(profile => profile.FolderId);
        var result = new List<Guid>(folders.Count + profiles.Count);

        AppendChildren(null);
        return result;

        void AppendChildren(Guid? parentId)
        {
            var children = foldersByParent[parentId]
                .Select(folder => new OrderedTreeItem(
                    folder.Id,
                    folderRanks[folder.Id],
                    folder))
                .Concat(profilesByFolder[parentId].Select(profile =>
                    new OrderedTreeItem(
                        profile.Id,
                        profileRanks[profile.Id],
                        null)))
                .OrderBy(item => item.Rank)
                .ThenBy(item => item.Id)
                .ToArray();
            foreach (var child in children)
            {
                result.Add(child.Id);
                if (child.Folder is not null)
                {
                    AppendChildren(child.Folder.Id);
                }
            }
        }
    }

    public IReadOnlyList<Guid> MoveTreeItem(
        IList<ConnectionFolder> folders,
        IList<ConnectionProfile> profiles,
        IReadOnlyList<Guid> currentOrder,
        Guid itemId,
        Guid? destinationFolderId,
        Guid? relativeItemId,
        bool insertAfter)
    {
        ArgumentNullException.ThrowIfNull(folders);
        ArgumentNullException.ThrowIfNull(profiles);
        ArgumentNullException.ThrowIfNull(currentOrder);
        var folder = folders.SingleOrDefault(item => item.Id == itemId);
        var profile = profiles.SingleOrDefault(item => item.Id == itemId);
        if ((folder is null) == (profile is null))
        {
            throw new InvalidOperationException(
                "The tree item does not exist or has an ambiguous ID.");
        }

        ValidateDestinationFolder(destinationFolderId, folders);
        if (folder is not null &&
            !new ConnectionTreeOperations().CanMoveFolder(
                folder.Id,
                destinationFolderId,
                folders.ToArray()))
        {
            throw new InvalidOperationException(
                "A folder cannot be moved into itself, one of its " +
                "descendants, or a missing folder.");
        }

        var relativeParentId = relativeItemId is Guid relativeId
            ? ResolveParentId(relativeId, folders, profiles)
            : null;
        if (relativeItemId == itemId)
        {
            throw new InvalidOperationException(
                "A tree item cannot be ordered relative to itself.");
        }

        if (relativeItemId is not null &&
            relativeParentId != destinationFolderId)
        {
            throw new InvalidOperationException(
                "The relative item is not in the destination folder.");
        }

        if (folder is not null)
        {
            folder.ParentId = destinationFolderId;
        }
        else
        {
            profile!.FolderId = destinationFolderId;
        }

        var knownIds = folders
            .Select(item => item.Id)
            .Concat(profiles.Select(item => item.Id))
            .ToHashSet();
        var included = new HashSet<Guid>();
        var order = currentOrder
            .Where(id => knownIds.Contains(id) && included.Add(id))
            .ToList();
        var fallbackOrder = folders
            .Select(item => item.Id)
            .Concat(profiles.Select(item => item.Id));
        foreach (var missingId in fallbackOrder.Where(included.Add))
        {
            order.Add(missingId);
        }

        _ = order.Remove(itemId);
        if (relativeItemId is Guid targetId)
        {
            var targetIndex = order.IndexOf(targetId);
            if (targetIndex < 0)
            {
                throw new InvalidOperationException(
                    "The relative tree item is missing from manual order.");
            }

            order.Insert(targetIndex + (insertAfter ? 1 : 0), itemId);
            return order;
        }

        var lastSiblingIndex = -1;
        for (var index = 0; index < order.Count; index++)
        {
            if (ResolveParentId(order[index], folders, profiles) ==
                destinationFolderId)
            {
                lastSiblingIndex = index;
            }
        }

        order.Insert(lastSiblingIndex + 1, itemId);
        return order;
    }

    private static Guid? ResolveParentId(
        Guid itemId,
        IEnumerable<ConnectionFolder> folders,
        IEnumerable<ConnectionProfile> profiles)
    {
        var folder = folders.SingleOrDefault(item => item.Id == itemId);
        if (folder is not null)
        {
            return folder.ParentId;
        }

        var profile = profiles.SingleOrDefault(item => item.Id == itemId);
        if (profile is not null)
        {
            return profile.FolderId;
        }

        throw new InvalidOperationException(
            "A manual tree-order item does not exist.");
    }

    private static void ValidateDestinationFolder(
        Guid? destinationFolderId,
        IEnumerable<ConnectionFolder> folders)
    {
        if (destinationFolderId is Guid folderId &&
            folders.All(folder => folder.Id != folderId))
        {
            throw new InvalidOperationException(
                "The destination folder does not exist.");
        }
    }

    private sealed record OrderedTreeItem(
        Guid Id,
        int Rank,
        ConnectionFolder? Folder);
}
