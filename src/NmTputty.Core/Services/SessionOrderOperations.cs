namespace NmTputty.Core.Services;

public enum SessionMoveDirection
{
    Earlier,
    Later,
}

public readonly record struct SessionMovePlan(
    int SourceIndex,
    int DestinationIndex)
{
    public bool ChangesOrder => SourceIndex != DestinationIndex;
}

public sealed class SessionOrderOperations
{
    public SessionMovePlan PlanDrop(
        int sessionCount,
        int sourceIndex,
        int insertionIndex)
    {
        ValidateSessionIndex(sessionCount, sourceIndex);
        if (insertionIndex < 0 || insertionIndex > sessionCount)
        {
            throw new ArgumentOutOfRangeException(
                nameof(insertionIndex),
                "The insertion index must identify a boundary in the session strip.");
        }

        var destinationIndex = sourceIndex < insertionIndex
            ? insertionIndex - 1
            : insertionIndex;
        return new SessionMovePlan(
            sourceIndex,
            Math.Clamp(destinationIndex, 0, sessionCount - 1));
    }

    public SessionMovePlan PlanAdjacent(
        int sessionCount,
        int sourceIndex,
        SessionMoveDirection direction)
    {
        ValidateSessionIndex(sessionCount, sourceIndex);
        if (!Enum.IsDefined(direction))
        {
            throw new ArgumentOutOfRangeException(nameof(direction));
        }

        var offset = direction == SessionMoveDirection.Earlier ? -1 : 1;
        return new SessionMovePlan(
            sourceIndex,
            Math.Clamp(sourceIndex + offset, 0, sessionCount - 1));
    }

    public bool CanMove(
        int sessionCount,
        int sourceIndex,
        SessionMoveDirection direction)
    {
        return PlanAdjacent(
            sessionCount,
            sourceIndex,
            direction).ChangesOrder;
    }

    private static void ValidateSessionIndex(
        int sessionCount,
        int sessionIndex)
    {
        if (sessionCount <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(sessionCount),
                "At least one session is required.");
        }

        if (sessionIndex < 0 || sessionIndex >= sessionCount)
        {
            throw new ArgumentOutOfRangeException(
                nameof(sessionIndex),
                "The session index is outside the current session strip.");
        }
    }
}
