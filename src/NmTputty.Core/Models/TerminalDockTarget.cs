namespace NmTputty.Core.Models;

public readonly record struct TerminalDockPaneBounds(
    Guid SessionId,
    double X,
    double Y,
    double Width,
    double Height)
{
    public bool IsUsable =>
        SessionId != Guid.Empty &&
        double.IsFinite(X) &&
        double.IsFinite(Y) &&
        double.IsFinite(Width) &&
        double.IsFinite(Height) &&
        Width > 0 &&
        Height > 0;

    public bool Contains(double x, double y)
    {
        return IsUsable &&
            double.IsFinite(x) &&
            double.IsFinite(y) &&
            x >= X &&
            x <= X + Width &&
            y >= Y &&
            y <= Y + Height;
    }
}

public readonly record struct TerminalDockTarget(
    Guid SessionId,
    TerminalDockEdge Edge,
    TerminalDockPaneBounds Bounds);
