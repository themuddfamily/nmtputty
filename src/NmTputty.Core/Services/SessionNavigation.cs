namespace NmTputty.Core.Services;

/// <summary>Index arithmetic for cycling through open session tabs.</summary>
public static class SessionNavigation
{
    /// <summary>
    /// The tab index selected after moving <paramref name="offset"/> tabs from
    /// the current selection, wrapping at either end. With no selection the
    /// first tab is treated as current. Returns <see langword="null"/> when
    /// there are no tabs.
    /// </summary>
    public static int? Cycle(int sessionCount, int selectedIndex, int offset)
    {
        if (sessionCount <= 0)
        {
            return null;
        }

        var current = Math.Clamp(selectedIndex, 0, sessionCount - 1);
        var next = (current + offset) % sessionCount;
        return next < 0 ? next + sessionCount : next;
    }
}
