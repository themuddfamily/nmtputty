using NmTputty.Core.Models;

namespace NmTputty.Core.Services;

/// <summary>
/// Chooses names for new saved servers and folders that do not collide
/// (case-insensitively) with existing siblings, by appending " 2", " 3", ...
/// </summary>
public static class WorkspaceNaming
{
    public static string UniqueProfileName(
        IEnumerable<ConnectionProfile> profiles,
        string candidate)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        return Unique(
            profiles.Select(profile => profile.Name),
            candidate);
    }

    public static string UniqueFolderName(
        IEnumerable<ConnectionFolder> folders,
        string candidate,
        Guid? parentId)
    {
        ArgumentNullException.ThrowIfNull(folders);
        return Unique(
            folders
                .Where(folder => folder.ParentId == parentId)
                .Select(folder => folder.Name),
            candidate);
    }

    private static string Unique(IEnumerable<string> names, string candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        var existing = names.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!existing.Contains(candidate))
        {
            return candidate;
        }

        for (var index = 2; ; index++)
        {
            var value = $"{candidate} {index}";
            if (!existing.Contains(value))
            {
                return value;
            }
        }
    }
}
