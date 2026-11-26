namespace NmTputty.Core.Models;

public enum ToolPaneMode { Pinned, AutoHide, Floating }
public enum ToolPaneDock { Left, Right, Bottom }

public sealed record ToolPanePreferences
{
    public bool IsVisible { get; init; } = true;
    public ToolPaneMode Mode { get; init; }
    public ToolPaneDock Dock { get; init; } = ToolPaneDock.Right;
    public double Width { get; init; } = 320;
    public double Height { get; init; } = 400;

    public static ToolPanePreferences Normalize(ToolPanePreferences state) => state with
    {
        Mode = Enum.IsDefined(state.Mode) ? state.Mode : ToolPaneMode.Pinned,
        Dock = Enum.IsDefined(state.Dock) ? state.Dock : ToolPaneDock.Right,
        Width = double.IsFinite(state.Width) ? Math.Clamp(state.Width, 220, 720) : 320,
        Height = double.IsFinite(state.Height) ? Math.Clamp(state.Height, 180, 900) : 400
    };
}
