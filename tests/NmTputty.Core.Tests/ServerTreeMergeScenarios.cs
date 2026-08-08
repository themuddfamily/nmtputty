using System.Collections;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using NmTputty.Core.Models;
using NmTputty.Core.Services;

namespace NmTputty.Core.Tests;

internal static class ServerTreeMergeScenarios
{
    private static readonly Guid ExistingProfile = Id(1);
    private static readonly Guid ImportedProfile = Id(2);
    private static readonly Guid ExistingFolder = Id(10);
    private static readonly Guid ImportedChildFolder = Id(11);
    private static readonly Guid RemappedFolder = Id(20);
    private static readonly Guid RemappedProfile = Id(21);
    private static readonly Guid OpenSessionId = Id(30);

    public static IReadOnlyList<(string Name, Action Test)> Cases { get; } =
    [
        ("Server tree replacement reports orphaned open sessions", ReplaceReportsOrphans),
        ("Server tree merge keeps existing collisions", MergeKeepsExisting),
        ("Server tree merge replaces matching IDs", MergeReplacesExisting),
        ("Server tree merge remaps imported collisions", MergeRemapsCollisions),
        ("Server tree replacement preserves imported manual order", ReplacePreservesImportedOrder),
        ("Server tree merge appends imported manual order", MergeAppendsImportedOrder),
        ("Server tree merge removes live IDs from credential cleanup", MergeReconcilesCredentialCleanup),
        ("Server tree merge rejects workspace bounds overflow", MergeRejectsWorkspaceBoundsOverflow),
    ];

    public static void RunAll()
    {
        foreach (var (_, test) in Cases)
        {
            test();
        }
    }

    private static void ReplacePreservesImportedOrder()
    {
        var current = new WorkspaceDocument();
        AddProfile(current, Id(90));
        var imported = new WorkspaceDocument();
        AddProfile(imported, ExistingProfile, name: "Alpha");
        AddProfile(imported, ImportedProfile, name: "Zulu");
        imported.ShellPreferences = new ShellPreferences
        {
            TreeSort = SessionTreeSortPreference.Manual,
            SortFoldersFirst = false,
            ManualTreeItemOrder = [ImportedProfile, ExistingProfile],
        };

        var result = new ServerTreeMergeService().Merge(
            current,
            imported,
            ServerTreeImportMode.Replace);

        Equal(
            SessionTreeSortPreference.Manual,
            result.Workspace.ShellPreferences.TreeSort);
        SequenceEqual(
            [ImportedProfile, ExistingProfile],
            result.Workspace.ShellPreferences.ManualTreeItemOrder);
    }

    private static void MergeAppendsImportedOrder()
    {
        var current = new WorkspaceDocument();
        AddProfile(current, ExistingProfile);
        var imported = new WorkspaceDocument();
        AddProfile(imported, ImportedProfile);
        AddProfile(imported, RemappedProfile);
        imported.ShellPreferences = new ShellPreferences
        {
            TreeSort = SessionTreeSortPreference.Manual,
            SortFoldersFirst = false,
            ManualTreeItemOrder = [RemappedProfile, ImportedProfile],
        };

        var result = new ServerTreeMergeService().Merge(
            current,
            imported,
            ServerTreeImportMode.MergeKeepExisting);

        SequenceEqual(
            [ExistingProfile, RemappedProfile, ImportedProfile],
            result.Workspace.ShellPreferences.ManualTreeItemOrder);
    }

    private static void MergeReconcilesCredentialCleanup()
    {
        var current = new WorkspaceDocument
        {
            PendingCredentialDeletionProfileIds = [ImportedProfile],
        };
        var imported = new WorkspaceDocument();
        AddProfile(imported, ImportedProfile);

        var result = new ServerTreeMergeService().Merge(
            current,
            imported,
            ServerTreeImportMode.MergeKeepExisting);

        Equal(0, result.Workspace.PendingCredentialDeletionProfileIds.Count);
    }

    private static void ReplaceReportsOrphans()
    {
        var current = new WorkspaceDocument();
        AddProfile(current, ExistingProfile);
        current.OpenProfileIds = [ExistingProfile];
        current.OpenSessions =
        [
            new OpenSessionState
            {
                Id = OpenSessionId,
                ProfileId = ExistingProfile,
                Title = "Open existing profile",
            },
        ];
        var imported = new WorkspaceDocument();
        AddProfile(imported, ImportedProfile);

        var result = new ServerTreeMergeService().Merge(
            current,
            imported,
            ServerTreeImportMode.Replace);

        SequenceEqual([ImportedProfile], ProfileIds(result.Workspace));
        SequenceEqual([OpenSessionId], result.OrphanedOpenSessionIds);
        SequenceEqual(
            [ExistingProfile],
            result.MissingLegacyOpenProfileIds);
        Equal(1, result.Summary.AddedProfiles);
        Equal(1, result.Summary.RemovedProfiles);
        SequenceEqual([ExistingProfile], ProfileIds(current));
    }

