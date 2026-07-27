using NmTputty.Core.Models;
using NmTputty.Core.Services;

namespace NmTputty.Core.Tests;

internal static class ConnectionTreeMoveDestinationScenarios
{
    public static void RunAll()
    {
        ProfileDestinationsUsePathsAndExcludeCurrentParent();
        FolderDestinationsExcludeCurrentParentAndDescendants();
        RootFolderWithoutAlternativeHasNoDestination();
        MissingSourcesAreRejected();
        InvalidFolderGraphsAreRejected();
    }

    private static void
        ProfileDestinationsUsePathsAndExcludeCurrentParent()
    {
        var sourceFolder = new ConnectionFolder { Name = "Source" };
        var target = new ConnectionFolder { Name = "Target" };
        var nested = new ConnectionFolder
        {
            Name = "Nested",
            ParentId = target.Id,
        };
        var profile = new ConnectionProfile
        {
            Name = "Server",
            Host = "server.example.test",
            FolderId = sourceFolder.Id,
        };

        var destinations = new ConnectionTreeOperations()
            .GetProfileMoveDestinations(
                profile.Id,
                [profile],
                [sourceFolder, target, nested]);

        Equal(
            new[]
            {
                (FolderId: (Guid?)null, Name: "Top level"),
                (FolderId: (Guid?)target.Id, Name: "Target"),
                (FolderId: (Guid?)nested.Id, Name: "Target / Nested"),
            },
            destinations
                .Select(destination =>
                    (destination.FolderId, destination.DisplayName))
                .ToArray());
    }

    private static void
        FolderDestinationsExcludeCurrentParentAndDescendants()
    {
        var currentParent = new ConnectionFolder { Name = "Current" };
        var source = new ConnectionFolder
        {
            Name = "Moving",
            ParentId = currentParent.Id,
        };
        var descendant = new ConnectionFolder
        {
            Name = "Child",
            ParentId = source.Id,
        };
        var target = new ConnectionFolder { Name = "Target" };
        var nestedTarget = new ConnectionFolder
        {
            Name = "Nested",
            ParentId = target.Id,
        };

        var destinations = new ConnectionTreeOperations()
            .GetFolderMoveDestinations(
                source.Id,
                [
                    currentParent,
                    source,
                    descendant,
                    target,
                    nestedTarget,
                ]);

        Equal(
            new[]
            {
                (FolderId: (Guid?)null, Name: "Top level"),
                (FolderId: (Guid?)target.Id, Name: "Target"),
                (FolderId: (Guid?)nestedTarget.Id, Name: "Target / Nested"),
            },
            destinations
                .Select(destination =>
                    (destination.FolderId, destination.DisplayName))
                .ToArray());
    }

    private static void RootFolderWithoutAlternativeHasNoDestination()
    {
        var source = new ConnectionFolder { Name = "Moving" };
        var descendant = new ConnectionFolder
        {
            Name = "Child",
            ParentId = source.Id,
        };

        var destinations = new ConnectionTreeOperations()
            .GetFolderMoveDestinations(
                source.Id,
                [source, descendant]);

        True(
            destinations.Count == 0,
            "A root folder offered itself, its descendant, or its current root.");
    }

    private static void MissingSourcesAreRejected()
    {
        var operations = new ConnectionTreeOperations();

        True(
            Throws<InvalidOperationException>(() =>
                operations.GetFolderMoveDestinations(
                    Guid.NewGuid(),
                    [])),
            "A missing folder source was accepted.");
        True(
            Throws<InvalidOperationException>(() =>
                operations.GetProfileMoveDestinations(
                    Guid.NewGuid(),
                    [],
                    [])),
            "A missing profile source was accepted.");
    }

    private static void InvalidFolderGraphsAreRejected()
    {
        var first = new ConnectionFolder { Name = "First" };
        var second = new ConnectionFolder
        {
            Name = "Second",
            ParentId = first.Id,
        };
        first.ParentId = second.Id;
        var profile = new ConnectionProfile
        {
            Name = "Server",
            Host = "server.example.test",
        };

        True(
            Throws<InvalidOperationException>(() =>
                new ConnectionTreeOperations()
                    .GetProfileMoveDestinations(
                        profile.Id,
                        [profile],
                        [first, second])),
            "A cyclic destination hierarchy was accepted.");

        var orphan = new ConnectionFolder
        {
            Name = "Orphan",
            ParentId = Guid.NewGuid(),
        };
        True(
            Throws<InvalidOperationException>(() =>
                new ConnectionTreeOperations()
                    .GetProfileMoveDestinations(
                        profile.Id,
                        [profile],
                        [orphan])),
            "A destination hierarchy with a missing parent was accepted.");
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

    private static void Equal<T>(
        IReadOnlyList<T> expected,
        IReadOnlyList<T> actual)
    {
        if (!expected.SequenceEqual(actual))
        {
            throw new InvalidOperationException(
                $"Expected [{string.Join(", ", expected)}], but received " +
                $"[{string.Join(", ", actual)}].");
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
