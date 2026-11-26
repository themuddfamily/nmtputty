using System.Collections.ObjectModel;
using NmTputty.App.Services;
using NmTputty.Core.Models;
using NmTputty.Core.Services;
using NmTputty.Core.Sessions;

namespace NmTputty.App.ViewModels;

/// <summary>
/// The saved-server tree projection: filtered and sorted nodes, the focused
/// selection, the multi-item highlight set, checked (batch) servers, open
/// indicators and move rules. Dialogs, persistence and drag gestures stay in
/// the window, which orchestrates through this model.
/// </summary>
public sealed class ServerTreeViewModel
{
    private readonly WorkspaceDocument _document;
    private readonly ConnectionTreeOperations _treeOperations;
    private readonly HashSet<Guid> _highlightedIds = [];
    private readonly Dictionary<Guid, int> _orderById = [];
    private Guid? _highlightAnchorId;

    public ServerTreeViewModel(
        WorkspaceDocument document,
        ConnectionTreeOperations treeOperations)
    {
        _document = document ?? throw new ArgumentNullException(nameof(document));
        _treeOperations = treeOperations ??
            throw new ArgumentNullException(nameof(treeOperations));
    }

    /// <summary>Top-level nodes shown by the tree view.</summary>
    public ObservableCollection<TreeItemViewModel> Roots { get; } = [];

    /// <summary>The tree view's focused (selected) node.</summary>
    public TreeItemViewModel? SelectedItem { get; set; }

    /// <summary>True while <see cref="Rebuild"/> replaces the node projection.</summary>
    public bool IsRebuilding { get; set; }

    /// <summary>True while the window moves focus as part of a highlight gesture.</summary>
    public bool IsChangingHighlight { get; set; }

    /// <summary>True while check boxes are being synchronized from <see cref="BatchProfileIds"/>.</summary>
    public bool IsUpdatingBatchSelection { get; private set; }

    /// <summary>Saved servers checked for batch actions.</summary>
    public HashSet<Guid> BatchProfileIds { get; } = [];

    /// <summary>IDs of every highlighted node (the multi-item action set).</summary>
    public IReadOnlySet<Guid> HighlightedIds => _highlightedIds;

    /// <summary>Whether the selection had a valid move destination at the last refresh.</summary>
    public bool CanMoveSelection { get; private set; }

    /// <summary>Whether any servers were checked at the last batch refresh.</summary>
    public bool CanUpdateCheckedServers { get; private set; }

    public static Guid ItemId(TreeItemViewModel item) =>
        item.Folder?.Id ?? item.Profile!.Id;

    public static IEnumerable<TreeItemViewModel> Enumerate(
        IEnumerable<TreeItemViewModel> roots)
    {
        foreach (var node in roots)
        {
            yield return node;
            foreach (var descendant in Enumerate(node.Children))
            {
                yield return descendant;
            }
        }
    }

    /// <summary>Nodes currently visible, top to bottom, honouring expansion.</summary>
    public IEnumerable<TreeItemViewModel> VisibleNodes() => VisibleNodes(Roots);

    /// <summary>The highlighted items with descendants of highlighted folders removed.</summary>
    public IReadOnlyList<Guid> HighlightedRoots() => TreeSelectionOperations.Roots(
        _highlightedIds,
        _document.Folders,
        _document.Profiles);

    public bool IsHighlighted(TreeItemViewModel item) =>
        _highlightedIds.Contains(ItemId(item));

    public void SetHighlights(IEnumerable<Guid> ids)
    {
        var next = ids.ToArray();
        _highlightedIds.Clear();
        _highlightedIds.UnionWith(next);
        foreach (var node in Enumerate(Roots))
        {
            node.IsHighlighted = _highlightedIds.Contains(ItemId(node));
        }
    }

