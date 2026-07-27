using NmTputty.Core.Models;
using NmTputty.Core.Services;

namespace NmTputty.Core.Tests;

internal static class PuttySessionRefreshScenarios
{
    public static IReadOnlyList<(string Name, Action Test)> Cases { get; } =
    [
        ("PuTTY refresh adds new sessions to one root folder", AddsNewSessions),
        ("PuTTY refresh updates every matching saved reference", RefreshesDuplicates),
        ("PuTTY refresh preserves user-controlled profile fields", PreservesUserFields),
        ("Terminal refresh keeps backend session identities separate", ScopesMatchesToBackend),
        ("PuTTY refresh is idempotent and avoids empty folders", IsIdempotent),
        ("PuTTY refresh rejects ambiguous imported sessions", RejectsAmbiguousImports),
        ("PuTTY refresh commit preserves live profile identity", CommitPreservesIdentity),
        ("PuTTY refresh commit failure restores exact workspace state", CommitFailureRestoresState),
    ];

    public static void RunAll()
    {
        foreach (var (_, test) in Cases)
        {
            test();
        }
    }

    private static void AddsNewSessions()
    {
        var folders = new List<ConnectionFolder>();
        var profiles = new List<ConnectionProfile>();
        var imported = Imported("Production", "prod.example.net");

        var result = new PuttySessionRefreshService().Refresh(
            folders,
            profiles,
            [imported]);

        Equal(1, result.AddedProfiles);
        True(result.FolderCreated);
        Equal(1, folders.Count);
        Equal(PuttySessionRefreshService.DefaultFolderName, folders[0].Name);
        Equal(folders[0].Id, profiles.Single().FolderId!.Value);
        True(!ReferenceEquals(imported, profiles[0]));
    }

    private static void RefreshesDuplicates()
    {
        var folders = new List<ConnectionFolder>();
        var first = Imported("Production", "old-one.example.net");
        var second = Imported("production", "old-two.example.net");
        second.TerminalBackendId =
            PuttySessionRefreshService.DefaultTerminalBackendId;
        var profiles = new List<ConnectionProfile> { first, second };

        var result = new PuttySessionRefreshService().Refresh(
            folders,
            profiles,
            [Imported("PRODUCTION", "new.example.net")]);

        Equal(0, result.AddedProfiles);
        Equal(2, result.RefreshedProfiles);
        True(profiles.All(profile => profile.Host == "new.example.net"));
        Equal(0, folders.Count);
    }

    private static void PreservesUserFields()
    {
        var folder = new ConnectionFolder { Name = "Custom" };
        var existing = Imported("Saved Session", "old.example.net");
        existing.Name = "My friendly name";
        existing.FolderId = folder.Id;
        existing.TerminalBackendId = "kitty";
        existing.StartupScript = "whoami";
        existing.AutoLoginEnabled = true;
        existing.AutoLoginDelaySeconds = 3.5;
        existing.AutoReconnect = true;
        existing.IncludeInBatch = false;

        var result = new PuttySessionRefreshService().Refresh(
            new List<ConnectionFolder> { folder },
            new List<ConnectionProfile> { existing },
            [
                Imported(
                    "Saved Session",
                    "new.example.net",
                    username: "new-user",
                    protocol: ConnectionProtocol.Telnet,
                    port: 2323,
                    terminalBackendId: "kitty"),
            ]);

        Equal(1, result.RefreshedProfiles);
        Equal("new.example.net", existing.Host);
        Equal("new-user", existing.Username);
        Equal(ConnectionProtocol.Telnet, existing.Protocol);
        Equal(2323, existing.Port!.Value);
        Equal("My friendly name", existing.Name);
        Equal(folder.Id, existing.FolderId!.Value);
        Equal("kitty", existing.TerminalBackendId!);
        Equal("whoami", existing.StartupScript);
        True(existing.AutoLoginEnabled);
        Equal(3.5, existing.AutoLoginDelaySeconds);
        True(existing.AutoReconnect);
        True(!existing.IncludeInBatch);
    }

    private static void ScopesMatchesToBackend()
    {
        var putty = Imported(
            "Shared",
            "putty-old.example.net");
        var kitty = Imported(
            "Shared",
            "kitty-old.example.net",
            terminalBackendId: "kitty");
        var folders = new List<ConnectionFolder>();
        var profiles = new List<ConnectionProfile> { putty, kitty };
        var service = new PuttySessionRefreshService();

        var refresh = service.Refresh(
            folders,
            profiles,
            [
                Imported(
                    "SHARED",
                    "kitty-new.example.net",
                    terminalBackendId: "KiTTY"),
            ],
            "KiTTY sessions");

        Equal(1, refresh.RefreshedProfiles);
        Equal("putty-old.example.net", putty.Host);
        Equal("kitty-new.example.net", kitty.Host);
        Equal(0, folders.Count);

        var addition = service.Refresh(
            folders,
            profiles,
            [
                Imported(
                    "KiTTY only",
                    "new.example.net",
                    terminalBackendId: "kitty"),
            ],
            " KiTTY sessions ");

        Equal(1, addition.AddedProfiles);
        True(addition.FolderCreated);
        Equal("KiTTY sessions", folders.Single().Name);
        var added = profiles.Single(
            profile => profile.PuttySessionName == "KiTTY only");
        Equal("kitty", added.TerminalBackendId!);
        Equal(folders.Single().Id, added.FolderId!.Value);
    }

