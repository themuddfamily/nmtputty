namespace NmTputty.Core.Models;

public enum TerminalSplitOrientation
{
    Columns,
    Rows
}

public enum TerminalDockEdge
{
    Left,
    Right,
    Top,
    Bottom
}

public sealed class TerminalDockLayoutNode
{
    public Guid? SessionId { get; set; }

    public TerminalSplitOrientation Orientation { get; set; }

    public double Ratio { get; set; } = 0.5;

    public TerminalDockLayoutNode? First { get; set; }

    public TerminalDockLayoutNode? Second { get; set; }

    public static TerminalDockLayoutNode Leaf(Guid sessionId)
    {
        if (sessionId == Guid.Empty)
        {
            throw new ArgumentException("A dock leaf requires a session ID.", nameof(sessionId));
        }

        return new TerminalDockLayoutNode { SessionId = sessionId };
    }

    public TerminalDockLayoutNode Copy()
    {
        return new TerminalDockLayoutNode
        {
            SessionId = SessionId,
            Orientation = Orientation,
            Ratio = Ratio,
            First = First?.Copy(),
            Second = Second?.Copy()
        };
    }
}
