using NmTputty.Core.Models;
using NmTputty.Core.Sources;

namespace NmTputty.Core.Services;

public sealed record ConnectionSourceRefreshResult(
    int AddedProfiles,
    int RefreshedProfiles,
    int UnchangedProfiles,
    int SkippedImportedProfiles,
    bool FolderCreated);

public sealed class ConnectionSourceRefreshService
{
    public ConnectionSourceRefreshResult Refresh(
        IList<ConnectionFolder> folders,
        IList<ConnectionProfile> profiles,
        ConnectionSourceDescriptor source,
        IEnumerable<ConnectionProfile> importedProfiles)
    {
        ArgumentNullException.ThrowIfNull(folders);
        ArgumentNullException.ThrowIfNull(profiles);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(importedProfiles);
        ValidateExistingIds(folders, profiles);

        var imported = importedProfiles.ToArray();
        if (imported.Any(profile => profile is null))
        {
            throw new ArgumentException(
                "The imported profile collection contains a null item.",
                nameof(importedProfiles));
        }

        var existingByItem = profiles
            .Where(profile =>
                string.Equals(
                    profile.ConnectionSourceId,
                    source.Id,
                    StringComparison.Ordinal) &&
                !string.IsNullOrWhiteSpace(
                    profile.ConnectionSourceItemId))
            .GroupBy(
                profile => profile.ConnectionSourceItemId!.Trim(),
                source.ItemIdComparer)
            .ToDictionary(
                group => group.Key,
                group => group.ToArray(),
                source.ItemIdComparer);
        var importedItemIds = new HashSet<string>(source.ItemIdComparer);
        var importCandidates =
            new List<(ConnectionProfile Profile, string ItemId)>();
        var skippedCount = 0;
        foreach (var importedProfile in imported)
        {
            var itemId = importedProfile.ConnectionSourceItemId?.Trim();
            if (!string.Equals(
                    importedProfile.ConnectionSourceId,
                    source.Id,
                    StringComparison.Ordinal) ||
                string.IsNullOrWhiteSpace(itemId))
            {
                skippedCount++;
                continue;
            }

            if (!importedItemIds.Add(itemId))
            {
                throw new ArgumentException(
                    $"Connection-source item '{itemId}' appears more than once.",
                    nameof(importedProfiles));
            }

            importCandidates.Add((importedProfile, itemId));
        }

        var additions = new List<ConnectionProfile>();
        var refreshedCount = 0;
        var unchangedCount = 0;
        foreach (var (importedProfile, itemId) in importCandidates)
        {
            if (!existingByItem.TryGetValue(
                    itemId,
                    out var existingProfiles))
            {
                existingProfiles = FindLegacySavedSessionProfiles(
                    profiles,
                    importedProfile,
                    source);
            }

            if (existingProfiles.Length > 0)
            {
                foreach (var existingProfile in existingProfiles)
                {
                    if (RefreshConnectionMetadata(
                            existingProfile,
                            importedProfile,
                            source,
                            itemId))
                    {
                        refreshedCount++;
                    }
                    else
                    {
                        unchangedCount++;
                    }
                }

                continue;
            }

            var addition = importedProfile.Copy();
            addition.ConnectionSourceId = source.Id;
            addition.ConnectionSourceItemId = itemId;
            additions.Add(addition);
        }

        if (additions.Count == 0)
        {
            return new ConnectionSourceRefreshResult(
                0,
                refreshedCount,
                unchangedCount,
                skippedCount,
                FolderCreated: false);
        }

        var targetFolder = folders.FirstOrDefault(folder =>
            folder.ParentId is null &&
            folder.Name.Equals(
                source.TargetFolderName,
                StringComparison.OrdinalIgnoreCase));
        var folderCreated = targetFolder is null;
        var usedIds = folders
            .Select(folder => folder.Id)
            .Concat(profiles.Select(profile => profile.Id))
            .ToHashSet();
        if (targetFolder is null)
        {
            targetFolder = new ConnectionFolder
            {
                Name = source.TargetFolderName,
            };
            while (!usedIds.Add(targetFolder.Id))
            {
                targetFolder.Id = Guid.NewGuid();
            }

            folders.Add(targetFolder);
        }

        foreach (var addition in additions)
        {
            while (addition.Id == Guid.Empty || !usedIds.Add(addition.Id))
            {
                addition.Id = Guid.NewGuid();
            }

            addition.FolderId = targetFolder.Id;
            profiles.Add(addition);
        }

        return new ConnectionSourceRefreshResult(
            additions.Count,
            refreshedCount,
            unchangedCount,
            skippedCount,
            folderCreated);
    }

    private static ConnectionProfile[] FindLegacySavedSessionProfiles(
        IEnumerable<ConnectionProfile> profiles,
        ConnectionProfile imported,
        ConnectionSourceDescriptor source)
    {
        if (string.IsNullOrWhiteSpace(imported.PuttySessionName))
        {
            return [];
        }

        var importedBackendId = NormalizeBackendId(
            imported.TerminalBackendId);
        return profiles
            .Where(profile =>
                string.IsNullOrWhiteSpace(profile.ConnectionSourceId) &&
                string.IsNullOrWhiteSpace(
                    profile.ConnectionSourceItemId) &&
                !string.IsNullOrWhiteSpace(profile.PuttySessionName) &&
                source.ItemIdComparer.Equals(
                    profile.PuttySessionName.Trim(),
                    imported.PuttySessionName.Trim()) &&
                StringComparer.OrdinalIgnoreCase.Equals(
                    NormalizeBackendId(profile.TerminalBackendId),
                    importedBackendId))
            .ToArray();
    }

    private static bool RefreshConnectionMetadata(
        ConnectionProfile existing,
        ConnectionProfile imported,
        ConnectionSourceDescriptor source,
        string itemId)
    {
        var changed =
            !string.Equals(
                existing.ConnectionSourceId,
                source.Id,
                StringComparison.Ordinal) ||
            !source.ItemIdComparer.Equals(
                existing.ConnectionSourceItemId,
                itemId) ||
            !StringComparer.OrdinalIgnoreCase.Equals(
                existing.TerminalBackendId,
                imported.TerminalBackendId) ||
            existing.PuttySessionName != imported.PuttySessionName ||
            existing.Host != imported.Host ||
            existing.Username != imported.Username ||
            existing.Protocol != imported.Protocol ||
            existing.Port != imported.Port;

        existing.ConnectionSourceId = source.Id;
        existing.ConnectionSourceItemId = itemId;
        existing.TerminalBackendId = imported.TerminalBackendId;
        existing.PuttySessionName = imported.PuttySessionName;
        existing.Host = imported.Host;
        existing.Username = imported.Username;
        existing.Protocol = imported.Protocol;
        existing.Port = imported.Port;
        return changed;
    }

    private static string NormalizeBackendId(string? backendId)
    {
        return string.IsNullOrWhiteSpace(backendId)
            ? PuttySessionRefreshService.DefaultTerminalBackendId
            : backendId.Trim();
    }

    private static void ValidateExistingIds(
        IEnumerable<ConnectionFolder> folders,
        IEnumerable<ConnectionProfile> profiles)
    {
        var ids = new HashSet<Guid>();
        foreach (var id in folders
                     .Select(folder => folder.Id)
                     .Concat(profiles.Select(profile => profile.Id)))
        {
            if (id == Guid.Empty || !ids.Add(id))
            {
                throw new InvalidOperationException(
                    "Existing folders and profiles require unique, " +
                    "non-empty IDs.");
            }
        }
    }
}
