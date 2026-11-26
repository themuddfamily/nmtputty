using System.Net;
using System.Net.Http;
using System.Text.Json;
using NmTputty.Core.Models;
using NmTputty.Core.Services;

namespace NmTputty.Core.Tests;

internal static class FeatureDeliveryScenarios
{
    public static void RunAll()
    {
        RecentHistoryIsBoundedAndSecretFree();
        DuplicateSelectionIsIndependentAndAtomic().GetAwaiter().GetResult();
        UpdateChecksHandleResponses().GetAwaiter().GetResult();
        ConcurrentWorkspaceReadersPermitAtomicSaves().GetAwaiter().GetResult();
        HighlightedConnectionsAreExplicitChoices();
    }

    private static void RecentHistoryIsBoundedAndSecretFree()
    {
        var now = DateTimeOffset.UtcNow;
        var source = new ConnectionProfile { Name = "Server", Host = "example.test", Username = "USER-CANARY", StartupScript = "SCRIPT-CANARY", ExtraArguments = "ARGUMENT-CANARY", AutoLoginEnabled = true };
        var history = RecentConnectionHistory.Record([], source, true, now);
        history = RecentConnectionHistory.Record(history, source, true, now.AddSeconds(1));
        Check(history.Count == 1 && history[0].ConnectedAt == now.AddSeconds(1), "History did not deduplicate a reopened saved profile.");
        var json = JsonSerializer.Serialize(history);
        Check(!json.Contains("CANARY") && !history[0].CreateProfile().AutoLoginEnabled, "History copied credentials or automation.");
        var many = Enumerable.Range(0, 30).Select(index => new RecentConnection { Name = "Recent", Host = $"{index}.test", ConnectedAt = now.AddMinutes(index) });
        var bounded = RecentConnectionHistory.Normalize(many);
        Check(bounded.Count == 20 && bounded[0].Host == "29.test", "History ordering or limit changed.");
        Check(RecentConnectionHistory.Normalize([new() { Host = "bad\nvalue" }]).Count == 0, "History accepted a control character.");
        var workspace = new WorkspaceDocument { RecentConnections = history };
        workspace.Settings.SaveProgramLayout = false;
        Check(WorkspaceLayoutPersistence.SnapshotForSave(workspace).RecentConnections.SequenceEqual(history), "Disabling layout saving lost recent connections.");
        var pane = ToolPanePreferences.Normalize(new() { Mode = (ToolPaneMode)99, Width = double.NaN, Height = double.PositiveInfinity });
        Check(pane.Mode == ToolPaneMode.Pinned && pane.Width == 320 && pane.Height == 400, "Invalid tool-pane settings were not repaired.");
    }

    private static void HighlightedConnectionsAreExplicitChoices()
    {
        var folderId = Guid.NewGuid();
        var explicitId = Guid.NewGuid();
        var childId = Guid.NewGuid();
        NmTputty.Core.Sessions.ConnectionFolderNode[] folders = [new(folderId, null, 0)];
        NmTputty.Core.Sessions.ConnectionProfileNode[] profiles = [new(explicitId, null, 1, false), new(childId, folderId, 2, false)];
        var planner = new NmTputty.Core.Sessions.ConnectionBatchPlanner();
        var highlighted = planner.Plan(folders, profiles, [explicitId], [folderId], true);
        Check(highlighted.ProfileIds.SequenceEqual([explicitId]) && highlighted.SkippedDisabledProfileIds.SequenceEqual([childId]),
            "A direct highlighted choice was treated as a batch exclusion, or a folder exclusion was ignored.");
        Check(planner.Plan(folders, profiles, [explicitId], [folderId]).ProfileIds.Count == 0,
            "The legacy checked/folder batch behavior changed.");
    }

