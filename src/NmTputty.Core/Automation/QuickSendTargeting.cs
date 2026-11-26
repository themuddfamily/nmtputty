namespace NmTputty.Core.Automation;

/// <summary>Who Quick Send (and the Send bar keypad) delivers to.</summary>
public enum QuickSendTargetMode
{
    /// <summary>Only the selected session.</summary>
    Selected,

    /// <summary>Every open session (broadcast).</summary>
    All,

    /// <summary>The sessions chosen as broadcast targets (broadcast).</summary>
    Chosen,
}

public static class QuickSendTargeting
{
    public static bool IsBroadcast(QuickSendTargetMode mode) =>
        mode is QuickSendTargetMode.All or QuickSendTargetMode.Chosen;

    /// <summary>
    /// Resolves the sessions a Quick Send would address, in tab order.
    /// </summary>
    public static IReadOnlyList<T> Resolve<T>(
        QuickSendTargetMode mode,
        IReadOnlyList<T> sessions,
        T? selected,
        Func<T, bool> isChosen)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(sessions);
        ArgumentNullException.ThrowIfNull(isChosen);
        return mode switch
        {
            QuickSendTargetMode.All => sessions.ToArray(),
            QuickSendTargetMode.Chosen => sessions.Where(isChosen).ToArray(),
            _ => selected is not null && sessions.Contains(selected)
                ? [selected]
                : [],
        };
    }

    /// <summary>Banner text for a broadcast, or empty when not broadcasting.</summary>
    public static string DescribeBroadcast(QuickSendTargetMode mode, int targetCount)
    {
        if (!IsBroadcast(mode))
        {
            return string.Empty;
        }

        return targetCount switch
        {
            0 => "Broadcasting to no sessions — choose at least one target",
            1 => "Broadcasting to 1 session",
            _ => $"Broadcasting to {targetCount} sessions",
        };
    }
}