    private static void MergeKeepsExisting()
    {
        var current = new WorkspaceDocument();
        AddProfile(current, ExistingProfile);
        var imported = new WorkspaceDocument();
        AddProfile(imported, ExistingProfile);
        AddProfile(imported, ImportedProfile);

        var result = new ServerTreeMergeService().Merge(
            current,
            imported,
            ServerTreeImportMode.MergeKeepExisting);

        SequenceEqual(
            [ExistingProfile, ImportedProfile],
            ProfileIds(result.Workspace));
        Equal(1, result.Summary.AddedProfiles);
        Equal(1, result.Summary.SkippedProfiles);
        Equal(0, result.Summary.ReplacedProfiles);
    }

    private static void MergeReplacesExisting()
    {
        var current = new WorkspaceDocument();
        AddProfile(current, ExistingProfile, name: "Old name");
        var imported = new WorkspaceDocument();
        AddProfile(imported, ExistingProfile, name: "New name");
        AddProfile(imported, ImportedProfile);

        var result = new ServerTreeMergeService().Merge(
            current,
            imported,
            ServerTreeImportMode.MergeReplaceExisting);

        Equal(1, result.Summary.ReplacedProfiles);
        Equal(1, result.Summary.AddedProfiles);
        Equal(
            "New name",
            NodeName(result.Workspace, "profiles", ExistingProfile));
    }

    private static void MergeRemapsCollisions()
    {
        var current = new WorkspaceDocument();
        AddFolder(current, ExistingFolder);
        AddProfile(current, ExistingProfile, folderId: ExistingFolder);
        var imported = new WorkspaceDocument();
        AddFolder(imported, ExistingFolder);
        AddFolder(
            imported,
            ImportedChildFolder,
            parentFolderId: ExistingFolder);
        AddProfile(
            imported,
            ExistingProfile,
            folderId: ExistingFolder);
        var generated = new Queue<Guid>(
            [RemappedFolder, RemappedProfile]);
        var service = new ServerTreeMergeService(
            newId: generated.Dequeue);

        var result = service.Merge(
            current,
            imported,
            ServerTreeImportMode.MergeRemapImported);

        Equal(RemappedFolder, result.RemappedFolderIds[ExistingFolder]);
        Equal(RemappedProfile, result.RemappedProfileIds[ExistingProfile]);
        SequenceEqual(
            [ExistingFolder, RemappedFolder, ImportedChildFolder],
            FolderIds(result.Workspace));
        SequenceEqual(
            [ExistingProfile, RemappedProfile],
            ProfileIds(result.Workspace));
        Equal(
            RemappedFolder,
            ParentFolderId(result.Workspace, ImportedChildFolder));
        Equal(
            RemappedFolder,
            ProfileFolderId(result.Workspace, RemappedProfile));
    }

    private static void MergeRejectsWorkspaceBoundsOverflow()
    {
        var current = new WorkspaceDocument();
        for (var index = 0;
             index < JsonWorkspaceStore.MaximumProfiles;
             index++)
        {
            AddProfile(current, Id(10_000 + index));
        }

        var imported = new WorkspaceDocument();
        AddProfile(imported, Id(100_000));

        if (!Throws<InvalidDataException>(() =>
                new ServerTreeMergeService().Merge(
                    current,
                    imported,
                    ServerTreeImportMode.MergeRemapImported)))
        {
            throw new InvalidOperationException(
                "A merge result exceeding the workspace profile limit was accepted.");
        }

        Equal(JsonWorkspaceStore.MaximumProfiles, current.Profiles.Count);
        Equal(1, imported.Profiles.Count);
    }

    private static void AddFolder(
        WorkspaceDocument document,
        Guid id,
        string name = "Folder",
        Guid? parentFolderId = null)
    {
        var node = AddNode(document, "Folders");
        SetRequiredProperty(node, ["Id"], id);
        SetOptionalProperty(node, ["Name", "Title", "DisplayName"], name);
        SetOptionalProperty(
            node,
            ["ParentFolderId", "ParentId"],
            parentFolderId);
    }

    private static void AddProfile(
        WorkspaceDocument document,
        Guid id,
        string name = "Profile",
        Guid? folderId = null)
    {
        var node = AddNode(document, "Profiles");
        SetRequiredProperty(node, ["Id"], id);
        SetOptionalProperty(node, ["Name", "Title", "DisplayName"], name);
        SetOptionalProperty(node, ["FolderId"], folderId);
    }

