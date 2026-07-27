using NmTputty.Core.Lifecycle;
using NmTputty.Core.Models;

namespace NmTputty.Core.Tests;

internal static class ApplicationQuitPlannerScenarios
{
    public static IReadOnlyList<(string Name, Action Test)> Cases { get; } =
    [
        ("Quit planner preserves terminal ownership", PreservesOwnership),
        ("Quit planner follows confirmation preference", FollowsConfirmationPreference),
        ("Quit planner rejects duplicate sessions", RejectsDuplicates),
    ];

    public static void RunAll()
    {
        foreach (var (_, test) in Cases)
        {
            test();
        }
    }

    private static void PreservesOwnership()
    {
        var candidates = new[]
        {
            Candidate(1, TerminalLifecyclePhase.Running, TerminalHostOwnership.Owned),
            Candidate(2, TerminalLifecyclePhase.Running, TerminalHostOwnership.Attached),
            Candidate(3, TerminalLifecyclePhase.Detached, TerminalHostOwnership.Attached),
            Candidate(4, TerminalLifecyclePhase.Reconnecting, TerminalHostOwnership.Owned),
            Candidate(5, TerminalLifecyclePhase.Exited, TerminalHostOwnership.Owned),
        };

        var plan = new ApplicationQuitPlanner().CreatePlan(
            new ShellPreferences(),
            candidates);

        True(plan.RequiresConfirmation);
        Equal(4, plan.ActionCount);
        Equal(QuitSessionAction.CloseOwnedTerminal, plan.Decisions[0].Action);
        Equal(QuitSessionAction.DetachAttachedTerminal, plan.Decisions[1].Action);
        Equal(QuitSessionAction.LeaveDetachedTerminal, plan.Decisions[2].Action);
        Equal(QuitSessionAction.CancelPendingOperation, plan.Decisions[3].Action);
        Equal(QuitSessionAction.None, plan.Decisions[4].Action);
    }

    private static void FollowsConfirmationPreference()
    {
        var plan = new ApplicationQuitPlanner().CreatePlan(
            new ShellPreferences
            {
                ConfirmQuitWithOpenSessions = false,
            },
            [Candidate(1, TerminalLifecyclePhase.Running, TerminalHostOwnership.Owned)]);

        True(!plan.RequiresConfirmation);

        var emptyPlan = new ApplicationQuitPlanner().CreatePlan(
            new ShellPreferences(),
            Array.Empty<QuitSessionCandidate>());
        True(!emptyPlan.RequiresConfirmation);
        Equal(0, emptyPlan.ActionCount);
    }

    private static void RejectsDuplicates()
    {
        var duplicateId = Id(1);
        var lifecycle = new TerminalLifecycleSnapshot
        {
            Phase = TerminalLifecyclePhase.Running,
            Ownership = TerminalHostOwnership.Owned,
        };
        var thrown = false;

        try
        {
            _ = new ApplicationQuitPlanner().CreatePlan(
                new ShellPreferences(),
                [
                    new QuitSessionCandidate(duplicateId, lifecycle),
                    new QuitSessionCandidate(duplicateId, lifecycle),
                ]);
        }
        catch (InvalidOperationException)
        {
            thrown = true;
        }

        True(thrown);
    }

    private static QuitSessionCandidate Candidate(
        int id,
        TerminalLifecyclePhase phase,
        TerminalHostOwnership ownership)
    {
        return new QuitSessionCandidate(
            Id(id),
            new TerminalLifecycleSnapshot
            {
                Phase = phase,
                Ownership = ownership,
            });
    }

    private static Guid Id(int value)
    {
        return Guid.Parse($"30000000-0000-0000-0000-{value:D12}");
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
