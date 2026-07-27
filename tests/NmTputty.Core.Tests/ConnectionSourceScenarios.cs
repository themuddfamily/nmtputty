using NmTputty.Core.Models;
using NmTputty.Core.Services;
using NmTputty.Core.Sources;

namespace NmTputty.Core.Tests;

internal static class ConnectionSourceScenarios
{
    public static IReadOnlyList<(string Name, Action Test)> Cases { get; } =
    [
        ("Connection source materializes only safe profile fields", MaterializesSafeProfiles),
        ("Connection source rejects duplicate and excessive output", RejectsInvalidOutput),
        ("Connection source refresh preserves local customization", RefreshesByStableOrigin),
        ("Connection source synchronization saves or rolls back atomically", SynchronizesAtomically),
    ];

    public static void RunAll()
    {
        foreach (var (_, test) in Cases)
        {
            test();
        }
    }

    private static void MaterializesSafeProfiles()
    {
        var source = new FakeSource(
            Descriptor(),
            new ConnectionSourceReadResult(
            [
                Item(
                    "Prod-01",
                    "Production",
                    "prod.example.test"),
            ],
            [
                new ConnectionSourceDiagnostic(
                    "inventory.repaired",
                    1,
                    ConnectionSourceDiagnosticSeverity.Warning),
            ]));

        var imported = new ConnectionSourceReader()
            .ReadAsync(source)
            .GetAwaiter()
            .GetResult();
        var profile = imported.Profiles.Single();
        Equal("inventory.test", profile.ConnectionSourceId);
        Equal("Prod-01", profile.ConnectionSourceItemId);
        Equal("Production", profile.Name);
        Equal("prod.example.test", profile.Host);
        Equal("Saved Production", profile.PuttySessionName);
        Equal("putty", profile.TerminalBackendId);
        True(!profile.AutoLoginEnabled);
        True(!profile.AutoReconnect);
        True(profile.IncludeInBatch);
        Equal(string.Empty, profile.ExtraArguments);
        Equal(string.Empty, profile.StartupScript);
        Equal("inventory.repaired", imported.Diagnostics.Single().Code);

        Throws<ArgumentException>(() =>
            new ConnectionSourceDescriptor(
                "Invalid Source",
                "Invalid",
                "Invalid"));
        Throws<ArgumentException>(() =>
            Item("bad\nid", "Bad", "bad.example.test"));
        Throws<ArgumentOutOfRangeException>(() =>
            new ConnectionSourceItem(
                "bad-port",
                "Bad port",
                "putty",
                string.Empty,
                "bad.example.test",
                string.Empty,
                ConnectionProtocol.Ssh,
                70_000));
    }

    private static void RejectsInvalidOutput()
    {
        var duplicate = new FakeSource(
            Descriptor(),
            new ConnectionSourceReadResult(
            [
                Item("SERVER", "First", "first.example.test"),
                Item("server", "Second", "second.example.test"),
            ]));
        Throws<InvalidOperationException>(() =>
            new ConnectionSourceReader()
                .ReadAsync(duplicate)
                .GetAwaiter()
                .GetResult());

        var item = Item("same", "Same", "same.example.test");
        Throws<ArgumentException>(() =>
            new ConnectionSourceReadResult(
                Enumerable.Repeat(
                        item,
                        JsonWorkspaceStore.MaximumProfiles + 1)
                    .ToArray()));
        Throws<ArgumentException>(() =>
            new ConnectionSourceReadResult(
                [],
                [
                    new ConnectionSourceDiagnostic(
                        "inventory.warning",
                        1,
                        ConnectionSourceDiagnosticSeverity.Warning),
                    new ConnectionSourceDiagnostic(
                        "inventory.warning",
                        2,
                        ConnectionSourceDiagnosticSeverity.Warning),
                ]));
        Throws<ArgumentException>(() =>
            new ConnectionSourceCatalog([duplicate, duplicate]));
        Throws<ArgumentException>(() =>
            new ConnectionSourceCatalog(
                Enumerable.Range(
                        0,
                        ConnectionSourceCatalog.MaximumSourceCount + 1)
                    .Select(index => new FakeSource(
                        new ConnectionSourceDescriptor(
                            $"inventory.source-{index}",
                            $"Source {index}",
                            $"Source {index}"),
                        new ConnectionSourceReadResult([])))));

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var cancelledSource = new FakeSource(
            Descriptor(),
            new ConnectionSourceReadResult([]));
        var cancelled = false;
        try
        {
            _ = new ConnectionSourceReader()
                .ReadAsync(cancelledSource, cancellation.Token)
                .GetAwaiter()
                .GetResult();
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }

        True(cancelled);
        Equal(0, cancelledSource.ReadCount);
    }

