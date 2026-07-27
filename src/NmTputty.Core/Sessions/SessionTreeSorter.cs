using NmTputty.Core.Models;

namespace NmTputty.Core.Sessions;

public enum SessionTreeSortMode
{
    Manual,
    NameAscending,
    NameDescending,
}

public sealed record SessionTreeSortResult(
    IReadOnlyList<ConnectionFolderNode> Folders,
    IReadOnlyList<ConnectionProfileNode> Profiles);

public sealed class SessionTreeSorter
{
    public SessionTreeSortResult Sort(
        IEnumerable<ConnectionFolderNode> folders,
        IEnumerable<ConnectionProfileNode> profiles,
        SessionTreeSortPreference preference,
        bool foldersFirst = false)
    {
        var mode = preference switch
        {
            SessionTreeSortPreference.Manual => SessionTreeSortMode.Manual,
            SessionTreeSortPreference.NameAscending =>
                SessionTreeSortMode.NameAscending,
            SessionTreeSortPreference.NameDescending =>
                SessionTreeSortMode.NameDescending,
            _ => throw new ArgumentOutOfRangeException(nameof(preference)),
        };

        return Sort(folders, profiles, mode, foldersFirst);
    }

    public SessionTreeSortResult Sort(
        IEnumerable<ConnectionFolderNode> folders,
        IEnumerable<ConnectionProfileNode> profiles,
        SessionTreeSortMode mode,
        bool foldersFirst = false)
    {
        ArgumentNullException.ThrowIfNull(folders);
        ArgumentNullException.ThrowIfNull(profiles);

        var folderArray = folders.ToArray();
        var profileArray = profiles.ToArray();

        Validate(folderArray, profileArray);

        var sortedFolders = new Dictionary<Guid, ConnectionFolderNode>();
        var sortedProfiles = new Dictionary<Guid, ConnectionProfileNode>();
        var parentIds = new Guid?[] { null }
            .Concat(folderArray.Select(folder => (Guid?)folder.Id));

        foreach (var parentId in parentIds)
        {
            var children = folderArray
                .Where(folder => folder.ParentFolderId == parentId)
                .Select(folder => new TreeChild(
                    folder.Id,
                    folder.Order,
                    NormalizeName(folder.Name),
                    folder,
                    null))
                .Concat(profileArray
                    .Where(profile => profile.FolderId == parentId)
                    .Select(profile => new TreeChild(
                        profile.Id,
                        profile.Order,
                        NormalizeName(profile.Name),
                        null,
                        profile)));

            var orderedChildren = OrderChildren(children, mode, foldersFirst)
                .ToArray();

            for (var order = 0; order < orderedChildren.Length; order++)
            {
                var child = orderedChildren[order];
                if (child.Folder is not null)
                {
                    sortedFolders.Add(
                        child.Id,
                        child.Folder with { Order = order });
                }
                else
                {
                    sortedProfiles.Add(
                        child.Id,
                        child.Profile! with { Order = order });
                }
            }
        }

        return new SessionTreeSortResult(
            folderArray.Select(folder => sortedFolders[folder.Id]).ToArray(),
            profileArray.Select(profile => sortedProfiles[profile.Id]).ToArray());
    }

    private static IOrderedEnumerable<TreeChild> OrderChildren(
        IEnumerable<TreeChild> children,
        SessionTreeSortMode mode,
        bool foldersFirst)
    {
        var ordered = foldersFirst
            ? children.OrderBy(child => child.Folder is null ? 1 : 0)
            : children.OrderBy(_ => 0);

        return mode switch
        {
            SessionTreeSortMode.Manual => ordered
                .ThenBy(child => child.Order)
                .ThenBy(child => child.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(child => child.Id),
            SessionTreeSortMode.NameAscending => ordered
                .ThenBy(child => child.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(child => child.Id),
            SessionTreeSortMode.NameDescending => ordered
                .ThenByDescending(
                    child => child.Name,
                    StringComparer.OrdinalIgnoreCase)
                .ThenBy(child => child.Id),
            _ => throw new ArgumentOutOfRangeException(nameof(mode)),
        };
    }

    private static void Validate(
        IReadOnlyList<ConnectionFolderNode> folders,
        IReadOnlyList<ConnectionProfileNode> profiles)
    {
        _ = new ConnectionBatchPlanner().Plan(
            folders,
            profiles,
            [],
            []);

        foreach (var folder in folders)
        {
            ValidateName(folder.Name, "folder", folder.Id);
        }

        foreach (var profile in profiles)
        {
            ValidateName(profile.Name, "profile", profile.Id);
        }
    }

    private static void ValidateName(string? name, string kind, Guid id)
    {
        if (name is null)
        {
            throw new InvalidOperationException(
                $"The {kind} '{id}' has a null name.");
        }

        if (name.Any(char.IsControl))
        {
            throw new InvalidOperationException(
                $"The {kind} '{id}' name contains control characters.");
        }
    }

    private static string NormalizeName(string name)
    {
        return string.IsNullOrWhiteSpace(name)
            ? string.Empty
            : name.Trim();
    }

    private sealed record TreeChild(
        Guid Id,
        int Order,
        string Name,
        ConnectionFolderNode? Folder,
        ConnectionProfileNode? Profile);
}
