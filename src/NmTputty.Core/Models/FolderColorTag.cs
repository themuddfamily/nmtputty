namespace NmTputty.Core.Models;

/// <summary>
/// An optional colour tag on a server-tree folder (workspace schema 12).
/// Values name semantic tag tokens; views map them to theme brushes and
/// never store literal colours.
/// </summary>
public enum FolderColorTag
{
    None,
    Red,
    Orange,
    Yellow,
    Green,
    Blue,
    Purple,
}

public static class FolderColorTags
{
    /// <summary>Every selectable tag, starting with <see cref="FolderColorTag.None"/>.</summary>
    public static IReadOnlyList<FolderColorTag> All { get; } = Enum.GetValues<FolderColorTag>();

    /// <summary>Unknown numeric values read from disk become <see cref="FolderColorTag.None"/>.</summary>
    public static FolderColorTag Normalize(FolderColorTag tag) =>
        Enum.IsDefined(tag) ? tag : FolderColorTag.None;

    /// <summary>
    /// The tag a folder's contents inherit: the folder's own tag, or the
    /// nearest tagged ancestor's. Missing folders and parent cycles resolve
    /// to <see cref="FolderColorTag.None"/>.
    /// </summary>
    public static FolderColorTag Resolve(
        Guid? folderId,
        IReadOnlyDictionary<Guid, ConnectionFolder> foldersById)
    {
        ArgumentNullException.ThrowIfNull(foldersById);
        var seen = new HashSet<Guid>();
        var current = folderId;
        while (current is Guid id && seen.Add(id) && foldersById.TryGetValue(id, out var folder))
        {
            var tag = Normalize(folder.Color);
            if (tag != FolderColorTag.None)
            {
                return tag;
            }

            current = folder.ParentId;
        }

        return FolderColorTag.None;
    }

    public static FolderColorTag Resolve(
        Guid? folderId,
        IEnumerable<ConnectionFolder> folders)
    {
        ArgumentNullException.ThrowIfNull(folders);
        var byId = new Dictionary<Guid, ConnectionFolder>();
        foreach (var folder in folders)
        {
            byId.TryAdd(folder.Id, folder);
        }

        return Resolve(folderId, byId);
    }
}