    /// <summary>
    /// Applies a click to the highlight set: plain click selects one item,
    /// Ctrl toggles, and Shift extends over the visible range from the anchor.
    /// </summary>
    public void Highlight(TreeItemViewModel item, bool control, bool shift)
    {
        var id = ItemId(item);
        if (shift && _highlightAnchorId is Guid anchor)
        {
            var visible = VisibleNodes().Select(ItemId).ToList();
            var start = visible.IndexOf(anchor);
            var end = visible.IndexOf(id);
            if (start >= 0 && end >= 0)
            {
                var range = visible.Skip(Math.Min(start, end)).Take(Math.Abs(end - start) + 1);
                SetHighlights(control ? _highlightedIds.Concat(range).ToArray() : range);
                return;
            }
        }

        if (!control)
        {
            SetHighlights([id]);
        }
        else
        {
            var next = _highlightedIds.ToHashSet();
            if (!next.Add(id))
            {
                next.Remove(id);
            }

            SetHighlights(next);
        }

        _highlightAnchorId = id;
    }

    /// <summary>
    /// Rebuilds the filtered, sorted projection and restores the selection.
    /// Returns the ID that should remain selected.
    /// </summary>
    public Guid? Rebuild(string? filter, Guid? selectedItemId)
    {
        selectedItemId ??= SelectedItem is { } current ? ItemId(current) : null;
        UpdateSortOrder();
        Roots.Clear();
        var foldersByParent = _document.Folders
            .Where(folder => folder.ParentId is not null && folder.ParentId != folder.Id)
            .GroupBy(folder => folder.ParentId!.Value)
            .ToDictionary(group => group.Key, group => group.ToArray());
        var profilesByFolder = _document.Profiles
            .Where(profile => profile.FolderId is not null)
            .GroupBy(profile => profile.FolderId!.Value)
            .ToDictionary(group => group.Key, group => group.ToArray());

        foreach (var folder in _document.Folders.Where(folder => folder.ParentId is null))
        {
            var node = BuildFolderNode(folder, foldersByParent, profilesByFolder, []);
            var filtered = TreeSearchFilter.Apply(node, filter);
            if (filtered is not null)
            {
                Roots.Add(filtered);
            }
        }

        foreach (var profile in _document.Profiles.Where(profile => profile.FolderId is null))
        {
            var node = new TreeItemViewModel(profile);
            var filtered = TreeSearchFilter.Apply(node, filter);
            if (filtered is not null)
            {
                Roots.Add(filtered);
            }
        }

        SortNodes(Roots);
        if (selectedItemId is Guid id)
        {
            var selected = Enumerate(Roots)
                .FirstOrDefault(node =>
                    (node.Folder?.Id ?? node.Profile?.Id) == id);
            if (selected is not null)
            {
                selected.IsSelected = true;
                SelectedItem = selected;
            }
        }

        return selectedItemId;
    }

    /// <summary>
    /// Keeps highlights that survived a rebuild, falling back to the
    /// selected item when none did.
    /// </summary>
    public void RestoreHighlights(Guid? selectedItemId)
    {
        _highlightedIds.IntersectWith(Enumerate(Roots).Select(ItemId));
        if (_highlightedIds.Count == 0 && selectedItemId is Guid selectedId)
        {
            _highlightedIds.Add(selectedId);
        }

        SetHighlights(_highlightedIds.ToArray());
    }

    /// <summary>Marks saved servers that currently have open session tabs.</summary>
    public void RefreshOpenIndicators(IEnumerable<TerminalSessionViewModel> sessions)
    {
        var openCounts = sessions
            .GroupBy(session => session.Profile.Id)
            .ToDictionary(group => group.Key, group => group.Count());
        foreach (var node in Enumerate(Roots))
        {
            if (node.Profile is ConnectionProfile profile)
            {
                node.OpenSessionCount = openCounts.GetValueOrDefault(profile.Id);
            }
        }
    }

    /// <summary>Checks or unchecks a server, or every server inside a folder.</summary>
    public void SetBatchSelection(TreeItemViewModel item, bool selected)
    {
        if (item.Profile is ConnectionProfile profile)
        {
            if (selected)
            {
                BatchProfileIds.Add(profile.Id);
            }
            else
            {
                BatchProfileIds.Remove(profile.Id);
            }
        }
        else if (item.Folder is ConnectionFolder folder)
        {
            var folderIds = GetDescendantFolderIds(folder.Id);
            foreach (var childProfile in _document.Profiles.Where(
                         profile => profile.FolderId is Guid id && folderIds.Contains(id)))
            {
                if (selected)
                {
                    BatchProfileIds.Add(childProfile.Id);
                }
                else
                {
                    BatchProfileIds.Remove(childProfile.Id);
                }
            }
        }
    }

