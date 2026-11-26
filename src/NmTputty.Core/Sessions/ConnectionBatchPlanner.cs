namespace NmTputty.Core.Sessions;

public sealed record ConnectionFolderNode(
    Guid Id,
    Guid? ParentFolderId,
    int Order,
    string Name = "");

public sealed record ConnectionProfileNode(
    Guid Id,
    Guid? FolderId,
    int Order,
    bool Enabled = true,
    string Name = "");

public sealed record ConnectionBatchPlan(
    IReadOnlyList<Guid> ProfileIds,
    IReadOnlyList<Guid> SkippedDisabledProfileIds)
{
    public bool IsEmpty => ProfileIds.Count == 0;
}

public sealed class ConnectionBatchLimitExceededException(
    int requestedCount,
    int maximumCount)
    : InvalidOperationException(
        $"The connection batch contains {requestedCount} profiles; the limit is {maximumCount}.")
{
    public int RequestedCount { get; } = requestedCount;

    public int MaximumCount { get; } = maximumCount;
}

public sealed class ConnectionBatchPlanner
{
    public const int DefaultMaximumTargets = 64;
    public const int AbsoluteMaximumTargets = 256;
    public const int MaximumFolderDepth = 128;

    private readonly int _maximumTargets;

    public ConnectionBatchPlanner(int maximumTargets = DefaultMaximumTargets)
    {
        if (maximumTargets is < 1 or > AbsoluteMaximumTargets)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maximumTargets),
                $"Batch target limit must be between 1 and {AbsoluteMaximumTargets}.");
        }

        _maximumTargets = maximumTargets;
    }

    public ConnectionBatchPlan Plan(
        IEnumerable<ConnectionFolderNode> folders,
        IEnumerable<ConnectionProfileNode> profiles,
        IEnumerable<Guid> selectedProfileIds,
        IEnumerable<Guid> selectedFolderIds) => Plan(folders, profiles, selectedProfileIds, selectedFolderIds, false);

    public ConnectionBatchPlan Plan(
        IEnumerable<ConnectionFolderNode> folders,
        IEnumerable<ConnectionProfileNode> profiles,
        IEnumerable<Guid> selectedProfileIds,
        IEnumerable<Guid> selectedFolderIds,
        bool includeDisabledExplicitSelections)
    {
        ArgumentNullException.ThrowIfNull(folders);
        ArgumentNullException.ThrowIfNull(profiles);
        ArgumentNullException.ThrowIfNull(selectedProfileIds);
        ArgumentNullException.ThrowIfNull(selectedFolderIds);

        var folderById = ToUniqueDictionary(
            folders,
            folder => folder.Id,
            "folder");
        var profileById = ToUniqueDictionary(
            profiles,
            profile => profile.Id,
            "profile");
        var selectedProfiles = selectedProfileIds.ToHashSet();
        var selectedFolders = selectedFolderIds.ToHashSet();

        RejectEmptyIds(folderById.Keys, "folder");
        RejectEmptyIds(profileById.Keys, "profile");
        RejectEmptyIds(selectedProfiles, "selected profile");
        RejectEmptyIds(selectedFolders, "selected folder");

        var collidingId = folderById.Keys.FirstOrDefault(profileById.ContainsKey);
        if (collidingId != Guid.Empty)
        {
            throw new InvalidOperationException(
                $"ID '{collidingId}' is used by both a folder and a profile.");
        }

        RejectUnknownSelections(selectedProfiles, profileById, "profile");
        RejectUnknownSelections(selectedFolders, folderById, "folder");
        ValidateFolderGraph(folderById);

        foreach (var profile in profileById.Values)
        {
            if (profile.FolderId is Guid folderId && !folderById.ContainsKey(folderId))
            {
                throw new InvalidOperationException(
                    $"Profile '{profile.Id}' references missing folder '{folderId}'.");
            }
        }

        var rootFolders = folderById.Values
            .Where(folder => folder.ParentFolderId is null)
            .ToArray();
        var childFolders = folderById.Values
            .Where(folder => folder.ParentFolderId is not null)
            .GroupBy(folder => folder.ParentFolderId!.Value)
            .ToDictionary(
                group => group.Key,
                group => SortFolders(group).ToArray());
        var rootProfiles = profileById.Values
            .Where(profile => profile.FolderId is null)
            .ToArray();
        var childProfiles = profileById.Values
            .Where(profile => profile.FolderId is not null)
            .GroupBy(profile => profile.FolderId!.Value)
            .ToDictionary(
                group => group.Key,
                group => SortProfiles(group).ToArray());

        var included = new List<Guid>();
        var includedSet = new HashSet<Guid>();
        var skipped = new List<Guid>();
        var skippedSet = new HashSet<Guid>();

        VisitChildren(
            rootFolders,
            rootProfiles,
            ancestorFolderSelected: false,
            parentDepth: 0);

        if (included.Count > _maximumTargets)
        {
            throw new ConnectionBatchLimitExceededException(
                included.Count,
                _maximumTargets);
        }

        return new ConnectionBatchPlan(included, skipped);

        void VisitFolder(
            ConnectionFolderNode folder,
            bool ancestorFolderSelected,
            int depth)
        {
            if (depth > MaximumFolderDepth)
            {
                throw new InvalidOperationException(
                    $"Folder nesting exceeds the limit of {MaximumFolderDepth}.");
            }

            var folderSelected =
                ancestorFolderSelected ||
                selectedFolders.Contains(folder.Id);

            VisitChildren(
                childFolders.GetValueOrDefault(folder.Id) ?? [],
                childProfiles.GetValueOrDefault(folder.Id) ?? [],
                folderSelected,
                depth);
        }

        void VisitChildren(
            IReadOnlyList<ConnectionFolderNode> folderCandidates,
            IReadOnlyList<ConnectionProfileNode> profileCandidates,
            bool ancestorFolderSelected,
            int parentDepth)
        {
            var orderedChildren = folderCandidates
                .Select(folder => new OrderedChild(
                    folder.Order,
                    folder.Id,
                    folder,
                    null))
                .Concat(profileCandidates.Select(profile => new OrderedChild(
                    profile.Order,
                    profile.Id,
                    null,
                    profile)))
                .OrderBy(child => child.Order)
                .ThenBy(child => child.Id);

            foreach (var child in orderedChildren)
            {
                if (child.Folder is not null)
                {
                    VisitFolder(
                        child.Folder,
                        ancestorFolderSelected,
                        parentDepth + 1);
                    continue;
                }

                var profile = child.Profile!;
                if (!ancestorFolderSelected &&
                    !selectedProfiles.Contains(profile.Id))
                {
                    continue;
                }

                if (!profile.Enabled && !(includeDisabledExplicitSelections && selectedProfiles.Contains(profile.Id)))
                {
                    if (skippedSet.Add(profile.Id))
                    {
                        skipped.Add(profile.Id);
                    }

                    continue;
                }

                if (includedSet.Add(profile.Id))
                {
                    included.Add(profile.Id);
                }
            }
        }
    }

    private static Dictionary<Guid, TNode> ToUniqueDictionary<TNode>(
        IEnumerable<TNode> nodes,
        Func<TNode, Guid> idSelector,
        string kind)
        where TNode : class
    {
        var result = new Dictionary<Guid, TNode>();
        foreach (var node in nodes)
        {
            if (node is null)
            {
                throw new InvalidOperationException(
                    $"A null {kind} node was supplied.");
            }

            var id = idSelector(node);
            if (!result.TryAdd(id, node))
            {
                throw new InvalidOperationException(
                    $"Duplicate {kind} ID '{id}' was supplied.");
            }
        }

        return result;
    }

    private static void RejectEmptyIds(IEnumerable<Guid> ids, string kind)
    {
        if (ids.Any(id => id == Guid.Empty))
        {
            throw new InvalidOperationException(
                $"An empty {kind} ID was supplied.");
        }
    }

    private static void RejectUnknownSelections<TNode>(
        IEnumerable<Guid> selectedIds,
        IReadOnlyDictionary<Guid, TNode> knownNodes,
        string kind)
    {
        var unknownId = selectedIds.FirstOrDefault(id => !knownNodes.ContainsKey(id));
        if (unknownId != Guid.Empty)
        {
            throw new KeyNotFoundException(
                $"Selected {kind} '{unknownId}' does not exist.");
        }
    }

    private static void ValidateFolderGraph(
        IReadOnlyDictionary<Guid, ConnectionFolderNode> folderById)
    {
        var depthById = new Dictionary<Guid, int>();

        foreach (var folder in folderById.Values)
        {
            if (depthById.ContainsKey(folder.Id))
            {
                continue;
            }

            var path = new List<Guid>();
            var pathIds = new HashSet<Guid>();
            var current = folder;
            var resolvedParentDepth = 0;

            while (true)
            {
                if (depthById.TryGetValue(current.Id, out resolvedParentDepth))
                {
                    break;
                }

                if (!pathIds.Add(current.Id))
                {
                    throw new InvalidOperationException(
                        $"Folder cycle detected at '{current.Id}'.");
                }

                path.Add(current.Id);
                if (path.Count > MaximumFolderDepth)
                {
                    throw new InvalidOperationException(
                        $"Folder nesting exceeds the limit of {MaximumFolderDepth}.");
                }

                if (current.ParentFolderId is not Guid parentId)
                {
                    resolvedParentDepth = 0;
                    break;
                }

                if (!folderById.TryGetValue(parentId, out current))
                {
                    throw new InvalidOperationException(
                        $"Folder '{path[^1]}' references missing parent '{parentId}'.");
                }
            }

            var depth = resolvedParentDepth;
            for (var index = path.Count - 1; index >= 0; index--)
            {
                depth++;
                if (depth > MaximumFolderDepth)
                {
                    throw new InvalidOperationException(
                        $"Folder nesting exceeds the limit of {MaximumFolderDepth}.");
                }

                depthById[path[index]] = depth;
            }
        }
    }

    private static IOrderedEnumerable<ConnectionFolderNode> SortFolders(
        IEnumerable<ConnectionFolderNode> folders)
    {
        return folders
            .OrderBy(folder => folder.Order)
            .ThenBy(folder => folder.Id);
    }

    private static IOrderedEnumerable<ConnectionProfileNode> SortProfiles(
        IEnumerable<ConnectionProfileNode> profiles)
    {
        return profiles
            .OrderBy(profile => profile.Order)
            .ThenBy(profile => profile.Id);
    }

    private sealed record OrderedChild(
        int Order,
        Guid Id,
        ConnectionFolderNode? Folder,
        ConnectionProfileNode? Profile);

}
