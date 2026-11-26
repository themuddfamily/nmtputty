using System.Text.Json;
using NmTputty.Core.Models;
using NmTputty.Core.Services;

namespace NmTputty.Core.Tests;

/// <summary>
/// Folder colour tags (workspace schema 12): migration from schema 11,
/// persistence, inheritance and every tree copy, transfer and exchange path.
/// </summary>
internal static class FolderColorTagScenarios
{
    public static void RunAll()
    {
        MigratesSchema11Fixture();
        PersistsAndInheritsTags();
        TreeTransfersCarryTags();
        UpdateFolderCommitsAndRollsBack();
    }

    private static void MigratesSchema11Fixture()
    {
        var fixture = Path.Combine(AppContext.BaseDirectory, "fixtures", "workspace", "schema-11-folder-tree.json");
        True(File.Exists(fixture), "The schema 11 folder fixture is missing.");
        WithTemporaryWorkspace(path =>
        {
            File.Copy(fixture, path);
            var store = new JsonWorkspaceStore(path);
            var migrated = store.LoadAsync().GetAwaiter().GetResult();
            True(migrated.SchemaVersion == WorkspaceDocument.CurrentSchemaVersion && WorkspaceDocument.CurrentSchemaVersion >= 12,
                "The schema 11 workspace did not migrate to the current schema.");
            True(migrated.Folders.Count == 2 && migrated.Folders.All(folder => folder.Color == FolderColorTag.None) &&
                migrated.Profiles.Single().FolderId == migrated.Folders[1].Id,
                "Schema 11 folders did not migrate as untagged with their tree intact.");
            store.SaveAsync(migrated).GetAwaiter().GetResult();
            using var json = JsonDocument.Parse(File.ReadAllText(path));
            True(json.RootElement.GetProperty("schemaVersion").GetInt32() == WorkspaceDocument.CurrentSchemaVersion &&
                json.RootElement.GetProperty("folders").EnumerateArray().All(folder => !folder.TryGetProperty("color", out _)),
                "Untagged folders were not saved compactly under the current schema.");
        });
        Console.WriteLine("PASS schema 11 folder fixture migrates to untagged schema 12 folders");
    }

    private static void PersistsAndInheritsTags()
    {
        WithTemporaryWorkspace(path =>
        {
            var parent = new ConnectionFolder { Name = "Production", Color = FolderColorTag.Red };
            var child = new ConnectionFolder { Name = "London", ParentId = parent.Id };
            var override_ = new ConnectionFolder { Name = "Lab", ParentId = parent.Id, Color = FolderColorTag.Blue };
            var document = new WorkspaceDocument { Folders = [parent, child, override_] };
            var store = new JsonWorkspaceStore(path);
            store.SaveAsync(document).GetAwaiter().GetResult();
            True(File.ReadAllText(path).Contains("\"color\": \"red\"", StringComparison.Ordinal),
                "A folder tag was not persisted as a named token.");
            var reloaded = store.LoadAsync().GetAwaiter().GetResult();
            True(reloaded.Folders.Single(folder => folder.Id == parent.Id).Color == FolderColorTag.Red &&
                reloaded.Folders.Single(folder => folder.Id == override_.Id).Color == FolderColorTag.Blue &&
                reloaded.Folders.Single(folder => folder.Id == child.Id).Color == FolderColorTag.None,
                "Folder tags did not survive a save and reload.");
            True(FolderColorTags.Resolve(child.Id, reloaded.Folders) == FolderColorTag.Red &&
                FolderColorTags.Resolve(override_.Id, reloaded.Folders) == FolderColorTag.Blue &&
                FolderColorTags.Resolve(null, reloaded.Folders) == FolderColorTag.None &&
                FolderColorTags.Resolve(Guid.NewGuid(), reloaded.Folders) == FolderColorTag.None,
                "Servers did not inherit the nearest tagged folder.");
            var a = new ConnectionFolder();
            var b = new ConnectionFolder { ParentId = a.Id };
            a.ParentId = b.Id;
            True(FolderColorTags.Resolve(a.Id, [a, b]) == FolderColorTag.None, "A parent cycle did not resolve safely.");
            True(FolderColorTags.Normalize((FolderColorTag)99) == FolderColorTag.None, "An unknown tag was not normalised.");
        });
        Console.WriteLine("PASS folder tags persist as named tokens and are inherited by contents");
    }

    private static void TreeTransfersCarryTags()
    {
        var folder = new ConnectionFolder { Name = "Tagged", Color = FolderColorTag.Green };
        var profile = new ConnectionProfile { Name = "Server", Host = "server.test", FolderId = folder.Id };

        var exchange = new ConnectionTreeExchangeService();
        var pasted = exchange.ImportFromJson(exchange.ExportToJson([folder], [profile]));
        True(pasted.Folders.Single().Color == FolderColorTag.Green && pasted.Folders.Single().Id != folder.Id,
            "Copy and paste lost the folder tag.");
        var untagged = exchange.ExportToJson([new ConnectionFolder { Name = "Plain" }], []);
        True(!untagged.Contains("color", StringComparison.OrdinalIgnoreCase),
            "An untagged folder wrote a colour field that earlier versions reject.");

        var transfer = new ServerTreeTransferService();
        var imported = transfer.Import(transfer.Export(new WorkspaceDocument { Folders = [folder], Profiles = [profile] }));
        True(imported.Folders.Single().Color == FolderColorTag.Green, "Tree export and import lost the folder tag.");

        var duplicate = new ConnectionTreeOperations().DuplicateFolderTree(folder.Id, [folder], [profile]);
        True(duplicate.Folders.Single().Color == FolderColorTag.Green, "Duplicating a folder lost its tag.");
        Console.WriteLine("PASS copy, paste, duplicate, export and import carry folder tags");
    }

    private static void UpdateFolderCommitsAndRollsBack()
    {
        var folder = new ConnectionFolder { Name = "Before" };
        var document = new WorkspaceDocument { Folders = [folder] };
        var commit = new WorkspaceTreeCommitService(new FailingStore(fail: false));
        commit.UpdateFolderAsync(document, folder.Id, "After", FolderColorTag.Purple).GetAwaiter().GetResult();
        True(folder.Name == "After" && folder.Color == FolderColorTag.Purple, "Folder properties were not applied.");

        var failing = new WorkspaceTreeCommitService(new FailingStore(fail: true));
        var threw = false;
        try
        {
            failing.UpdateFolderAsync(document, folder.Id, "Lost", FolderColorTag.Orange).GetAwaiter().GetResult();
        }
        catch (IOException)
        {
            threw = true;
        }

        True(threw && folder.Name == "After" && folder.Color == FolderColorTag.Purple,
            "A failed folder save did not restore the name and tag.");
        Console.WriteLine("PASS folder name and tag change commit together and roll back together");
    }

    private sealed class FailingStore(bool fail) : IWorkspaceStore
    {
        public string FilePath => "memory://folder-tags";

        public Task<WorkspaceDocument> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new WorkspaceDocument());

        public Task SaveAsync(WorkspaceDocument document, CancellationToken cancellationToken = default) =>
            fail ? Task.FromException(new IOException("Simulated save failure.")) : Task.CompletedTask;
    }

    private static void WithTemporaryWorkspace(Action<string> test)
    {
        var root = Path.Combine(Path.GetTempPath(), "nmtputty-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            test(Path.Combine(root, "workspace.json"));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static void True(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
