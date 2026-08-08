using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using NmTputty.Core.Models;
using NmTputty.Core.Security;
using NmTputty.Core.Sessions;

namespace NmTputty.Core.Services;

public enum ServerTreeImportMode
{
    Replace,
    MergeKeepExisting,
    MergeReplaceExisting,
    MergeRemapImported,
}

public sealed record ServerTreeMergeSummary(
    int AddedFolders,
    int ReplacedFolders,
    int SkippedFolders,
    int RemovedFolders,
    int AddedProfiles,
    int ReplacedProfiles,
    int SkippedProfiles,
    int RemovedProfiles);

public sealed record ServerTreeMergeResult(
    WorkspaceDocument Workspace,
    ServerTreeMergeSummary Summary,
    IReadOnlyDictionary<Guid, Guid> RemappedFolderIds,
    IReadOnlyDictionary<Guid, Guid> RemappedProfileIds,
    IReadOnlyList<Guid> OrphanedOpenSessionIds,
    IReadOnlyList<Guid> MissingLegacyOpenProfileIds);

public sealed class ServerTreeMergeService
{
    private const int MaximumIdGenerationAttempts = 32;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        MaxDepth = ServerTreeTransferService.MaximumJsonDepth,
    };

    private readonly ServerTreeTransferService _transfer;
    private readonly Func<Guid> _newId;

    public ServerTreeMergeService(
        ServerTreeTransferService? transfer = null,
        Func<Guid>? newId = null)
    {
        _transfer = transfer ?? new ServerTreeTransferService();
        _newId = newId ?? Guid.NewGuid;
    }

    public ServerTreeMergeResult Merge(
        WorkspaceDocument current,
        WorkspaceDocument imported,
        ServerTreeImportMode mode)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(imported);
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode));
        }

        JsonWorkspaceStore.ValidateBounds(current);
        var importedManualOrder = ReadImportedManualOrder(imported);
        var validatedImport = _transfer.Import(
            _transfer.Export(imported, DateTimeOffset.UnixEpoch));
        var currentNode = SerializeWorkspace(current);
        var importNode = SerializeWorkspace(validatedImport);
        var currentFolders = CloneArray(currentNode["folders"]);
        var currentProfiles = CloneArray(currentNode["profiles"]);
        var importedFolders = CloneArray(importNode["folders"]);
        var importedProfiles = CloneArray(importNode["profiles"]);

        var currentFolderById = IndexNodes(currentFolders, "folder");
        var currentProfileById = IndexNodes(currentProfiles, "profile");
        var importedFolderById = IndexNodes(importedFolders, "folder");
        var importedProfileById = IndexNodes(importedProfiles, "profile");

        RejectCrossKindIds(currentFolderById, currentProfileById, "current");
        RejectCrossKindIds(importedFolderById, importedProfileById, "imported");
        ValidateImportedReferences(importedFolderById, importedProfileById);

        var remappedFolders = new Dictionary<Guid, Guid>();
        var remappedProfiles = new Dictionary<Guid, Guid>();
        JsonArray resultFolders;
        JsonArray resultProfiles;
        ServerTreeMergeSummary summary;

        switch (mode)
        {
            case ServerTreeImportMode.Replace:
                resultFolders = CloneArray(importedFolders);
                resultProfiles = CloneArray(importedProfiles);
                summary = BuildReplaceSummary(
                    currentFolderById,
                    currentProfileById,
                    importedFolderById,
                    importedProfileById);
                break;

            case ServerTreeImportMode.MergeKeepExisting:
                {
                    var folderMerge = MergeKeep(
                        currentFolders,
                        importedFolders,
                        currentFolderById,
                        currentProfileById,
                        "folder");
                    resultFolders = folderMerge.Result;
                    var profileMerge = MergeKeep(
                        currentProfiles,
                        importedProfiles,
                        currentProfileById,
                        currentFolderById,
                        "profile");
                    resultProfiles = profileMerge.Result;
                    summary = new ServerTreeMergeSummary(
                        folderMerge.Counts.Added,
                        ReplacedFolders: 0,
                        folderMerge.Counts.Skipped,
                        RemovedFolders: 0,
                        profileMerge.Counts.Added,
                        ReplacedProfiles: 0,
                        profileMerge.Counts.Skipped,
                        RemovedProfiles: 0);
                    break;
                }

            case ServerTreeImportMode.MergeReplaceExisting:
                {
                    var folderMerge = MergeReplace(
                        currentFolders,
                        importedFolders,
                        currentProfileById,
                        "folder");
                    resultFolders = folderMerge.Result;
                    var profileMerge = MergeReplace(
                        currentProfiles,
                        importedProfiles,
                        currentFolderById,
                        "profile");
                    resultProfiles = profileMerge.Result;
                    summary = new ServerTreeMergeSummary(
                        folderMerge.Counts.Added,
                        folderMerge.Counts.Replaced,
                        SkippedFolders: 0,
                        RemovedFolders: 0,
                        profileMerge.Counts.Added,
                        profileMerge.Counts.Replaced,
                        SkippedProfiles: 0,
                        RemovedProfiles: 0);
                    break;
                }

            case ServerTreeImportMode.MergeRemapImported:
                {
                    (resultFolders, resultProfiles) = MergeWithRemapping(
                        currentFolders,
                        currentProfiles,
                        importedFolders,
                        importedProfiles,
                        currentFolderById,
                        currentProfileById,
                        importedFolderById,
                        importedProfileById,
                        remappedFolders,
                        remappedProfiles);
                    summary = new ServerTreeMergeSummary(
                        AddedFolders: importedFolders.Count,
                        ReplacedFolders: 0,
                        SkippedFolders: 0,
                        RemovedFolders: 0,
                        AddedProfiles: importedProfiles.Count,
                        ReplacedProfiles: 0,
                        SkippedProfiles: 0,
                        RemovedProfiles: 0);
                    break;
                }

            default:
                throw new ArgumentOutOfRangeException(nameof(mode));
        }

        currentNode["folders"] = resultFolders;
        currentNode["profiles"] = resultProfiles;
        var merged = DeserializeWorkspace(currentNode);
        var finalProfileIds = IndexNodes(
                CloneArray(currentNode["profiles"]),
                "profile")
            .Keys
            .ToHashSet();
        ApplyImportedManualOrder(
            current,
            merged,
            importedManualOrder,
            mode,
            remappedFolders,
            remappedProfiles);
        merged.PendingCredentialDeletionProfileIds =
            CredentialCleanupQueuePolicy.Reconcile(
                    merged.PendingCredentialDeletionProfileIds,
                    finalProfileIds)
                .ToList();
        JsonWorkspaceStore.ValidateBounds(merged);
        var orphanedSessionIds = FindOrphanedOpenSessions(
            currentNode,
            finalProfileIds);
        var missingLegacyProfileIds = FindMissingLegacyProfiles(
            currentNode,
            finalProfileIds);

        return new ServerTreeMergeResult(
            merged,
            summary,
            new ReadOnlyDictionary<Guid, Guid>(remappedFolders),
            new ReadOnlyDictionary<Guid, Guid>(remappedProfiles),
            orphanedSessionIds,
            missingLegacyProfileIds);
    }

    private static IReadOnlyList<Guid> ReadImportedManualOrder(
        WorkspaceDocument imported)
    {
        var preferences = ShellPreferencesNormalizer.Normalize(
            imported.ShellPreferences);
        if (preferences.TreeSort != SessionTreeSortPreference.Manual ||
            preferences.ManualTreeItemOrder.Count == 0)
        {
            return [];
        }

        var validIds = imported.Folders
            .Select(folder => folder.Id)
            .Concat(imported.Profiles.Select(profile => profile.Id))
            .ToHashSet();
        var included = new HashSet<Guid>();
        return preferences.ManualTreeItemOrder
            .Where(id => validIds.Contains(id) && included.Add(id))
            .ToArray();
    }

    private static void ApplyImportedManualOrder(
        WorkspaceDocument current,
        WorkspaceDocument merged,
        IReadOnlyList<Guid> importedOrder,
        ServerTreeImportMode mode,
        IReadOnlyDictionary<Guid, Guid> remappedFolders,
        IReadOnlyDictionary<Guid, Guid> remappedProfiles)
    {
        if (importedOrder.Count == 0)
        {
            return;
        }

        var finalIds = merged.Folders
            .Select(folder => folder.Id)
            .Concat(merged.Profiles.Select(profile => profile.Id))
            .ToHashSet();
        var result = new List<Guid>(finalIds.Count);
        var included = new HashSet<Guid>();

        if (mode != ServerTreeImportMode.Replace)
        {
            foreach (var id in CaptureCurrentOrder(current))
            {
                if (finalIds.Contains(id) && included.Add(id))
                {
                    result.Add(id);
                }
            }
        }

        foreach (var sourceId in importedOrder)
        {
            var mappedId = remappedFolders.GetValueOrDefault(
                sourceId,
                remappedProfiles.GetValueOrDefault(sourceId, sourceId));
            if (finalIds.Contains(mappedId) && included.Add(mappedId))
            {
                result.Add(mappedId);
            }
        }

        foreach (var id in CaptureCurrentOrder(merged))
        {
            if (finalIds.Contains(id) && included.Add(id))
            {
                result.Add(id);
            }
        }

        merged.ShellPreferences = ShellPreferencesNormalizer.Normalize(
            merged.ShellPreferences with
            {
                TreeSort = SessionTreeSortPreference.Manual,
                SortFoldersFirst = false,
                ManualTreeItemOrder = result,
            });
    }

    private static IReadOnlyList<Guid> CaptureCurrentOrder(
        WorkspaceDocument workspace)
    {
        var manualOrder = workspace.ShellPreferences.ManualTreeItemOrder;
        var validIds = workspace.Folders
            .Select(folder => folder.Id)
            .Concat(workspace.Profiles.Select(profile => profile.Id))
            .ToHashSet();
        var result = new List<Guid>(validIds.Count);
        var included = new HashSet<Guid>();
        if (workspace.ShellPreferences.TreeSort ==
            SessionTreeSortPreference.Manual)
        {
            result.AddRange(manualOrder.Where(id =>
                validIds.Contains(id) && included.Add(id)));
        }

        var displayedOrder = new SessionTreeManualOrderOperations()
            .CaptureDisplayedOrder(
                workspace.Folders,
                workspace.Profiles,
                workspace.ShellPreferences.TreeSort,
                workspace.ShellPreferences.SortFoldersFirst);
        result.AddRange(displayedOrder.Where(included.Add));
        return result;
    }

    private static (
        JsonArray Result,
        (int Added, int Skipped) Counts)
        MergeKeep(
            JsonArray current,
            JsonArray imported,
            IReadOnlyDictionary<Guid, JsonObject> currentSameKind,
            IReadOnlyDictionary<Guid, JsonObject> currentOtherKind,
            string kind)
    {
        var result = CloneArray(current);
        var added = 0;
        var skipped = 0;

        foreach (var node in imported.Cast<JsonObject>())
        {
            var id = ReadRequiredGuid(node, "id", kind);
            if (currentOtherKind.ContainsKey(id))
            {
                throw CrossKindCollision(kind, id);
            }

            if (currentSameKind.ContainsKey(id))
            {
                skipped++;
                continue;
            }

            result.Add(node.DeepClone());
            added++;
        }

        return (result, (added, skipped));
    }

    private static (
        JsonArray Result,
        (int Added, int Replaced) Counts)
        MergeReplace(
            JsonArray current,
            JsonArray imported,
            IReadOnlyDictionary<Guid, JsonObject> currentOtherKind,
            string kind)
    {
        var replacementById = IndexNodes(imported, kind);
        var result = new JsonArray();
        var replaced = 0;

        foreach (var node in current.Cast<JsonObject>())
        {
            var id = ReadRequiredGuid(node, "id", kind);
            if (replacementById.TryGetValue(id, out var replacement))
            {
                result.Add(replacement.DeepClone());
                replacementById.Remove(id);
                replaced++;
            }
            else
            {
                result.Add(node.DeepClone());
            }
        }

        foreach (var entry in replacementById)
        {
            if (currentOtherKind.ContainsKey(entry.Key))
            {
                throw CrossKindCollision(kind, entry.Key);
            }

            result.Add(entry.Value.DeepClone());
        }

        return (result, (replacementById.Count, replaced));
    }

    private (
        JsonArray Folders,
        JsonArray Profiles)
        MergeWithRemapping(
            JsonArray currentFolders,
            JsonArray currentProfiles,
            JsonArray importedFolders,
            JsonArray importedProfiles,
            IReadOnlyDictionary<Guid, JsonObject> currentFolderById,
            IReadOnlyDictionary<Guid, JsonObject> currentProfileById,
            IReadOnlyDictionary<Guid, JsonObject> importedFolderById,
            IReadOnlyDictionary<Guid, JsonObject> importedProfileById,
            Dictionary<Guid, Guid> remappedFolders,
            Dictionary<Guid, Guid> remappedProfiles)
    {
        var usedIds = currentFolderById.Keys
            .Concat(currentProfileById.Keys)
            .Concat(importedFolderById.Keys)
            .Concat(importedProfileById.Keys)
            .ToHashSet();

        foreach (var id in importedFolderById.Keys)
        {
            if (currentFolderById.ContainsKey(id) ||
                currentProfileById.ContainsKey(id))
            {
                remappedFolders[id] = CreateUniqueId(usedIds);
            }
        }

        foreach (var id in importedProfileById.Keys)
        {
            if (currentProfileById.ContainsKey(id) ||
                currentFolderById.ContainsKey(id))
            {
                remappedProfiles[id] = CreateUniqueId(usedIds);
            }
        }

        var folders = CloneArray(currentFolders);
        foreach (var source in importedFolders.Cast<JsonObject>())
        {
            var node = (JsonObject)source.DeepClone();
            RemapNodeId(node, remappedFolders, "folder");
            RemapOptionalReference(
                node,
                ["parentFolderId", "parentId"],
                remappedFolders);
            folders.Add(node);
        }

        var profiles = CloneArray(currentProfiles);
        foreach (var source in importedProfiles.Cast<JsonObject>())
        {
            var node = (JsonObject)source.DeepClone();
            RemapNodeId(node, remappedProfiles, "profile");
            RemapOptionalReference(node, ["folderId"], remappedFolders);
            profiles.Add(node);
        }

        return (folders, profiles);
    }

    private Guid CreateUniqueId(ISet<Guid> usedIds)
    {
        for (var attempt = 0;
             attempt < MaximumIdGenerationAttempts;
             attempt++)
        {
            var candidate = _newId();
            if (candidate != Guid.Empty && usedIds.Add(candidate))
            {
                return candidate;
            }
        }

        throw new InvalidOperationException(
            $"A unique import ID could not be generated after " +
            $"{MaximumIdGenerationAttempts} attempts.");
    }

    private static ServerTreeMergeSummary BuildReplaceSummary(
        IReadOnlyDictionary<Guid, JsonObject> currentFolders,
        IReadOnlyDictionary<Guid, JsonObject> currentProfiles,
        IReadOnlyDictionary<Guid, JsonObject> importedFolders,
        IReadOnlyDictionary<Guid, JsonObject> importedProfiles)
    {
        var replacedFolders = importedFolders.Keys.Count(
            currentFolders.ContainsKey);
        var replacedProfiles = importedProfiles.Keys.Count(
            currentProfiles.ContainsKey);

        return new ServerTreeMergeSummary(
            AddedFolders: importedFolders.Count - replacedFolders,
            ReplacedFolders: replacedFolders,
            SkippedFolders: 0,
            RemovedFolders: currentFolders.Keys.Count(
                id => !importedFolders.ContainsKey(id)),
            AddedProfiles: importedProfiles.Count - replacedProfiles,
            ReplacedProfiles: replacedProfiles,
            SkippedProfiles: 0,
            RemovedProfiles: currentProfiles.Keys.Count(
                id => !importedProfiles.ContainsKey(id)));
    }

    private static void ValidateImportedReferences(
        IReadOnlyDictionary<Guid, JsonObject> folders,
        IReadOnlyDictionary<Guid, JsonObject> profiles)
    {
        var parentByFolder = new Dictionary<Guid, Guid?>();
        foreach (var entry in folders)
        {
            var parentId = ReadOptionalGuid(
                entry.Value,
                ["parentFolderId", "parentId"],
                "folder parent");
            if (parentId is Guid parent && !folders.ContainsKey(parent))
            {
                throw new InvalidDataException(
                    $"Imported folder '{entry.Key}' references missing " +
                    $"parent '{parent}'.");
            }

            parentByFolder[entry.Key] = parentId;
        }

        ValidateFolderCycles(parentByFolder);

        foreach (var entry in profiles)
        {
            var folderId = ReadOptionalGuid(
                entry.Value,
                ["folderId"],
                "profile folder");
            if (folderId is Guid folder && !folders.ContainsKey(folder))
            {
                throw new InvalidDataException(
                    $"Imported profile '{entry.Key}' references missing " +
                    $"folder '{folder}'.");
            }
        }
    }

    private static void ValidateFolderCycles(
        IReadOnlyDictionary<Guid, Guid?> parentByFolder)
    {
        foreach (var folderId in parentByFolder.Keys)
        {
            var path = new HashSet<Guid>();
            var current = folderId;

            while (parentByFolder[current] is Guid parent)
            {
                if (!path.Add(current))
                {
                    throw new InvalidDataException(
                        $"Imported folder cycle detected at '{current}'.");
                }

                current = parent;
            }
        }
    }

    private static IReadOnlyList<Guid> FindOrphanedOpenSessions(
        JsonObject workspace,
        IReadOnlySet<Guid> profileIds)
    {
        if (workspace["openSessions"] is not JsonArray sessions)
        {
            return [];
        }

        var orphaned = new List<Guid>();
        foreach (var node in sessions.OfType<JsonObject>())
        {
            var sessionId = TryReadGuid(node["id"]);
            var profileId = TryReadGuid(node["profileId"]);
            if (sessionId is Guid session &&
                profileId is Guid profile &&
                !profileIds.Contains(profile))
            {
                orphaned.Add(session);
            }
        }

        return orphaned.ToArray();
    }

    private static IReadOnlyList<Guid> FindMissingLegacyProfiles(
        JsonObject workspace,
        IReadOnlySet<Guid> profileIds)
    {
        if (workspace["openProfileIds"] is not JsonArray openProfiles)
        {
            return [];
        }

        var missing = new List<Guid>();
        var included = new HashSet<Guid>();
        foreach (var node in openProfiles)
        {
            var profileId = TryReadGuid(node);
            if (profileId is Guid profile &&
                !profileIds.Contains(profile) &&
                included.Add(profile))
            {
                missing.Add(profile);
            }
        }

        return missing.ToArray();
    }

    private static Dictionary<Guid, JsonObject> IndexNodes(
        JsonArray nodes,
        string kind)
    {
        var result = new Dictionary<Guid, JsonObject>();
        foreach (var node in nodes)
        {
            if (node is not JsonObject objectNode)
            {
                throw new InvalidDataException(
                    $"A {kind} entry must be an object.");
            }

            var id = ReadRequiredGuid(objectNode, "id", kind);
            if (!result.TryAdd(id, objectNode))
            {
                throw new InvalidDataException(
                    $"Duplicate {kind} ID '{id}'.");
            }
        }

        return result;
    }

    private static void RejectCrossKindIds(
        IReadOnlyDictionary<Guid, JsonObject> folders,
        IReadOnlyDictionary<Guid, JsonObject> profiles,
        string source)
    {
        var collision = folders.Keys.FirstOrDefault(profiles.ContainsKey);
        if (collision != Guid.Empty)
        {
            throw new InvalidDataException(
                $"The {source} tree uses ID '{collision}' for both a folder " +
                "and a profile.");
        }
    }

    private static InvalidDataException CrossKindCollision(
        string importedKind,
        Guid id)
    {
        return new InvalidDataException(
            $"Imported {importedKind} ID '{id}' collides with an existing " +
            "node of another kind.");
    }

    private static void RemapNodeId(
        JsonObject node,
        IReadOnlyDictionary<Guid, Guid> remapping,
        string kind)
    {
        var id = ReadRequiredGuid(node, "id", kind);
        if (remapping.TryGetValue(id, out var remapped))
        {
            node["id"] = remapped.ToString("D");
        }
    }

    private static void RemapOptionalReference(
        JsonObject node,
        IReadOnlyList<string> propertyNames,
        IReadOnlyDictionary<Guid, Guid> remapping)
    {
        foreach (var propertyName in propertyNames)
        {
            if (!node.ContainsKey(propertyName))
            {
                continue;
            }

            var id = TryReadGuid(node[propertyName]);
            if (id is Guid existing &&
                remapping.TryGetValue(existing, out var remapped))
            {
                node[propertyName] = remapped.ToString("D");
            }
        }
    }

    private static Guid ReadRequiredGuid(
        JsonObject node,
        string propertyName,
        string kind)
    {
        var id = TryReadGuid(node[propertyName]);
        if (id is not Guid value || value == Guid.Empty)
        {
            throw new InvalidDataException(
                $"A {kind} entry requires a non-empty '{propertyName}'.");
        }

        return value;
    }

    private static Guid? ReadOptionalGuid(
        JsonObject node,
        IReadOnlyList<string> propertyNames,
        string description)
    {
        Guid? result = null;
        foreach (var propertyName in propertyNames)
        {
            if (!node.ContainsKey(propertyName) ||
                node[propertyName] is null)
            {
                continue;
            }

            var value = TryReadGuid(node[propertyName]);
            if (value is null)
            {
                throw new InvalidDataException(
                    $"The {description} field '{propertyName}' is not a GUID.");
            }

            if (result is Guid existing && existing != value.Value)
            {
                throw new InvalidDataException(
                    $"Conflicting {description} fields were supplied.");
            }

            result = value;
        }

        return result;
    }

    private static Guid? TryReadGuid(JsonNode? node)
    {
        if (node is null)
        {
            return null;
        }

        try
        {
            var text = node.GetValue<string>();
            return Guid.TryParse(text, out var value)
                ? value
                : null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static JsonObject SerializeWorkspace(WorkspaceDocument workspace)
    {
        return JsonSerializer.SerializeToNode(workspace, SerializerOptions)
            as JsonObject
            ?? throw new InvalidDataException(
                "The workspace could not be serialized.");
    }

    private static WorkspaceDocument DeserializeWorkspace(JsonObject workspace)
    {
        try
        {
            return workspace.Deserialize<WorkspaceDocument>(SerializerOptions)
                ?? throw new InvalidDataException(
                    "The merged workspace could not be read.");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                "The merged workspace is invalid.",
                exception);
        }
    }

    private static JsonArray CloneArray(JsonNode? node)
    {
        if (node is null)
        {
            return new JsonArray();
        }

        if (node is not JsonArray array)
        {
            throw new InvalidDataException(
                "A workspace tree collection must be an array.");
        }

        return (JsonArray)array.DeepClone();
    }
}
