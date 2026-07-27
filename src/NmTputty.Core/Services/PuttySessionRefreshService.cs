using NmTputty.Core.Models;

namespace NmTputty.Core.Services;

public sealed record PuttySessionRefreshResult(
    int AddedProfiles,
    int RefreshedProfiles,
    int UnchangedProfiles,
    int SkippedImportedProfiles,
    bool FolderCreated);

public sealed class PuttySessionRefreshService
{
    public const string DefaultFolderName = "PuTTY sessions";
    public const string DefaultTerminalBackendId = "putty";

    public PuttySessionRefreshResult Refresh(
        IList<ConnectionFolder> folders,
        IList<ConnectionProfile> profiles,
        IEnumerable<ConnectionProfile> importedProfiles,
        string targetFolderName = DefaultFolderName)
    {
        ArgumentNullException.ThrowIfNull(folders);
        ArgumentNullException.ThrowIfNull(profiles);
        ArgumentNullException.ThrowIfNull(importedProfiles);
        targetFolderName = NormalizeTargetFolderName(targetFolderName);

        ValidateExistingIds(folders, profiles);
        var imported = importedProfiles.ToArray();
        if (imported.Any(profile => profile is null))
        {
            throw new ArgumentException(
                "The imported profile collection contains a null item.",
                nameof(importedProfiles));
        }

        var existingBySession = profiles
            .Where(profile =>
                !string.IsNullOrWhiteSpace(profile.PuttySessionName))
            .GroupBy(
                profile => CreateSessionKey(
                    profile,
                    profile.PuttySessionName.Trim()),
                SessionKeyComparer.Instance)
            .ToDictionary(
                group => group.Key,
                group => group.ToArray(),
                SessionKeyComparer.Instance);
        var importedSessionKeys = new HashSet<SessionKey>(
            SessionKeyComparer.Instance);
        var importCandidates =
            new List<(
                ConnectionProfile Profile,
                string SessionName,
                SessionKey Key)>();
        var skippedCount = 0;
        foreach (var importedProfile in imported)
        {
            var sessionName = importedProfile.PuttySessionName?.Trim();
            if (string.IsNullOrWhiteSpace(sessionName))
            {
                skippedCount++;
                continue;
            }

            var key = CreateSessionKey(importedProfile, sessionName);
            if (!importedSessionKeys.Add(key))
            {
                throw new ArgumentException(
                    $"Terminal session '{sessionName}' for backend " +
                    $"'{DisplayBackendId(key.BackendId)}' appears more than once.",
                    nameof(importedProfiles));
            }

            importCandidates.Add((importedProfile, sessionName, key));
        }

        var additions = new List<ConnectionProfile>();
        var refreshedCount = 0;
        var unchangedCount = 0;

        foreach (var (importedProfile, sessionName, key) in importCandidates)
        {
            if (existingBySession.TryGetValue(
                    key,
                    out var existingProfiles))
            {
                foreach (var existingProfile in existingProfiles)
                {
                    if (RefreshConnectionMetadata(
                            existingProfile,
                            importedProfile))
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
            addition.PuttySessionName = sessionName;
            additions.Add(addition);
        }

        if (additions.Count == 0)
        {
            return new PuttySessionRefreshResult(
                0,
                refreshedCount,
                unchangedCount,
                skippedCount,
                FolderCreated: false);
        }

        var targetFolder = folders.FirstOrDefault(folder =>
            folder.ParentId is null &&
            folder.Name.Equals(
                targetFolderName,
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
                Name = targetFolderName,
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

        return new PuttySessionRefreshResult(
            additions.Count,
            refreshedCount,
            unchangedCount,
            skippedCount,
            folderCreated);
    }

    private static SessionKey CreateSessionKey(
        ConnectionProfile profile,
        string sessionName) =>
        new(
            string.IsNullOrWhiteSpace(profile.TerminalBackendId)
                ? DefaultTerminalBackendId
                : profile.TerminalBackendId.Trim(),
            sessionName);

    private static string DisplayBackendId(string backendId) =>
        backendId;

    private static string NormalizeTargetFolderName(string targetFolderName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetFolderName);
        var normalized = targetFolderName.Trim();
        if (normalized.Length > JsonWorkspaceStore.MaximumNameCharacters ||
            normalized.Any(char.IsControl))
        {
            throw new ArgumentException(
                "The imported-session folder name is invalid.",
                nameof(targetFolderName));
        }

        return normalized;
    }

    private static bool RefreshConnectionMetadata(
        ConnectionProfile existing,
        ConnectionProfile imported)
    {
        if (existing.Host == imported.Host &&
            existing.Username == imported.Username &&
            existing.Protocol == imported.Protocol &&
            existing.Port == imported.Port)
        {
            return false;
        }

        existing.Host = imported.Host;
        existing.Username = imported.Username;
        existing.Protocol = imported.Protocol;
        existing.Port = imported.Port;
        return true;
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
                    "Existing folders and profiles require unique, non-empty IDs.");
            }
        }
    }

    private readonly record struct SessionKey(
        string BackendId,
        string SessionName);

    private sealed class SessionKeyComparer : IEqualityComparer<SessionKey>
    {
        public static SessionKeyComparer Instance { get; } = new();

        public bool Equals(SessionKey left, SessionKey right) =>
            StringComparer.OrdinalIgnoreCase.Equals(
                left.BackendId,
                right.BackendId) &&
            StringComparer.OrdinalIgnoreCase.Equals(
                left.SessionName,
                right.SessionName);

        public int GetHashCode(SessionKey value) =>
            HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(
                    value.BackendId),
                StringComparer.OrdinalIgnoreCase.GetHashCode(
                    value.SessionName));
    }
}
