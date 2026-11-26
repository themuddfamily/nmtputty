using NmTputty.Core.Commands;

namespace NmTputty.Core.Models;

public enum SidebarPlacement
{
    Left,
    Right,
}

public enum SessionTabPlacement
{
    Top,
    Bottom,
}

public enum SessionTreeSortPreference
{
    Manual,
    NameAscending,
    NameDescending,
}

public sealed record SavedWindowPlacement
{
    public double Left { get; init; }

    public double Top { get; init; }

    public double Width { get; init; } = 1200;

    public double Height { get; init; } = 760;

    public bool IsMaximized { get; init; }

    public string? MonitorId { get; init; }
}

public sealed record ShellPreferences
{
    public bool ShowStartPage { get; init; } = true;

    public bool ShowToolbar { get; init; } = true;

    public IReadOnlyList<string> ToolbarCommandIds { get; init; } =
        ToolbarCommandDefaults.Create();

    public bool ShowMainMenu { get; init; } = true;

    public bool ShowSessionNavigator { get; init; } = true;

    /// <summary>
    /// Shows the Quick Send bar below the terminals. Added in workspace
    /// schema 13; earlier workspaces load with the bar hidden.
    /// </summary>
    public bool ShowSendBar { get; init; }

    public bool ShowSidebar { get; init; } = true;

    public SidebarPlacement SidebarPlacement { get; init; } = SidebarPlacement.Left;

    public double SidebarWidth { get; init; } = 320;

    public ToolPanePreferences? ServerToolPane { get; init; }

    public ToolPanePreferences SessionsToolPane { get; init; } = new() { IsVisible = false };

    public bool ShowTabCloseButtons { get; init; } = true;

    public SessionTabPlacement TabPlacement { get; init; }

    public bool ConfirmQuitWithOpenSessions { get; init; } = true;

    public SessionTreeSortPreference TreeSort { get; init; } =
        SessionTreeSortPreference.NameAscending;

    public bool SortFoldersFirst { get; init; } = true;

    public IReadOnlyList<Guid> ManualTreeItemOrder { get; init; } = [];

    public IReadOnlyList<Guid> ExpandedFolderIds { get; init; } = [];

    public SavedWindowPlacement? WindowPlacement { get; init; }
}

public sealed record DisplayWorkArea(
    string Id,
    double Left,
    double Top,
    double Width,
    double Height,
    bool IsPrimary = false);
