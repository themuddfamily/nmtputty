using NmTputty.Core.Models;

namespace NmTputty.Core.Services;

public static class TreeSelectionOperations
{
    public static IReadOnlyList<Guid> Roots(IEnumerable<Guid> selectedIds, IReadOnlyCollection<ConnectionFolder> folders, IReadOnlyCollection<ConnectionProfile> profiles)
    {
        var selected = selectedIds.ToHashSet();
        var parents = folders.ToDictionary(item => item.Id, item => item.ParentId);
        foreach (var profile in profiles) parents[profile.Id] = profile.FolderId;
        return selected.Where(id => parents.ContainsKey(id) && !HasSelectedAncestor(id)).ToArray();

        bool HasSelectedAncestor(Guid id)
        {
            var visited = new HashSet<Guid> { id };
            while (parents.TryGetValue(id, out var parent) && parent is Guid next && visited.Add(next))
            {
                if (selected.Contains(next)) return true;
                id = next;
            }
            return false;
        }
    }
}
