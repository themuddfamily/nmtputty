using NmTputty.Core.Automation;

namespace NmTputty.Core.Tests;

internal static class QuickSendTargetingScenarios
{
    private sealed record Target(string Name, bool Chosen);

    public static void RunAll()
    {
        var alpha = new Target("Alpha", true);
        var beta = new Target("Beta", false);
        var gamma = new Target("Gamma", true);
        Target[] sessions = [alpha, beta, gamma];

        True(QuickSendTargeting.Resolve(QuickSendTargetMode.Selected, sessions, beta, t => t.Chosen).SequenceEqual([beta]),
            "Selected mode did not target only the selected session.");
        True(QuickSendTargeting.Resolve(QuickSendTargetMode.Selected, sessions, null, t => t.Chosen).Count == 0,
            "Selected mode targeted sessions without a selection.");
        True(QuickSendTargeting.Resolve(QuickSendTargetMode.Selected, sessions, new Target("Closed", true), t => t.Chosen).Count == 0,
            "Selected mode targeted a session that is no longer open.");
        True(QuickSendTargeting.Resolve(QuickSendTargetMode.All, sessions, beta, t => t.Chosen).SequenceEqual(sessions),
            "All mode did not target every session in tab order.");
        True(QuickSendTargeting.Resolve(QuickSendTargetMode.Chosen, sessions, beta, t => t.Chosen).SequenceEqual([alpha, gamma]),
            "Chosen mode did not target exactly the chosen sessions.");

        True(!QuickSendTargeting.IsBroadcast(QuickSendTargetMode.Selected) &&
             QuickSendTargeting.IsBroadcast(QuickSendTargetMode.All) &&
             QuickSendTargeting.IsBroadcast(QuickSendTargetMode.Chosen),
            "Broadcast modes were misclassified.");
        True(QuickSendTargeting.DescribeBroadcast(QuickSendTargetMode.Selected, 3) == string.Empty &&
             QuickSendTargeting.DescribeBroadcast(QuickSendTargetMode.All, 3) == "Broadcasting to 3 sessions" &&
             QuickSendTargeting.DescribeBroadcast(QuickSendTargetMode.Chosen, 1) == "Broadcasting to 1 session" &&
             QuickSendTargeting.DescribeBroadcast(QuickSendTargetMode.Chosen, 0).StartsWith("Broadcasting to no sessions", StringComparison.Ordinal),
            "The broadcast banner text is wrong.");
    }

    private static void True(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
