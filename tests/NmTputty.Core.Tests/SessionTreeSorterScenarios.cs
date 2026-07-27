using NmTputty.Core.Models;
using NmTputty.Core.Sessions;

namespace NmTputty.Core.Tests;

internal static class SessionTreeSorterScenarios
{
    private static readonly Guid ZuluFolder = Id(1);
    private static readonly Guid BetaFolder = Id(2);
    private static readonly Guid AlphaProfile = Id(3);
    private static readonly Guid NestedAlphaProfile = Id(4);
    private static readonly Guid NestedCharlieProfile = Id(5);
    private static readonly Guid NestedBravoFolder = Id(6);

    public static IReadOnlyList<(string Name, Action Test)> Cases { get; } =
    [
        ("Session tree sorts mixed siblings by name", SortsMixedSiblings),
        ("Session tree optionally sorts folders first", SortsFoldersFirst),
        ("Session tree sorts nested siblings independently", SortsNestedSiblings),
        ("Session tree normalizes manual order", NormalizesManualOrder),
        ("Session tree rejects cycles before sorting", RejectsCycles),
    ];

    public static void RunAll()
    {
        foreach (var (_, test) in Cases)
        {
            test();
        }
    }

    private static void SortsMixedSiblings()
    {
        var result = new SessionTreeSorter().Sort(
            RootFolders(),
            RootProfiles(),
            SessionTreeSortMode.NameAscending);

        Equal(0, Profile(result, AlphaProfile).Order);
        Equal(1, Folder(result, BetaFolder).Order);
        Equal(2, Folder(result, ZuluFolder).Order);
    }

    private static void SortsFoldersFirst()
    {
        var result = new SessionTreeSorter().Sort(
            RootFolders(),
            RootProfiles(),
            SessionTreeSortPreference.NameAscending,
            foldersFirst: true);

        Equal(0, Folder(result, BetaFolder).Order);
        Equal(1, Folder(result, ZuluFolder).Order);
        Equal(2, Profile(result, AlphaProfile).Order);
    }

    private static void SortsNestedSiblings()
    {
        var folders = RootFolders()
            .Append(new ConnectionFolderNode(
                NestedBravoFolder,
                BetaFolder,
                2,
                "Bravo"))
            .ToArray();
        var profiles = RootProfiles()
            .Concat(
            [
                new ConnectionProfileNode(
                    NestedCharlieProfile,
                    BetaFolder,
                    0,
                    Name: "Charlie"),
                new ConnectionProfileNode(
                    NestedAlphaProfile,
                    BetaFolder,
                    1,
                    Name: "Alpha"),
            ])
            .ToArray();

        var result = new SessionTreeSorter().Sort(
            folders,
            profiles,
            SessionTreeSortMode.NameAscending);

        Equal(0, Profile(result, NestedAlphaProfile).Order);
        Equal(1, Folder(result, NestedBravoFolder).Order);
        Equal(2, Profile(result, NestedCharlieProfile).Order);
    }

    private static void NormalizesManualOrder()
    {
        var result = new SessionTreeSorter().Sort(
            [
                new ConnectionFolderNode(ZuluFolder, null, 20, "Zulu"),
                new ConnectionFolderNode(BetaFolder, null, -5, "Beta"),
            ],
            [],
            SessionTreeSortMode.Manual);

        Equal(0, Folder(result, BetaFolder).Order);
        Equal(1, Folder(result, ZuluFolder).Order);
    }

    private static void RejectsCycles()
    {
        var first = Id(20);
        var second = Id(21);
        var thrown = false;

        try
        {
            _ = new SessionTreeSorter().Sort(
                [
                    new ConnectionFolderNode(first, second, 0, "First"),
                    new ConnectionFolderNode(second, first, 0, "Second"),
                ],
                [],
                SessionTreeSortMode.NameAscending);
        }
        catch (InvalidOperationException)
        {
            thrown = true;
        }

        True(thrown);
    }

    private static IReadOnlyList<ConnectionFolderNode> RootFolders()
    {
        return
        [
            new ConnectionFolderNode(ZuluFolder, null, 0, "Zulu"),
            new ConnectionFolderNode(BetaFolder, null, 1, "Beta"),
        ];
    }

    private static IReadOnlyList<ConnectionProfileNode> RootProfiles()
    {
        return
        [
            new ConnectionProfileNode(
                AlphaProfile,
                null,
                2,
                Name: "Alpha"),
        ];
    }

    private static ConnectionFolderNode Folder(
        SessionTreeSortResult result,
        Guid id)
    {
        return result.Folders.Single(folder => folder.Id == id);
    }

    private static ConnectionProfileNode Profile(
        SessionTreeSortResult result,
        Guid id)
    {
        return result.Profiles.Single(profile => profile.Id == id);
    }

    private static Guid Id(int value)
    {
        return Guid.Parse($"20000000-0000-0000-0000-{value:D12}");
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
