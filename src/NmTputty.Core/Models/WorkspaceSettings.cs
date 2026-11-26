namespace NmTputty.Core.Models;

using NmTputty.Core.Services;

public sealed class WorkspaceSettings
{
    public string PuttyPath { get; set; } = string.Empty;

    public Dictionary<string, string> TerminalBackendPaths { get; set; } = [];

    public string Theme { get; set; } = "System";

    public bool ConfirmBeforeClosingSessions { get; set; } = true;

    public bool RestoreOpenSessions { get; set; }

    public bool SaveProgramLayout { get; set; } = true;

    public bool CloseTabsOnNormalExit { get; set; }

    public bool CloseTabsOnUnexpectedExit { get; set; }

    public bool FollowTerminalWindowTitle { get; set; }

    public int ReconnectMaxAttempts { get; set; } = 3;

    public double ReconnectInitialDelaySeconds { get; set; } = 2;

    public bool GlobalAutoReconnect { get; set; }

    public double GlobalReconnectIntervalSeconds { get; set; } = 30;

    public TerminalLayoutMode TerminalLayout { get; set; } = TerminalLayoutMode.Single;

    public Dictionary<TerminalLayoutMode, TerminalPaneLayout> TerminalPaneLayouts { get; set; } = [];

    public double? WindowLeft { get; set; }

    public double? WindowTop { get; set; }

    public double WindowWidth { get; set; } = 1240;

    public double WindowHeight { get; set; } = 780;

    public bool IsWindowMaximized { get; set; }

    public bool ShowServerTree { get; set; } = true;

    public double ServerTreeWidth { get; set; } = 320;

    public Dictionary<HotkeyAction, string> Hotkeys { get; set; } = HotkeyDefaults.Create();

    public ThemePalette CustomTheme { get; set; } = new();

    public WorkspaceSettings Copy()
    {
        return new WorkspaceSettings
        {
            PuttyPath = PuttyPath,
            TerminalBackendPaths = TerminalBackendPaths?.ToDictionary(
                pair => pair.Key,
                pair => pair.Value,
                StringComparer.OrdinalIgnoreCase) ?? [],
            Theme = Theme,
            ConfirmBeforeClosingSessions = ConfirmBeforeClosingSessions,
            RestoreOpenSessions = RestoreOpenSessions,
            SaveProgramLayout = SaveProgramLayout,
            CloseTabsOnNormalExit = CloseTabsOnNormalExit,
            CloseTabsOnUnexpectedExit = CloseTabsOnUnexpectedExit,
            FollowTerminalWindowTitle = FollowTerminalWindowTitle,
            ReconnectMaxAttempts = ReconnectMaxAttempts,
            ReconnectInitialDelaySeconds = ReconnectInitialDelaySeconds,
            GlobalAutoReconnect = GlobalAutoReconnect,
            GlobalReconnectIntervalSeconds = GlobalReconnectIntervalSeconds,
            TerminalLayout = TerminalLayout,
            TerminalPaneLayouts = TerminalPaneLayouts?.ToDictionary(
                pair => pair.Key,
                pair => pair.Value.Copy()) ?? [],
            WindowLeft = WindowLeft,
            WindowTop = WindowTop,
            WindowWidth = WindowWidth,
            WindowHeight = WindowHeight,
            IsWindowMaximized = IsWindowMaximized,
            ShowServerTree = ShowServerTree,
            ServerTreeWidth = ServerTreeWidth,
            Hotkeys = Hotkeys?.ToDictionary(
                pair => pair.Key,
                pair => pair.Value) ?? HotkeyDefaults.Create(),
            CustomTheme = CustomTheme?.Copy() ?? new ThemePalette(),
        };
    }
}
