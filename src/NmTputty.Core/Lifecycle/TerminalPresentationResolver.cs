namespace NmTputty.Core.Lifecycle;

public enum TerminalVisualState
{
    Idle,
    Connecting,
    Active,
    Reconnecting,
    Detached,
    Inactive,
    Error,
    Closing,
    Closed,
}

public enum TerminalVisualTone
{
    Neutral,
    Accent,
    Success,
    Warning,
    Danger,
    Muted,
}

public sealed record TerminalPresentation(
    TerminalVisualState State,
    TerminalVisualTone Tone,
    string IconKey,
    string StatusKey,
    bool IsBusy,
    bool CanRetry);

public static class TerminalPresentationResolver
{
    public static TerminalPresentation Resolve(
        TerminalLifecycleSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        if (snapshot.IsReconnectOperation &&
            snapshot.Phase is
                TerminalLifecyclePhase.Starting or
                TerminalLifecyclePhase.DiscoveringWindow or
                TerminalLifecyclePhase.Hosting)
        {
            return Presentation(
                TerminalVisualState.Reconnecting,
                TerminalVisualTone.Warning,
                "terminal.reconnecting",
                "terminal.status.reconnecting",
                isBusy: true);
        }

        return snapshot.Phase switch
        {
            TerminalLifecyclePhase.Created => Presentation(
                TerminalVisualState.Idle,
                TerminalVisualTone.Neutral,
                "terminal.idle",
                "terminal.status.idle"),
            TerminalLifecyclePhase.Starting => Presentation(
                TerminalVisualState.Connecting,
                TerminalVisualTone.Accent,
                "terminal.connecting",
                "terminal.status.starting",
                isBusy: true),
            TerminalLifecyclePhase.DiscoveringWindow => Presentation(
                TerminalVisualState.Connecting,
                TerminalVisualTone.Accent,
                "terminal.connecting",
                "terminal.status.discovering_window",
                isBusy: true),
            TerminalLifecyclePhase.Hosting => Presentation(
                TerminalVisualState.Connecting,
                TerminalVisualTone.Accent,
                "terminal.connecting",
                "terminal.status.hosting",
                isBusy: true),
            TerminalLifecyclePhase.Running => Presentation(
                TerminalVisualState.Active,
                TerminalVisualTone.Success,
                "terminal.active",
                "terminal.status.running"),
            TerminalLifecyclePhase.Reconnecting => Presentation(
                TerminalVisualState.Reconnecting,
                TerminalVisualTone.Warning,
                "terminal.reconnecting",
                "terminal.status.reconnecting",
                isBusy: true),
            TerminalLifecyclePhase.Detached => Presentation(
                TerminalVisualState.Detached,
                TerminalVisualTone.Neutral,
                "terminal.detached",
                "terminal.status.detached"),
            TerminalLifecyclePhase.Exited => Presentation(
                TerminalVisualState.Inactive,
                TerminalVisualTone.Muted,
                "terminal.inactive",
                "terminal.status.exited",
                canRetry: snapshot.Ownership == TerminalHostOwnership.Owned),
            TerminalLifecyclePhase.Failed => Presentation(
                TerminalVisualState.Error,
                TerminalVisualTone.Danger,
                "terminal.error",
                StatusForFailure(snapshot.Failure),
                canRetry: snapshot.Ownership == TerminalHostOwnership.Owned),
            TerminalLifecyclePhase.Disposing => Presentation(
                TerminalVisualState.Closing,
                TerminalVisualTone.Muted,
                "terminal.closing",
                "terminal.status.closing",
                isBusy: true),
            TerminalLifecyclePhase.Disposed => Presentation(
                TerminalVisualState.Closed,
                TerminalVisualTone.Muted,
                "terminal.closed",
                "terminal.status.closed"),
            _ => throw new ArgumentOutOfRangeException(
                nameof(snapshot),
                $"Unknown lifecycle phase '{snapshot.Phase}'."),
        };
    }

    private static TerminalPresentation Presentation(
        TerminalVisualState state,
        TerminalVisualTone tone,
        string iconKey,
        string statusKey,
        bool isBusy = false,
        bool canRetry = false)
    {
        return new TerminalPresentation(
            state,
            tone,
            iconKey,
            statusKey,
            isBusy,
            canRetry);
    }

    private static string StatusForFailure(
        TerminalLifecycleFailure? failure)
    {
        return failure?.Stage switch
        {
            TerminalFailureStage.Validation =>
                "terminal.status.configuration_failed",
            TerminalFailureStage.Launch =>
                "terminal.status.launch_failed",
            TerminalFailureStage.Discovery =>
                "terminal.status.discovery_failed",
            TerminalFailureStage.Hosting =>
                "terminal.status.hosting_failed",
            TerminalFailureStage.Runtime =>
                "terminal.status.runtime_failed",
            TerminalFailureStage.Cleanup =>
                "terminal.status.cleanup_failed",
            _ => "terminal.status.failed",
        };
    }
}
