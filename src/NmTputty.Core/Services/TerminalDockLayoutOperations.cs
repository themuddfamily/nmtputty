using NmTputty.Core.Models;

namespace NmTputty.Core.Services;

public sealed class TerminalDockLayoutOperations
{
    private const int MaximumDepth = 48;
    private const int MaximumNodes = 16_383;

    public TerminalDockLayoutNode? CreateBalanced(IReadOnlyList<Guid> sessionIds)
    {
        ArgumentNullException.ThrowIfNull(sessionIds);
        var uniqueIds = sessionIds
            .Where(id => id != Guid.Empty)
            .Distinct()
            .ToArray();
        return CreateBalanced(uniqueIds, 0);
    }

    public TerminalDockLayoutNode? Normalize(
        TerminalDockLayoutNode? root,
        IReadOnlyCollection<Guid> allowedSessionIds)
    {
        ArgumentNullException.ThrowIfNull(allowedSessionIds);
        var allowed = allowedSessionIds
            .Where(id => id != Guid.Empty)
            .ToHashSet();
        var included = new HashSet<Guid>();
        var nodeCount = 0;
        var normalized = NormalizeNode(root, allowed, included, 0, ref nodeCount);
        var missing = allowed.Where(id => !included.Contains(id)).ToArray();
        if (missing.Length == 0)
        {
            return normalized;
        }

        var missingTree = CreateBalanced(missing);
        if (normalized is null)
        {
            return missingTree;
        }

        return Split(
            TerminalSplitOrientation.Columns,
            normalized,
            missingTree!,
            (double)included.Count / allowed.Count);
    }

    public TerminalDockLayoutNode Dock(
        TerminalDockLayoutNode? root,
        Guid draggedSessionId,
        Guid targetSessionId,
        TerminalDockEdge edge)
    {
        if (draggedSessionId == Guid.Empty)
        {
            throw new ArgumentException("The dragged session ID is empty.", nameof(draggedSessionId));
        }

        if (targetSessionId == Guid.Empty)
        {
            throw new ArgumentException("The target session ID is empty.", nameof(targetSessionId));
        }

        if (draggedSessionId == targetSessionId)
        {
            return root?.Copy() ?? TerminalDockLayoutNode.Leaf(draggedSessionId);
        }

        var withoutDragged = Remove(root, draggedSessionId);
        if (!Contains(withoutDragged, targetSessionId))
        {
            throw new InvalidOperationException("The docking target is not present in the layout.");
        }

        var dragged = TerminalDockLayoutNode.Leaf(draggedSessionId);
        return ReplaceTarget(withoutDragged!, targetSessionId, target =>
        {
            return edge switch
            {
                TerminalDockEdge.Left => Split(
                    TerminalSplitOrientation.Columns,
                    dragged,
                    target),
                TerminalDockEdge.Right => Split(
                    TerminalSplitOrientation.Columns,
                    target,
                    dragged),
                TerminalDockEdge.Top => Split(
                    TerminalSplitOrientation.Rows,
                    dragged,
                    target),
                TerminalDockEdge.Bottom => Split(
                    TerminalSplitOrientation.Rows,
                    target,
                    dragged),
                _ => throw new ArgumentOutOfRangeException(nameof(edge), edge, null)
            };
        });
    }

    public TerminalDockLayoutNode? Remove(TerminalDockLayoutNode? root, Guid sessionId)
    {
        if (root is null)
        {
            return null;
        }

        if (root.SessionId is Guid leafId)
        {
            return leafId == sessionId ? null : root.Copy();
        }

        var first = Remove(root.First, sessionId);
        var second = Remove(root.Second, sessionId);
        if (first is null)
        {
            return second;
        }

        if (second is null)
        {
            return first;
        }

        return Split(root.Orientation, first, second, NormalizeRatio(root.Ratio));
    }

    public IReadOnlyList<Guid> EnumerateSessionIds(TerminalDockLayoutNode? root)
    {
        var result = new List<Guid>();
        Enumerate(root, result);
        return result;
    }

    public TerminalDockEdge FindNearestEdge(
        double x,
        double y,
        double width,
        double height)
    {
        width = double.IsFinite(width) && width > 0 ? width : 1;
        height = double.IsFinite(height) && height > 0 ? height : 1;
        x = double.IsFinite(x) ? Math.Clamp(x, 0, width) : width / 2;
        y = double.IsFinite(y) ? Math.Clamp(y, 0, height) : height / 2;
        var distances = new[]
        {
            (Edge: TerminalDockEdge.Left, Distance: x),
            (Edge: TerminalDockEdge.Right, Distance: width - x),
            (Edge: TerminalDockEdge.Top, Distance: y),
            (Edge: TerminalDockEdge.Bottom, Distance: height - y)
        };
        return distances.MinBy(item => item.Distance).Edge;
    }

