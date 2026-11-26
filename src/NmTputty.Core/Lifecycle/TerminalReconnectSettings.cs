using NmTputty.Core.Models;

namespace NmTputty.Core.Lifecycle;

public static class TerminalReconnectSettings
{
    public static TerminalExitPolicy ExitPolicy(WorkspaceSettings settings, ConnectionProfile profile, bool canRelaunch) => new()
    {
        NormalExit = settings.CloseTabsOnNormalExit ? TerminalExitAction.CloseTab : TerminalExitAction.LeaveTab,
        UnexpectedExit = canRelaunch && (settings.GlobalAutoReconnect || profile.AutoReconnect)
            ? TerminalExitAction.Reconnect
            : settings.CloseTabsOnUnexpectedExit ? TerminalExitAction.CloseTab : TerminalExitAction.LeaveTab,
    };

    public static TerminalReconnectPolicy ForProfile(WorkspaceSettings settings, ConnectionProfile profile, bool canRelaunch)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(profile);
        var fixedInterval = settings.GlobalAutoReconnect;
        var seconds = fixedInterval ? settings.GlobalReconnectIntervalSeconds : settings.ReconnectInitialDelaySeconds;
        seconds = double.IsFinite(seconds) ? Math.Clamp(seconds, 0.25, fixedInterval ? 3600 : 60) : fixedInterval ? 30 : 2;
        return new TerminalReconnectPolicy
        {
            Enabled = canRelaunch && (fixedInterval || profile.AutoReconnect),
            MaxAttempts = Math.Clamp(settings.ReconnectMaxAttempts, 1, 20),
            InitialDelay = TimeSpan.FromSeconds(seconds),
            MaximumDelay = fixedInterval ? TimeSpan.FromSeconds(seconds) : TimeSpan.FromMinutes(5),
            BackoffFactor = fixedInterval ? 1 : 2,
        }.Validate();
    }
}
