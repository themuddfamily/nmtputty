using NmTputty.Core.Models;
using NmTputty.Core.Services;

namespace NmTputty.Core.Tests;

internal static class OpenSessionOperationsScenarios
{
    private static readonly Guid ProfileId =
        Guid.Parse("8bdbfc60-77c1-46c0-b194-af313b2b8d36");
    private static readonly Guid SourceId =
        Guid.Parse("0602e161-c739-461a-bff7-ce93c1c0beec");
    private static readonly Guid SecondId =
        Guid.Parse("21419bde-985c-4dcd-9321-aeec2b8d5bc3");
    private static readonly Guid FourthId =
        Guid.Parse("9392342a-53d3-4332-b297-e9a0e9b5e5cc");
    private static readonly Guid DuplicateId =
        Guid.Parse("e1f5e0a7-1c4e-478a-ac4f-ce38abac21a5");

    public static IReadOnlyList<(string Name, Action Test)> Cases { get; } =
    [
        ("Open session duplication preserves profile identity", DuplicatesSession),
        ("Open session duplication retries colliding IDs", RetriesIdCollisions),
        ("Open session titles use the first free index", UsesFirstFreeTitleIndex),
        ("Open session titles preserve intentional suffixes", PreservesIntentionalSuffix),
        ("Open session rename validates user input", ValidatesRename),
        ("Open session duplication rejects an orphan", RejectsOrphanDuplication),
        ("Open session persistence excludes ephemeral tabs", ExcludesEphemeralTabs),
        ("Open session persistence clears disabled restore state", ClearsDisabledRestoreState),
    ];

    public static void RunAll()
    {
        foreach (var (_, test) in Cases)
        {
            test();
        }
    }

    private static void DuplicatesSession()
    {
        var source = Session(SourceId, "Server");
        source.IncludeInBroadcast = false;
        var operations = new OpenSessionOperations(() => DuplicateId);

        var duplicate = operations.Duplicate(source, [source]);

        Equal(DuplicateId, duplicate.Id);
        Equal(ProfileId, duplicate.ProfileId);
        Equal("Server (2)", duplicate.Title);
        True(!duplicate.IncludeInBroadcast);
        True(duplicate.Id != source.Id);
    }

    private static void RetriesIdCollisions()
    {
        var source = Session(SourceId, "Server");
        var generatedIds = new Queue<Guid>(
            [Guid.Empty, SourceId, DuplicateId]);
        var operations = new OpenSessionOperations(generatedIds.Dequeue);

        var duplicate = operations.Duplicate(source, [source]);

        Equal(DuplicateId, duplicate.Id);
        Equal(0, generatedIds.Count);
    }

    private static void UsesFirstFreeTitleIndex()
    {
        var source = Session(SecondId, "Server (2)");
        var sessions = new[]
        {
            Session(SourceId, "Server"),
            source,
            Session(FourthId, "Server (4)"),
        };
        var operations = new OpenSessionOperations(() => DuplicateId);

        var duplicate = operations.Duplicate(source, sessions);

        Equal("Server (3)", duplicate.Title);
    }

    private static void PreservesIntentionalSuffix()
    {
        var source = Session(SourceId, "Production (2)");
        var operations = new OpenSessionOperations(() => DuplicateId);

        var duplicate = operations.Duplicate(source, [source]);

        Equal("Production (2) (2)", duplicate.Title);
    }

    private static void ValidatesRename()
    {
        var operations = new OpenSessionOperations();
        Equal("Renamed tab", operations.ValidateTitle("  Renamed tab  "));

        True(Throws<ArgumentException>(() => operations.ValidateTitle(" \t ")));
        True(Throws<ArgumentException>(() => operations.ValidateTitle("bad\nname")));
        True(Throws<ArgumentOutOfRangeException>(
            () => operations.ValidateTitle(
                new string('x', OpenSessionOperations.MaximumTitleLength + 1))));
    }

    private static void RejectsOrphanDuplication()
    {
        var source = new OpenSessionState
        {
            Id = SourceId,
            ProfileId = Guid.Empty,
            Title = "Attached orphan",
        };
        var operations = new OpenSessionOperations(() => DuplicateId);

        True(Throws<ArgumentException>(
            () => operations.Duplicate(source, [source])));
    }

    private static void ExcludesEphemeralTabs()
    {
        var savedProfileId = ProfileId;
        var secondSavedSessionId = Guid.Parse(
            "d0fedbc8-cbd2-4761-837f-f6dd8e3b7fc1");
        var ephemeralProfileId = Guid.Parse(
            "6d88548a-775f-42af-9b75-4c99cc71f409");
        var ephemeralSessionId = Guid.Parse(
            "6c2cc48c-5259-48f5-94ef-62314673f6d7");
        var policy = new OpenSessionPersistencePolicy();

        var snapshot = policy.Capture(
            restoreOpenSessions: true,
            [savedProfileId],
            [
                new OpenSessionPersistenceCandidate(
                    SourceId,
                    savedProfileId,
                    "Saved first",
                    CanRelaunch: true,
                    IncludeInBroadcast: false),
                new OpenSessionPersistenceCandidate(
                    ephemeralSessionId,
                    ephemeralProfileId,
                    "Quick connect",
                    CanRelaunch: true,
                    IncludeInBroadcast: true),
                new OpenSessionPersistenceCandidate(
                    DuplicateId,
                    savedProfileId,
                    "Attached",
                    CanRelaunch: false,
                    IncludeInBroadcast: true),
                new OpenSessionPersistenceCandidate(
                    secondSavedSessionId,
                    savedProfileId,
                    "Saved second",
                    CanRelaunch: true,
                    IncludeInBroadcast: true),
            ],
            selectedSessionId: ephemeralSessionId);

        Equal(2, snapshot.Sessions.Count);
        Equal(SourceId, snapshot.Sessions[0].Id);
        Equal(secondSavedSessionId, snapshot.Sessions[1].Id);
        Equal(secondSavedSessionId, snapshot.ActiveSessionId);
        True(!snapshot.Sessions[0].IncludeInBroadcast);
        True(snapshot.Sessions.All(session =>
            session.ProfileId == savedProfileId));
    }

    private static void ClearsDisabledRestoreState()
    {
        var policy = new OpenSessionPersistencePolicy();

        var snapshot = policy.Capture(
            restoreOpenSessions: false,
            [ProfileId],
            [
                new OpenSessionPersistenceCandidate(
                    SourceId,
                    ProfileId,
                    "Saved",
                    CanRelaunch: true,
                    IncludeInBroadcast: true),
            ],
            selectedSessionId: SourceId);

        Equal(0, snapshot.Sessions.Count);
        Equal<Guid?>(null, snapshot.ActiveSessionId);
    }

    private static OpenSessionState Session(Guid id, string title)
    {
        return new OpenSessionState
        {
            Id = id,
            ProfileId = ProfileId,
            Title = title,
        };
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
}
