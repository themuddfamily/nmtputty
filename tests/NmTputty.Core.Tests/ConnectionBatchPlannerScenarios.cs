using NmTputty.Core.Sessions;

namespace NmTputty.Core.Tests;

internal static class ConnectionBatchPlannerScenarios
{
    private static readonly Guid RootA = Id(1);
    private static readonly Guid RootB = Id(2);
    private static readonly Guid ChildA = Id(3);
    private static readonly Guid RootProfile = Id(10);
    private static readonly Guid RootBProfile = Id(11);
    private static readonly Guid RootAProfile = Id(12);
    private static readonly Guid ChildAProfile = Id(13);
    private static readonly Guid DisabledProfile = Id(14);

    public static IReadOnlyList<(string Name, Action Test)> Cases { get; } =
    [
        ("Connection batch expands folders in tree order", ExpandsFolderInTreeOrder),
        ("Connection batch expands deeply nested folders", ExpandsDeeplyNestedFolder),
        ("Connection batch deduplicates overlapping selection", DeduplicatesSelection),
        ("Connection batch enforces its target limit", EnforcesTargetLimit),
        ("Connection batch rejects malformed folder graphs", RejectsMalformedGraph),
        ("Connection batch rejects unknown selections", RejectsUnknownSelection),
    ];

    public static void RunAll()
    {
        foreach (var (_, test) in Cases)
        {
            test();
        }
    }

    private static void ExpandsFolderInTreeOrder()
    {
        var plan = new ConnectionBatchPlanner().Plan(
            Folders(),
            Profiles(),
            [RootProfile],
            [RootA]);

        SequenceEqual(
            [RootProfile, ChildAProfile, RootAProfile],
            plan.ProfileIds);
        SequenceEqual([DisabledProfile], plan.SkippedDisabledProfileIds);
    }

    private static void ExpandsDeeplyNestedFolder()
    {
        var root = Id(30);
        var child = Id(31);
        var grandchild = Id(32);
        var rootProfile = Id(40);
        var childProfile = Id(41);
        var deepProfile = Id(42);
        var disabledDeepProfile = Id(43);
        var folders = new[]
        {
            new ConnectionFolderNode(root, null, 0),
            new ConnectionFolderNode(child, root, 0),
            new ConnectionFolderNode(grandchild, child, 0),
        };
        var profiles = new[]
        {
            new ConnectionProfileNode(rootProfile, root, 2),
            new ConnectionProfileNode(childProfile, child, 1),
            new ConnectionProfileNode(deepProfile, grandchild, 0),
            new ConnectionProfileNode(
                disabledDeepProfile,
                grandchild,
                1,
                Enabled: false),
        };

        var rootPlan = new ConnectionBatchPlanner().Plan(
            folders,
            profiles,
            [],
            [root]);
        SequenceEqual(
            [deepProfile, childProfile, rootProfile],
            rootPlan.ProfileIds);
        SequenceEqual(
            [disabledDeepProfile],
            rootPlan.SkippedDisabledProfileIds);

        var childPlan = new ConnectionBatchPlanner().Plan(
            folders,
            profiles,
            [],
            [child]);
        SequenceEqual(
            [deepProfile, childProfile],
            childPlan.ProfileIds);
        SequenceEqual(
            [disabledDeepProfile],
            childPlan.SkippedDisabledProfileIds);
    }

    private static void DeduplicatesSelection()
    {
        var plan = new ConnectionBatchPlanner().Plan(
            Folders(),
            Profiles(),
            [RootAProfile, ChildAProfile],
            [RootA, ChildA]);

        SequenceEqual(
            [ChildAProfile, RootAProfile],
            plan.ProfileIds);
        Equal(2, plan.ProfileIds.Distinct().Count());
    }

    private static void EnforcesTargetLimit()
    {
        var planner = new ConnectionBatchPlanner(maximumTargets: 1);
        var thrown = false;

        try
        {
            _ = planner.Plan(
                Folders(),
                Profiles(),
                [RootProfile, RootBProfile],
                []);
        }
        catch (ConnectionBatchLimitExceededException exception)
        {
            thrown = true;
            Equal(2, exception.RequestedCount);
            Equal(1, exception.MaximumCount);
        }

        True(thrown);
    }

    private static void RejectsMalformedGraph()
    {
        var first = Id(20);
        var second = Id(21);
        var thrown = false;

        try
        {
            _ = new ConnectionBatchPlanner().Plan(
                [
                    new ConnectionFolderNode(first, second, 0),
                    new ConnectionFolderNode(second, first, 0),
                ],
                [],
                [],
                []);
        }
        catch (InvalidOperationException exception)
        {
            thrown = exception.Message.Contains(
                "cycle",
                StringComparison.OrdinalIgnoreCase);
        }

        True(thrown);
    }

    private static void RejectsUnknownSelection()
    {
        var thrown = false;

        try
        {
            _ = new ConnectionBatchPlanner().Plan(
                Folders(),
                Profiles(),
                [Id(99)],
                []);
        }
        catch (KeyNotFoundException)
        {
            thrown = true;
        }

        True(thrown);
    }

    private static IReadOnlyList<ConnectionFolderNode> Folders()
    {
        return
        [
            new ConnectionFolderNode(RootA, null, 2),
            new ConnectionFolderNode(RootB, null, 1),
            new ConnectionFolderNode(ChildA, RootA, 0),
        ];
    }

    private static IReadOnlyList<ConnectionProfileNode> Profiles()
    {
        return
        [
            new ConnectionProfileNode(RootProfile, null, 0),
            new ConnectionProfileNode(RootBProfile, RootB, 0),
            new ConnectionProfileNode(RootAProfile, RootA, 1),
            new ConnectionProfileNode(ChildAProfile, ChildA, 0),
            new ConnectionProfileNode(DisabledProfile, RootA, 2, Enabled: false),
        ];
    }

    private static Guid Id(int value)
    {
        return Guid.Parse($"00000000-0000-0000-0000-{value:D12}");
    }

    private static void SequenceEqual(
        IReadOnlyList<Guid> expected,
        IReadOnlyList<Guid> actual)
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

    private static void True(bool condition)
    {
        if (!condition)
        {
            throw new InvalidOperationException("Expected condition to be true.");
        }
    }
}
