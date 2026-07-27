using NmTputty.Core.Models;
using NmTputty.Core.Services;

namespace NmTputty.Core.Lifecycle;

public enum QuitSessionAction
{
    None,
    CancelPendingOperation,
    CloseOwnedTerminal,
    DetachAttachedTerminal,
    LeaveDetachedTerminal,
}

public sealed record QuitSessionCandidate(
    Guid SessionId,
    TerminalLifecycleSnapshot Lifecycle);

public sealed record QuitSessionDecision(
    Guid SessionId,
    QuitSessionAction Action);

public sealed record ApplicationQuitPlan(
    bool RequiresConfirmation,
    IReadOnlyList<QuitSessionDecision> Decisions)
{
    public int ActionCount =>
        Decisions.Count(decision => decision.Action != QuitSessionAction.None);
}

public sealed class ApplicationQuitPlanner
{
    public ApplicationQuitPlan CreatePlan(
        ShellPreferences? preferences,
        IEnumerable<QuitSessionCandidate> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);

        var normalizedPreferences =
            ShellPreferencesNormalizer.Normalize(preferences);
        var candidateArray = candidates.ToArray();
        ValidateCandidates(candidateArray);

        var decisions = candidateArray
            .Select(candidate => new QuitSessionDecision(
                candidate.SessionId,
                SelectAction(candidate.Lifecycle)))
            .ToArray();
        var openSessionCount = candidateArray.Count(candidate =>
            candidate.Lifecycle.Phase != TerminalLifecyclePhase.Disposed);

        return new ApplicationQuitPlan(
            normalizedPreferences.ConfirmQuitWithOpenSessions &&
            openSessionCount > 0,
            decisions);
    }

    private static QuitSessionAction SelectAction(
        TerminalLifecycleSnapshot lifecycle)
    {
        ArgumentNullException.ThrowIfNull(lifecycle);

        if (lifecycle.Phase is
            TerminalLifecyclePhase.Created or
            TerminalLifecyclePhase.Exited or
            TerminalLifecyclePhase.Failed or
            TerminalLifecyclePhase.Disposing or
            TerminalLifecyclePhase.Disposed)
        {
            return QuitSessionAction.None;
        }

        if (lifecycle.Phase == TerminalLifecyclePhase.Reconnecting)
        {
            return QuitSessionAction.CancelPendingOperation;
        }

        if (lifecycle.Phase == TerminalLifecyclePhase.Detached)
        {
            return lifecycle.Ownership == TerminalHostOwnership.Attached
                ? QuitSessionAction.LeaveDetachedTerminal
                : QuitSessionAction.CloseOwnedTerminal;
        }

        return lifecycle.Ownership switch
        {
            TerminalHostOwnership.Owned =>
                QuitSessionAction.CloseOwnedTerminal,
            TerminalHostOwnership.Attached =>
                QuitSessionAction.DetachAttachedTerminal,
            _ => QuitSessionAction.CancelPendingOperation,
        };
    }

    private static void ValidateCandidates(
        IReadOnlyList<QuitSessionCandidate> candidates)
    {
        var ids = new HashSet<Guid>();
        foreach (var candidate in candidates)
        {
            if (candidate is null)
            {
                throw new InvalidOperationException(
                    "A null quit candidate was supplied.");
            }

            if (candidate.SessionId == Guid.Empty)
            {
                throw new InvalidOperationException(
                    "A quit candidate requires a non-empty session ID.");
            }

            ArgumentNullException.ThrowIfNull(candidate.Lifecycle);
            if (!ids.Add(candidate.SessionId))
            {
                throw new InvalidOperationException(
                    $"Duplicate quit candidate '{candidate.SessionId}'.");
            }
        }
    }
}