    private static void RefreshesByStableOrigin()
    {
        var descriptor = Descriptor();
        var legacy = new ConnectionProfile
        {
            Name = "Friendly production",
            Host = "old.example.test",
            PuttySessionName = "SAVED SOURCE PRODUCTION",
            StartupScript = "keep-script",
            ExtraArguments = "-v",
            AutoLoginEnabled = true,
            AutoReconnect = true,
            IncludeInBatch = false,
        };
        var folders = new List<ConnectionFolder>();
        var profiles = new List<ConnectionProfile> { legacy };
        var import = new ConnectionSourceReader()
            .ReadAsync(
                new FakeSource(
                    descriptor,
                    new ConnectionSourceReadResult(
                    [
                        Item(
                            "prod-01",
                            "Source production",
                            "new.example.test"),
                    ])))
            .GetAwaiter()
            .GetResult();

        var result = new ConnectionSourceRefreshService().Refresh(
            folders,
            profiles,
            descriptor,
            import.Profiles);
        Equal(0, result.AddedProfiles);
        Equal(1, result.RefreshedProfiles);
        Equal("inventory.test", legacy.ConnectionSourceId);
        Equal("prod-01", legacy.ConnectionSourceItemId);
        Equal("new.example.test", legacy.Host);
        Equal("Friendly production", legacy.Name);
        Equal("keep-script", legacy.StartupScript);
        Equal("-v", legacy.ExtraArguments);
        True(legacy.AutoLoginEnabled);
        True(legacy.AutoReconnect);
        True(!legacy.IncludeInBatch);

        var otherDescriptor = new ConnectionSourceDescriptor(
            "inventory.other",
            "Other inventory",
            "Other inventory",
            ConnectionSourceItemIdComparison.OrdinalIgnoreCase);
        var otherImport = new ConnectionSourceReader()
            .ReadAsync(
                new FakeSource(
                    otherDescriptor,
                    new ConnectionSourceReadResult(
                    [
                        Item(
                            "prod-01",
                            "Other production",
                            "other.example.test"),
                    ])))
            .GetAwaiter()
            .GetResult();
        var otherResult = new ConnectionSourceRefreshService().Refresh(
            folders,
            profiles,
            otherDescriptor,
            otherImport.Profiles);
        Equal(1, otherResult.AddedProfiles);
        Equal(2, profiles.Count);
        Equal(
            "inventory.other",
            profiles.Single(profile => !ReferenceEquals(profile, legacy))
                .ConnectionSourceId);
    }

    private static void SynchronizesAtomically()
    {
        var source = new FakeSource(
            Descriptor(),
            new ConnectionSourceReadResult(
            [
                Item("alpha", "Alpha", "alpha.example.test"),
            ]));
        var store = new RecordingWorkspaceStore();
        var document = new WorkspaceDocument();
        var synchronization = new ConnectionSourceSynchronizationService(
                new WorkspaceTreeCommitService(store))
            .SynchronizeAsync(document, source)
            .GetAwaiter()
            .GetResult();
        Equal(1, synchronization.WorkspaceRefresh?.AddedProfiles);
        Equal(1, store.SaveCount);
        Equal("Imported inventory", document.Folders.Single().Name);
        Equal("inventory.test", document.Profiles.Single().ConnectionSourceId);

        var existing = document.Profiles.Single();
        var originalFolders = document.Folders;
        var originalProfiles = document.Profiles;
        var failureSource = new FakeSource(
            Descriptor(),
            new ConnectionSourceReadResult(
            [
                Item("alpha", "Alpha", "changed.example.test"),
                Item("beta", "Beta", "beta.example.test"),
            ]));
        var failed = false;
        try
        {
            _ = new ConnectionSourceSynchronizationService(
                    new WorkspaceTreeCommitService(
                        new RecordingWorkspaceStore(
                            new IOException("Injected source save failure."))))
                .SynchronizeAsync(document, failureSource)
                .GetAwaiter()
                .GetResult();
        }
        catch (IOException)
        {
            failed = true;
        }

        True(failed);
        True(ReferenceEquals(document.Folders, originalFolders));
        True(ReferenceEquals(document.Profiles, originalProfiles));
        True(ReferenceEquals(document.Profiles.Single(), existing));
        Equal("alpha.example.test", existing.Host);
        Equal(1, document.Profiles.Count);
    }

    private static ConnectionSourceDescriptor Descriptor()
    {
        return new ConnectionSourceDescriptor(
            "inventory.test",
            "Test inventory",
            "Imported inventory",
            ConnectionSourceItemIdComparison.OrdinalIgnoreCase);
    }

    private static ConnectionSourceItem Item(
        string itemId,
        string name,
        string host)
    {
        return new ConnectionSourceItem(
            itemId,
            name,
            "putty",
            $"Saved {name}",
            host,
            "operator",
            ConnectionProtocol.Ssh,
            22);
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
            throw new InvalidOperationException(
                "Expected condition to be true.");
        }
    }

    private static void Throws<TException>(Action action)
        where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException)
        {
            return;
        }

        throw new InvalidOperationException(
            $"Expected {typeof(TException).Name}.");
    }

    private sealed class FakeSource(
        ConnectionSourceDescriptor descriptor,
        ConnectionSourceReadResult result) : IConnectionSource
    {
        public ConnectionSourceDescriptor Descriptor { get; } = descriptor;

        public int ReadCount { get; private set; }

        public Task<ConnectionSourceReadResult> ReadAsync(
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ReadCount++;
            return Task.FromResult(result);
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
