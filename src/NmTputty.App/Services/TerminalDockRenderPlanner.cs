using NmTputty.Core.Models;
using NmTputty.Core.Services;

namespace NmTputty.App.Services;

internal readonly record struct TerminalDockRenderPlan(
    TerminalDockLayoutNode? Layout,
    bool CommitToWorkspace);

internal static class TerminalDockRenderPlanner
{
    public static TerminalDockRenderPlan Create(
        TerminalDockLayoutOperations operations,
        TerminalDockLayoutNode? persistedLayout,
        IReadOnlyList<Guid> currentSessionIds,
        bool restoringOpenSessions)
    {
        ArgumentNullException.ThrowIfNull(operations);
        ArgumentNullException.ThrowIfNull(currentSessionIds);

        return restoringOpenSessions
            ? new TerminalDockRenderPlan(
                operations.CreateBalanced(currentSessionIds),
                false)
            : new TerminalDockRenderPlan(
                operations.Normalize(
                    persistedLayout,
                    currentSessionIds),
                true);
    }
}