    private static async Task DuplicateSelectionIsIndependentAndAtomic()
    {
        var parent = new ConnectionFolder { Name = "Root" };
        var child = new ConnectionFolder { Name = "Child", ParentId = parent.Id };
        var server = new ConnectionProfile { Name = "Server", Host = "example.test", FolderId = child.Id, AutoLoginEnabled = true, ConnectionSourceId = "putty", ConnectionSourceItemId = "source" };
        var target = new WorkspaceDocument { Folders = [parent, child], Profiles = [server] };
        Check(TreeSelectionOperations.Roots([parent.Id, child.Id, server.Id], target.Folders, target.Profiles).SequenceEqual([parent.Id]), "Multi-selection duplicated descendants twice.");
        var store = new RecordingStore();
        var copies = await new WorkspaceTreeCommitService(store).DuplicateAsync(target, [parent.Id, server.Id], child.Id);
        Check(store.SaveCount == 1 && copies.Count == 1 && target.Folders.Count == 4 && target.Profiles.Count == 2, "Copy-to-descendant did not produce one independent tree in one save.");
        var clone = target.Profiles.Single(profile => profile.Id != server.Id);
        Check(!clone.AutoLoginEnabled && clone.ConnectionSourceId is null && clone.ConnectionSourceItemId is null && server.AutoLoginEnabled, "Duplication changed the source or retained automatic credential delivery / synchronization ownership.");
        var foldersBefore = target.Folders.ToArray();
        var profilesBefore = target.Profiles.ToArray();
        var preferences = target.ShellPreferences;
        store.Fail = true;
        try { await new WorkspaceTreeCommitService(store).DuplicateAsync(target, [server.Id], null); throw new Exception("Failed save was accepted."); }
        catch (IOException) { }
        Check(target.Folders.SequenceEqual(foldersBefore) && target.Profiles.SequenceEqual(profilesBefore) && ReferenceEquals(target.ShellPreferences, preferences), "Failed duplication did not restore exact objects and ordering.");
    }

    private static async Task UpdateChecksHandleResponses()
    {
        const string release = "{\"tag_name\":\"v0.1.16\",\"html_url\":\"https://github.com/themuddfamily/nmtputty/releases/tag/v0.1.16\",\"draft\":false,\"prerelease\":false}";
        using var client = new HttpClient(new ResponseHandler(release));
        Check((await new ReleaseUpdateChecker(client).CheckAsync(new Version(0, 1, 15))).Status == UpdateCheckStatus.Available, "A newer release was not detected.");
        Check((await new ReleaseUpdateChecker(client).CheckAsync(new Version(0, 1, 16, 0))).Status == UpdateCheckStatus.Current, "Equivalent three/four-part versions differed.");
        using var unsafeClient = new HttpClient(new ResponseHandler(release.Replace("https://github.com/", "file:///")));
        Check((await new ReleaseUpdateChecker(unsafeClient).CheckAsync(new Version(0, 1))).Status == UpdateCheckStatus.Failed, "An unsafe release link was accepted.");
        using var missing = new HttpClient(new ResponseHandler("", HttpStatusCode.NotFound));
        Check((await new ReleaseUpdateChecker(missing).CheckAsync(new Version(0, 1))).Status == UpdateCheckStatus.NoRelease, "Missing release did not have a useful result.");
        using var limited = new HttpClient(new ResponseHandler("", HttpStatusCode.TooManyRequests));
        Check((await new ReleaseUpdateChecker(limited).CheckAsync(new Version(0, 1))).Status == UpdateCheckStatus.Failed, "Rate limiting was not handled.");
        using var large = new HttpClient(new ResponseHandler(new string('x', ReleaseUpdateChecker.MaximumResponseBytes + 1)));
        Check((await new ReleaseUpdateChecker(large).CheckAsync(new Version(0, 1))).Status == UpdateCheckStatus.Failed, "Oversized release response was accepted.");
    }

    private static async Task ConcurrentWorkspaceReadersPermitAtomicSaves()
    {
        var directory = Path.Combine(Path.GetTempPath(), "nmtputty-reader-check-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var store = new JsonWorkspaceStore(Path.Combine(directory, "workspace.json"));
            var document = new WorkspaceDocument { Profiles = Enumerable.Range(0, 100).Select(index => new ConnectionProfile { Name = $"Server {index}", Host = "example.test" }).ToList() };
            await store.SaveAsync(document);
            var writer = Task.Run(async () => { for (var index = 0; index < 20; index++) await store.SaveAsync(document); });
            var reader = Task.Run(async () =>
            {
                for (var index = 0; index < 60; index++)
                    Check((await new JsonWorkspaceStore(store.FilePath).LoadAsync()).Profiles.Count == 100, "A concurrent reader observed a partial workspace.");
            });
            await Task.WhenAll(writer, reader);
        }
        finally { Directory.Delete(directory, true); }
    }

    private static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private sealed class ResponseHandler(string body, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Check(request.RequestUri?.AbsoluteUri == "https://api.github.com/repos/themuddfamily/nmtputty/releases/latest", "Update check targeted the wrong repository.");
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }
    }
    private sealed class RecordingStore : IWorkspaceStore
    {
        public string FilePath => "memory";
        public int SaveCount { get; private set; }
        public bool Fail { get; set; }
        public Task<WorkspaceDocument> LoadAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task SaveAsync(WorkspaceDocument document, CancellationToken cancellationToken = default)
        {
            SaveCount++;
            return Fail ? Task.FromException(new IOException("Synthetic failure")) : Task.CompletedTask;
        }
    }
}