    public TerminalDockTarget? FindDropTarget(
        Guid draggedSessionId,
        double x,
        double y,
        IReadOnlyList<TerminalDockPaneBounds> visiblePanes,
        TerminalDockPaneBounds? fallbackPane = null)
    {
        ArgumentNullException.ThrowIfNull(visiblePanes);
        if (draggedSessionId == Guid.Empty ||
            !double.IsFinite(x) ||
            !double.IsFinite(y))
        {
            return null;
        }

        var eligiblePanes = visiblePanes
            .Where(pane =>
                pane.IsUsable &&
                pane.SessionId != draggedSessionId)
            .ToArray();
        var pane = eligiblePanes.FirstOrDefault(candidate =>
            candidate.Contains(x, y));
        if (pane.IsUsable)
        {
            return CreateDropTarget(pane, x, y);
        }

        // A fallback is only appropriate when the current layout exposes no
        // other pane, such as dragging the selected tab from single-pane mode.
        // If other panes are visible, a miss means the pointer is over the
        // dragged pane or a splitter and must remain an invalid drop.
        if (eligiblePanes.Length != 0 ||
            fallbackPane is not { } fallback ||
            !fallback.IsUsable ||
            fallback.SessionId == draggedSessionId ||
            !fallback.Contains(x, y))
        {
            return null;
        }

        return CreateDropTarget(fallback, x, y);
    }

    private TerminalDockTarget CreateDropTarget(
        TerminalDockPaneBounds pane,
        double x,
        double y)
    {
        var edge = FindNearestEdge(
            x - pane.X,
            y - pane.Y,
            pane.Width,
            pane.Height);
        return new TerminalDockTarget(pane.SessionId, edge, pane);
    }

    private static TerminalDockLayoutNode? CreateBalanced(
        IReadOnlyList<Guid> sessionIds,
        int depth)
    {
        if (sessionIds.Count == 0)
        {
            return null;
        }

        if (sessionIds.Count == 1)
        {
            return TerminalDockLayoutNode.Leaf(sessionIds[0]);
        }

        var firstCount = (sessionIds.Count + 1) / 2;
        var firstIds = sessionIds.Take(firstCount).ToArray();
        var secondIds = sessionIds.Skip(firstCount).ToArray();
        return Split(
            depth % 2 == 0
                ? TerminalSplitOrientation.Columns
                : TerminalSplitOrientation.Rows,
            CreateBalanced(firstIds, depth + 1)!,
            CreateBalanced(secondIds, depth + 1)!,
            (double)firstCount / sessionIds.Count);
    }

    private static TerminalDockLayoutNode? NormalizeNode(
        TerminalDockLayoutNode? node,
        IReadOnlySet<Guid> allowed,
        ISet<Guid> included,
        int depth,
        ref int nodeCount)
    {
        if (node is null || depth > MaximumDepth || ++nodeCount > MaximumNodes)
        {
            return null;
        }

        if (node.SessionId is Guid sessionId)
        {
            return sessionId != Guid.Empty &&
                   allowed.Contains(sessionId) &&
                   included.Add(sessionId)
                ? TerminalDockLayoutNode.Leaf(sessionId)
                : null;
        }

        var first = NormalizeNode(node.First, allowed, included, depth + 1, ref nodeCount);
        var second = NormalizeNode(node.Second, allowed, included, depth + 1, ref nodeCount);
        if (first is null)
        {
            return second;
        }

        if (second is null)
        {
            return first;
        }

        var orientation = Enum.IsDefined(node.Orientation)
            ? node.Orientation
            : TerminalSplitOrientation.Columns;
        return Split(orientation, first, second, NormalizeRatio(node.Ratio));
    }

    private static TerminalDockLayoutNode ReplaceTarget(
        TerminalDockLayoutNode node,
        Guid targetSessionId,
        Func<TerminalDockLayoutNode, TerminalDockLayoutNode> replacement)
    {
        if (node.SessionId == targetSessionId)
        {
            return replacement(node.Copy());
        }

        if (node.SessionId is not null)
        {
            return node.Copy();
        }

        return Split(
            node.Orientation,
            ReplaceTarget(node.First!, targetSessionId, replacement),
            ReplaceTarget(node.Second!, targetSessionId, replacement),
            NormalizeRatio(node.Ratio));
    }

    private static TerminalDockLayoutNode Split(
        TerminalSplitOrientation orientation,
        TerminalDockLayoutNode first,
        TerminalDockLayoutNode second,
        double ratio = 0.5)
    {
        return new TerminalDockLayoutNode
        {
            Orientation = orientation,
            Ratio = NormalizeRatio(ratio),
            First = first,
            Second = second
        };
    }

    private static double NormalizeRatio(double ratio)
    {
        return double.IsFinite(ratio) ? Math.Clamp(ratio, 0.05, 0.95) : 0.5;
    }

    private static bool Contains(TerminalDockLayoutNode? node, Guid sessionId)
    {
        return node is not null &&
            (node.SessionId == sessionId ||
             Contains(node.First, sessionId) ||
             Contains(node.Second, sessionId));
    }

    private static void Enumerate(TerminalDockLayoutNode? node, ICollection<Guid> result)
    {
        if (node is null)
        {
            return;
        }

        if (node.SessionId is Guid sessionId)
        {
            result.Add(sessionId);
            return;
        }

        Enumerate(node.First, result);
        Enumerate(node.Second, result);
    }
}
