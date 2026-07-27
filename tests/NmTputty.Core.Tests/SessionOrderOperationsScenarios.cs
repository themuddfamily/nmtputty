using NmTputty.Core.Services;

namespace NmTputty.Core.Tests;

internal static class SessionOrderOperationsScenarios
{
    public static IReadOnlyList<(string Name, Action Test)> Cases { get; } =
    [
        ("Session drop planning handles every strip boundary", PlansDrops),
        ("Session adjacent moves stop at strip boundaries", PlansAdjacentMoves),
        ("Session ordering rejects stale indices", RejectsInvalidIndices),
    ];

    public static void RunAll()
    {
        foreach (var (_, test) in Cases)
        {
            test();
        }
    }

    private static void PlansDrops()
    {
        var operations = new SessionOrderOperations();

        Equal(
            new SessionMovePlan(0, 2),
            operations.PlanDrop(3, 0, 3));
        Equal(
            new SessionMovePlan(2, 0),
            operations.PlanDrop(3, 2, 0));
        Equal(
            new SessionMovePlan(1, 1),
            operations.PlanDrop(3, 1, 1));
        Equal(
            new SessionMovePlan(1, 1),
            operations.PlanDrop(3, 1, 2));
        Equal(
            new SessionMovePlan(1, 2),
            operations.PlanDrop(3, 1, 3));
        Equal(
            new SessionMovePlan(1, 0),
            operations.PlanDrop(3, 1, 0));
    }

    private static void PlansAdjacentMoves()
    {
        var operations = new SessionOrderOperations();

        Equal(
            new SessionMovePlan(1, 0),
            operations.PlanAdjacent(
                3,
                1,
                SessionMoveDirection.Earlier));
        Equal(
            new SessionMovePlan(1, 2),
            operations.PlanAdjacent(
                3,
                1,
                SessionMoveDirection.Later));
        True(!operations.CanMove(
            3,
            0,
            SessionMoveDirection.Earlier));
        True(!operations.CanMove(
            3,
            2,
            SessionMoveDirection.Later));
        True(operations.CanMove(
            3,
            1,
            SessionMoveDirection.Earlier));
    }

    private static void RejectsInvalidIndices()
    {
        var operations = new SessionOrderOperations();

        True(Throws<ArgumentOutOfRangeException>(
            () => operations.PlanDrop(0, 0, 0)));
        True(Throws<ArgumentOutOfRangeException>(
            () => operations.PlanDrop(3, -1, 0)));
        True(Throws<ArgumentOutOfRangeException>(
            () => operations.PlanDrop(3, 3, 0)));
        True(Throws<ArgumentOutOfRangeException>(
            () => operations.PlanDrop(3, 0, 4)));
        True(Throws<ArgumentOutOfRangeException>(
            () => operations.PlanAdjacent(
                3,
                0,
                (SessionMoveDirection)99)));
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
