using NmTputty.Core.Models;

namespace NmTputty.Core.Services;

public static class WorkspaceLayoutPersistence
{
    public static WorkspaceDocument SnapshotForSave(WorkspaceDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.Settings.SaveProgramLayout) return document;
        var defaults = new WorkspaceSettings();
        var settings = document.Settings.Copy();
        settings.TerminalLayout = defaults.TerminalLayout;
        settings.TerminalPaneLayouts = [];
        settings.WindowLeft = null;
        settings.WindowTop = null;
        settings.WindowWidth = defaults.WindowWidth;
        settings.WindowHeight = defaults.WindowHeight;
        settings.IsWindowMaximized = false;
        settings.ServerTreeWidth = defaults.ServerTreeWidth;
        var shellDefaults = new ShellPreferences();
        return new WorkspaceDocument
        {
            SchemaVersion = document.SchemaVersion,
            Settings = settings,
            Profiles = document.Profiles,
            Folders = document.Folders,
            PendingCredentialDeletionProfileIds = document.PendingCredentialDeletionProfileIds,
            OpenProfileIds = document.OpenProfileIds,
            OpenSessions = document.OpenSessions,
            RecentConnections = document.RecentConnections,
            ActiveSessionId = document.ActiveSessionId,
            DockLayout = null,
            ShellPreferences = document.ShellPreferences with
            {
                WindowPlacement = null,
                SidebarWidth = shellDefaults.SidebarWidth,
                SidebarPlacement = shellDefaults.SidebarPlacement,
                ServerToolPane = null,
                SessionsToolPane = document.ShellPreferences.SessionsToolPane with { Mode = ToolPaneMode.Pinned, Dock = ToolPaneDock.Right, Width = 320, Height = 400 },
            },
        };
    }
}