    private static void IsIdempotent()
    {
        var existing = Imported("Production", "prod.example.net");
        var folders = new List<ConnectionFolder>();
        var profiles = new List<ConnectionProfile> { existing };
        var service = new PuttySessionRefreshService();

        var first = service.Refresh(
            folders,
            profiles,
            [Imported("Production", "prod.example.net")]);
        var second = service.Refresh(
            folders,
            profiles,
            [Imported("Production", "prod.example.net")]);

        Equal(0, first.AddedProfiles);
        Equal(1, first.UnchangedProfiles);
        Equal(0, second.AddedProfiles);
        Equal(1, profiles.Count);
        Equal(0, folders.Count);
    }

    private static void RejectsAmbiguousImports()
    {
        var existing = Imported("Duplicate", "old.example.net");
        var thrown = false;
        try
        {
            _ = new PuttySessionRefreshService().Refresh(
                new List<ConnectionFolder>(),
                new List<ConnectionProfile> { existing },
                [
                    Imported("Duplicate", "one.example.net"),
                    Imported("duplicate", "two.example.net"),
                ]);
        }
        catch (ArgumentException)
        {
            thrown = true;
        }

        True(thrown);
        Equal("old.example.net", existing.Host);
    }

    private static void CommitPreservesIdentity()
    {
        var existing = Imported("Production", "old.example.test");
        var target = new WorkspaceDocument
        {
            Profiles = [existing],
        };
        var store = new RecordingWorkspaceStore();

        var result = new WorkspaceTreeCommitService(store)
            .RefreshPuttySessionsAsync(
                target,
                [
                    Imported("Production", "new.example.test"),
                    Imported("Additional", "additional.example.test"),
                ])
            .GetAwaiter()
            .GetResult();

        Equal(1, result.RefreshedProfiles);
        Equal(1, result.AddedProfiles);
        True(ReferenceEquals(target.Profiles[0], existing));
        Equal("new.example.test", existing.Host);
        Equal(1, store.SaveCount);
    }

    private static void CommitFailureRestoresState()
    {
        var existing = Imported("Production", "old.example.test");
        var folders = new List<ConnectionFolder>();
        var profiles = new List<ConnectionProfile> { existing };
        var preferences = new ShellPreferences
        {
            ExpandedFolderIds = [Guid.NewGuid()],
        };
        var target = new WorkspaceDocument
        {
            Folders = folders,
            Profiles = profiles,
            ShellPreferences = preferences,
        };
        var thrown = false;

        try
        {
            _ = new WorkspaceTreeCommitService(
                    new RecordingWorkspaceStore(
                        new IOException("Injected refresh save failure.")))
                .RefreshPuttySessionsAsync(
                    target,
                    [
                        Imported("Production", "new.example.test"),
                        Imported("Additional", "additional.example.test"),
                    ])
                .GetAwaiter()
                .GetResult();
        }
        catch (IOException)
        {
            thrown = true;
        }

        True(thrown);
        True(
            ReferenceEquals(target.Folders, folders) &&
            ReferenceEquals(target.Profiles, profiles) &&
            ReferenceEquals(target.Profiles.Single(), existing) &&
            ReferenceEquals(target.ShellPreferences, preferences));
        Equal(0, target.Folders.Count);
        Equal(1, target.Profiles.Count);
        Equal("old.example.test", existing.Host);
    }

    private static ConnectionProfile Imported(
        string sessionName,
        string host,
        string username = "",
        ConnectionProtocol protocol = ConnectionProtocol.Ssh,
        int? port = 22,
        string? terminalBackendId = null)
    {
        return new ConnectionProfile
        {
            Name = sessionName,
            PuttySessionName = sessionName,
            Host = host,
            Username = username,
            Protocol = protocol,
            Port = port,
            TerminalBackendId = terminalBackendId,
        };
    }

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException(
                $"Expected '{expected}', but received '{actual}'.");
        }
    }

    private static void True(bool condition)
    {
        if (!condition)
        {
            throw new InvalidOperationException("Expected condition to be true.");
        }
    }

    private sealed class RecordingWorkspaceStore(Exception? failure = null)
        : IWorkspaceStore
    {
        public string FilePath => "recording-workspace.json";

        public int SaveCount { get; private set; }

        public Task<WorkspaceDocument> LoadAsync(
            CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public Task SaveAsync(
            WorkspaceDocument document,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SaveCount++;
            return failure is null
                ? Task.CompletedTask
                : Task.FromException(failure);
        }
    }
}