    private static object AddNode(
        WorkspaceDocument document,
        string collectionName)
    {
        var property = typeof(WorkspaceDocument).GetProperty(collectionName) ??
            throw new InvalidOperationException(
                $"Workspace property '{collectionName}' was not found.");
        var collection = property.GetValue(document) as IList ??
            throw new InvalidOperationException(
                $"Workspace property '{collectionName}' is not a mutable list.");
        var elementType = property.PropertyType
            .GetInterfaces()
            .Append(property.PropertyType)
            .Where(type => type.IsGenericType)
            .First(type =>
                type.GetGenericTypeDefinition() == typeof(IList<>) ||
                type.GetGenericTypeDefinition() == typeof(ICollection<>))
            .GetGenericArguments()[0];
        var node = Activator.CreateInstance(elementType) ??
            throw new InvalidOperationException(
                $"Workspace node '{elementType.Name}' could not be created.");
        collection.Add(node);
        return node;
    }

    private static void SetRequiredProperty(
        object instance,
        IReadOnlyList<string> candidateNames,
        object? value)
    {
        if (!SetOptionalProperty(instance, candidateNames, value))
        {
            throw new InvalidOperationException(
                $"Required property '{string.Join("/", candidateNames)}' " +
                $"was not found on '{instance.GetType().Name}'.");
        }
    }

    private static bool SetOptionalProperty(
        object instance,
        IReadOnlyList<string> candidateNames,
        object? value)
    {
        foreach (var name in candidateNames)
        {
            var property = instance
                .GetType()
                .GetProperty(
                    name,
                    BindingFlags.Instance | BindingFlags.Public);
            if (property?.CanWrite == true)
            {
                property.SetValue(instance, value);
                return true;
            }
        }

        return false;
    }

    private static IReadOnlyList<Guid> FolderIds(WorkspaceDocument document)
    {
        return NodeIds(document, "folders");
    }

    private static IReadOnlyList<Guid> ProfileIds(WorkspaceDocument document)
    {
        return NodeIds(document, "profiles");
    }

    private static IReadOnlyList<Guid> NodeIds(
        WorkspaceDocument document,
        string collectionName)
    {
        return TreeArray(document, collectionName)
            .OfType<JsonObject>()
            .Select(node => Guid.Parse(node["id"]!.GetValue<string>()))
            .ToArray();
    }

    private static string NodeName(
        WorkspaceDocument document,
        string collectionName,
        Guid id)
    {
        var node = FindNode(document, collectionName, id);
        return node["name"]?.GetValue<string>() ??
            node["title"]?.GetValue<string>() ??
            node["displayName"]?.GetValue<string>() ??
            string.Empty;
    }

    private static Guid ParentFolderId(
        WorkspaceDocument document,
        Guid id)
    {
        var node = FindNode(document, "folders", id);
        return ReadGuid(node["parentFolderId"] ?? node["parentId"]);
    }

    private static Guid ProfileFolderId(
        WorkspaceDocument document,
        Guid id)
    {
        return ReadGuid(FindNode(document, "profiles", id)["folderId"]);
    }

    private static JsonObject FindNode(
        WorkspaceDocument document,
        string collectionName,
        Guid id)
    {
        return TreeArray(document, collectionName)
            .OfType<JsonObject>()
            .Single(node => ReadGuid(node["id"]) == id);
    }

    private static JsonArray TreeArray(
        WorkspaceDocument document,
        string collectionName)
    {
        var node = JsonSerializer.SerializeToNode(
            document,
            new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            }) as JsonObject;
        return node?[collectionName] as JsonArray ??
            throw new InvalidOperationException(
                $"Serialized collection '{collectionName}' was not found.");
    }

    private static Guid ReadGuid(JsonNode? node)
    {
        return Guid.Parse(node?.GetValue<string>() ??
            throw new InvalidOperationException("Expected a GUID value."));
    }

    private static Guid Id(int value)
    {
        return Guid.Parse($"50000000-0000-0000-0000-{value:D12}");
    }

    private static void SequenceEqual<T>(
        IReadOnlyList<T> expected,
        IReadOnlyList<T> actual)
    {
        if (!expected.SequenceEqual(actual))
        {
            throw new InvalidOperationException(
                $"Expected '{string.Join(", ", expected)}', but received " +
                $"'{string.Join(", ", actual)}'.");
        }
    }

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException(
                $"Expected '{expected}', but received '{actual}'.");
        }
    }

    private static bool Throws<TException>(Action action)
        where TException : Exception
    {
        try
        {
            action();
            return false;
        }
        catch (TException)
        {
            return true;
        }
    }
}
