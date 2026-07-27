using NmTputty.Core.Lifecycle;

namespace NmTputty.Core.Tests;

internal static class TerminalPresentationScenarios
{
    public static IReadOnlyList<(string Name, Action Test)> Cases { get; } =
    [
        ("Terminal presentation covers every lifecycle phase", CoversEveryPhase),
        ("Terminal presentation distinguishes active and reconnecting", DistinguishesActiveStates),
        ("Terminal presentation keeps reconnect stages warning", KeepsReconnectStagesWarning),
        ("Terminal presentation retry follows ownership", RetryFollowsOwnership),
        ("Terminal presentation exposes structured failure status", ExposesFailureStatus),
    ];

    public static void RunAll()
    {
        foreach (var (_, test) in Cases)
        {
            test();
        }
    }

    private static void CoversEveryPhase()
    {
        foreach (var phase in Enum.GetValues<TerminalLifecyclePhase>())
        {
            var presentation = TerminalPresentationResolver.Resolve(
                new TerminalLifecycleSnapshot
                {
                    Phase = phase,
                    Ownership = TerminalHostOwnership.Owned,
                });

            True(!string.IsNullOrWhiteSpace(presentation.IconKey));
            True(!string.IsNullOrWhiteSpace(presentation.StatusKey));
        }
    }

    private static void DistinguishesActiveStates()
    {
        var active = Resolve(TerminalLifecyclePhase.Running);
        Equal(TerminalVisualState.Active, active.State);
        Equal(TerminalVisualTone.Success, active.Tone);
        True(!active.IsBusy);

        var reconnecting = Resolve(TerminalLifecyclePhase.Reconnecting);
        Equal(TerminalVisualState.Reconnecting, reconnecting.State);
        Equal(TerminalVisualTone.Warning, reconnecting.Tone);
        True(reconnecting.IsBusy);
    }

    private static void RetryFollowsOwnership()
    {
        var owned = TerminalPresentationResolver.Resolve(
            new TerminalLifecycleSnapshot
            {
                Phase = TerminalLifecyclePhase.Exited,
                Ownership = TerminalHostOwnership.Owned,
            });
        var attached = TerminalPresentationResolver.Resolve(
            new TerminalLifecycleSnapshot
            {
                Phase = TerminalLifecyclePhase.Exited,
                Ownership = TerminalHostOwnership.Attached,
            });

        True(owned.CanRetry);
        True(!attached.CanRetry);
    }

    private static void KeepsReconnectStagesWarning()
    {
        foreach (var phase in new[]
                 {
                     TerminalLifecyclePhase.Starting,
                     TerminalLifecyclePhase.DiscoveringWindow,
                     TerminalLifecyclePhase.Hosting,
                 })
        {
            var presentation = TerminalPresentationResolver.Resolve(
                new TerminalLifecycleSnapshot
                {
                    Phase = phase,
                    Ownership = TerminalHostOwnership.Owned,
                    IsReconnectOperation = true,
                    ReconnectAttempt = 1,
                });

            Equal(TerminalVisualState.Reconnecting, presentation.State);
            Equal(TerminalVisualTone.Warning, presentation.Tone);
            True(presentation.IsBusy);
        }
    }

    private static void ExposesFailureStatus()
    {
        var presentation = TerminalPresentationResolver.Resolve(
            new TerminalLifecycleSnapshot
            {
                Phase = TerminalLifecyclePhase.Failed,
                Ownership = TerminalHostOwnership.Owned,
                Failure = new TerminalLifecycleFailure(
                    TerminalFailureStage.Discovery,
                    TerminalLifecycleFailureCodes.WindowDiscoveryTimedOut,
                    "The terminal window could not be found.",
                    DateTimeOffset.UnixEpoch),
            });

        Equal(TerminalVisualState.Error, presentation.State);
        Equal(TerminalVisualTone.Danger, presentation.Tone);
        Equal("terminal.status.discovery_failed", presentation.StatusKey);
        True(presentation.CanRetry);
    }

    private static TerminalPresentation Resolve(TerminalLifecyclePhase phase)
    {
        return TerminalPresentationResolver.Resolve(
            new TerminalLifecycleSnapshot
            {
                Phase = phase,
                Ownership = TerminalHostOwnership.Owned,
            });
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