    /// <summary>
    /// Drops checks for deleted servers and projects the checked set onto
    /// every node (folders become partially checked).
    /// </summary>
    public void RefreshBatchSelection()
    {
        BatchProfileIds.RemoveWhere(
            id => _document.Profiles.All(profile => profile.Id != id));
        IsUpdatingBatchSelection = true;
        try
        {
            foreach (var node in Enumerate(Roots))
            {
                if (node.Profile is ConnectionProfile profile)
                {
                    node.IsBatchSelected = BatchProfileIds.Contains(profile.Id);
                    continue;
                }

                if (node.Folder is ConnectionFolder folder)
                {
                    var folderIds = GetDescendantFolderIds(folder.Id);
                    var profileIds = _document.Profiles
                        .Where(profile => profile.FolderId is Guid id && folderIds.Contains(id))
                        .Select(profile => profile.Id)
                        .ToArray();
                    var selectedCount = profileIds.Count(BatchProfileIds.Contains);
                    node.IsBatchSelected = selectedCount == 0
                        ? false
                        : selectedCount == profileIds.Length
                            ? true
                            : null;
                }
            }
        }
        finally
        {
            IsUpdatingBatchSelection = false;
        }

        CanUpdateCheckedServers = BatchProfileIds.Count > 0;
    }

    /// <summary>Re-evaluates whether the selection has a valid move destination.</summary>
    public void RefreshSelectionActions()
    {
        var enabled = false;
        try
        {
            enabled = GetMoveDestinations(SelectedItem).Count > 0;
        }
        catch (InvalidOperationException)
        {
            // A repaired or externally replaced tree can briefly rebuild while
            // selection still references its previous projection.
        }

        CanMoveSelection = enabled;
    }

    public IReadOnlyList<ConnectionTreeMoveDestination> GetMoveDestinations(
        TreeItemViewModel? item)
    {
        if (item?.Folder is ConnectionFolder folder)
        {
            return _treeOperations.GetFolderMoveDestinations(
                folder.Id,
                _document.Folders);
        }

        if (item?.Profile is ConnectionProfile profile)
        {
            return _treeOperations.GetProfileMoveDestinations(
                profile.Id,
                _document.Profiles,
                _document.Folders);
        }

        return [];
    }

    /// <summary>Whether a move into a folder would change the item's parent.</summary>
    public bool CanMoveTo(TreeItemViewModel item, Guid? targetFolderId)
    {
        if (item.Folder is ConnectionFolder folder)
        {
            return folder.ParentId != targetFolderId &&
                   _treeOperations.CanMoveFolder(
                       folder.Id,
                       targetFolderId,
                       _document.Folders);
        }

        if (item.Profile is ConnectionProfile profile)
        {
            return profile.FolderId != targetFolderId &&
                   (targetFolderId is null ||
                    _document.Folders.Any(folder =>
                        folder.Id == targetFolderId));
        }

        return false;
    }

    /// <summary>Whether a manual reorder may place the item in a folder.</summary>
    public bool CanManuallyMoveTo(TreeItemViewModel item, Guid? destinationFolderId)
    {
        if (item.Folder is ConnectionFolder folder)
        {
            return _treeOperations.CanMoveFolder(
                folder.Id,
                destinationFolderId,
                _document.Folders);
        }

        if (item.Profile is not null)
        {
            return destinationFolderId is null ||
                _document.Folders.Any(folder =>
                    folder.Id == destinationFolderId);
        }

        return false;
    }

    public HashSet<Guid> GetDescendantFolderIds(Guid rootId)
    {
        var result = new HashSet<Guid> { rootId };
        var pending = new Queue<Guid>();
        pending.Enqueue(rootId);
        while (pending.TryDequeue(out var parentId))
        {
            foreach (var child in _document.Folders.Where(folder => folder.ParentId == parentId))
            {
                if (result.Add(child.Id))
                {
                    pending.Enqueue(child.Id);
                }
            }
        }

        return result;
    }

    public HashSet<Guid> GetFolderAndAncestorIds(Guid? folderId)
    {
        var result = new HashSet<Guid>();
        var byId = _document.Folders.ToDictionary(folder => folder.Id);
        var currentId = folderId;
        while (currentId is Guid id &&
               result.Add(id) &&
               byId.TryGetValue(id, out var folder))
        {
            currentId = folder.ParentId;
        }

        return result;
    }

    private static IEnumerable<TreeItemViewModel> VisibleNodes(IEnumerable<TreeItemViewModel> roots)
    {
        foreach (var node in roots)
        {
            yield return node;
            if (node.IsExpanded)
            {
                foreach (var child in VisibleNodes(node.Children))
                {
                    yield return child;
                }
            }
        }
    }

    private TreeItemViewModel BuildFolderNode(
        ConnectionFolder folder,
        IReadOnlyDictionary<Guid, ConnectionFolder[]> foldersByParent,
        IReadOnlyDictionary<Guid, ConnectionProfile[]> profilesByFolder,
        HashSet<Guid> ancestors)
    {
        var node = new TreeItemViewModel(folder);
        if (!ancestors.Add(folder.Id))
        {
            return node;
        }

        foreach (var child in foldersByParent.GetValueOrDefault(folder.Id, []))
        {
            node.Children.Add(BuildFolderNode(child, foldersByParent, profilesByFolder, new HashSet<Guid>(ancestors)));
        }

        foreach (var profile in profilesByFolder.GetValueOrDefault(folder.Id, []))
        {
            node.Children.Add(new TreeItemViewModel(profile));
        }

        SortNodes(node.Children);
        return node;
    }

    private void SortNodes(ObservableCollection<TreeItemViewModel> nodes)
    {
        var sorted = nodes
            .OrderBy(node => _orderById.GetValueOrDefault(
                node.Folder?.Id ?? node.Profile!.Id,
                int.MaxValue))
            .ThenBy(node => node.Folder?.Id ?? node.Profile!.Id)
            .ToArray();
        nodes.Clear();
        foreach (var node in sorted)
        {
            nodes.Add(node);
        }
    }

    private void UpdateSortOrder()
    {
        var manualOrderById = _document.ShellPreferences
            .ManualTreeItemOrder
            .Select((id, order) => (id, order))
            .GroupBy(entry => entry.id)
            .ToDictionary(group => group.Key, group => group.First().order);
        var usesManualOrder = _document.ShellPreferences.TreeSort ==
            SessionTreeSortPreference.Manual;
        var missingOrderOffset = manualOrderById.Count;
        var folderNodes = _document.Folders
            .Select((folder, order) => new ConnectionFolderNode(
                folder.Id,
                folder.ParentId,
                usesManualOrder
                    ? manualOrderById.GetValueOrDefault(
                        folder.Id,
                        missingOrderOffset + order)
                    : order,
                folder.Name));
        var profileOrderOffset = _document.Folders.Count;
        var profileNodes = _document.Profiles
            .Select((profile, order) => new ConnectionProfileNode(
                profile.Id,
                profile.FolderId,
                usesManualOrder
                    ? manualOrderById.GetValueOrDefault(
                        profile.Id,
                        missingOrderOffset + profileOrderOffset + order)
                    : profileOrderOffset + order,
                profile.IncludeInBatch,
                profile.Name));
        var sorted = new SessionTreeSorter().Sort(
            folderNodes,
            profileNodes,
            _document.ShellPreferences.TreeSort,
            _document.ShellPreferences.SortFoldersFirst);

        _orderById.Clear();
        foreach (var folder in sorted.Folders)
        {
            _orderById.Add(folder.Id, folder.Order);
        }

        foreach (var profile in sorted.Profiles)
        {
            _orderById.Add(profile.Id, profile.Order);
        }
    }
}
