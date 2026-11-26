using NmTputty.Core.Models;
using NmTputty.Core.Commands;

namespace NmTputty.Core.Services;

public static class ShellPreferencesNormalizer
{
    public const double MinimumSidebarWidth = 160;
    public const double MaximumSidebarWidth = 720;
    public const double DefaultWindowWidth = 1200;
    public const double DefaultWindowHeight = 760;
    public const double MinimumWindowWidth = 640;
    public const double MinimumWindowHeight = 480;
    public const double MinimumVisibleWindowEdge = 64;
    public const int MaximumExpandedFolders = 4096;
    public const int MaximumManualTreeItems = 8192;

    public static ShellPreferences Normalize(ShellPreferences? preferences)
    {
        var source = preferences ?? new ShellPreferences();
        var sidebarPlacement = Enum.IsDefined(source.SidebarPlacement)
            ? source.SidebarPlacement
            : SidebarPlacement.Left;
        var treeSort = Enum.IsDefined(source.TreeSort)
            ? source.TreeSort
            : SessionTreeSortPreference.Manual;
        var sidebarWidth = double.IsFinite(source.SidebarWidth)
            ? Math.Clamp(
                source.SidebarWidth,
                MinimumSidebarWidth,
                MaximumSidebarWidth)
            : new ShellPreferences().SidebarWidth;

        return source with
        {
            SidebarPlacement = sidebarPlacement,
            TabPlacement = Enum.IsDefined(source.TabPlacement) ? source.TabPlacement : SessionTabPlacement.Top,
            SidebarWidth = sidebarWidth,
            ServerToolPane = source.ServerToolPane is null ? null : ToolPanePreferences.Normalize(source.ServerToolPane),
            SessionsToolPane = ToolPanePreferences.Normalize(source.SessionsToolPane ?? new() { IsVisible = false }),
            TreeSort = treeSort,
            ToolbarCommandIds = ToolbarCommandPreferences.Normalize(
                source.ToolbarCommandIds),
            ExpandedFolderIds = NormalizeExpandedFolders(
                source.ExpandedFolderIds),
            ManualTreeItemOrder = NormalizeManualTreeItemOrder(
                source.ManualTreeItemOrder),
            WindowPlacement = NormalizeSavedPlacement(source.WindowPlacement),
        };
    }

    public static SavedWindowPlacement? NormalizeSavedPlacement(
        SavedWindowPlacement? placement)
    {
        if (placement is null)
        {
            return null;
        }

        if (!double.IsFinite(placement.Left) ||
            !double.IsFinite(placement.Top) ||
            !double.IsFinite(placement.Width) ||
            !double.IsFinite(placement.Height))
        {
            return null;
        }

        return placement with
        {
            Width = Math.Max(placement.Width, MinimumWindowWidth),
            Height = Math.Max(placement.Height, MinimumWindowHeight),
            MonitorId = string.IsNullOrWhiteSpace(placement.MonitorId)
                ? null
                : placement.MonitorId.Trim(),
        };
    }

    public static SavedWindowPlacement ResolveWindowPlacement(
        SavedWindowPlacement? savedPlacement,
        IEnumerable<DisplayWorkArea> displays)
    {
        ArgumentNullException.ThrowIfNull(displays);

        var validDisplays = displays
            .Where(IsValidDisplay)
            .ToArray();
        var normalized = NormalizeSavedPlacement(savedPlacement) ??
            new SavedWindowPlacement
            {
                Width = DefaultWindowWidth,
                Height = DefaultWindowHeight,
            };

        if (validDisplays.Length == 0)
        {
            return normalized;
        }

        var display = FindDisplay(normalized, validDisplays);
        var width = Math.Clamp(
            normalized.Width,
            Math.Min(MinimumWindowWidth, display.Width),
            display.Width);
        var height = Math.Clamp(
            normalized.Height,
            Math.Min(MinimumWindowHeight, display.Height),
            display.Height);
        var maximumLeft = display.Left + display.Width - width;
        var maximumTop = display.Top + display.Height - height;
        var left = Math.Clamp(normalized.Left, display.Left, maximumLeft);
        var top = Math.Clamp(normalized.Top, display.Top, maximumTop);

        return normalized with
        {
            Left = left,
            Top = top,
            Width = width,
            Height = height,
            MonitorId = display.Id,
        };
    }

    private static DisplayWorkArea FindDisplay(
        SavedWindowPlacement placement,
        IReadOnlyList<DisplayWorkArea> displays)
    {
        if (!string.IsNullOrWhiteSpace(placement.MonitorId))
        {
            var matchingDisplay = displays.FirstOrDefault(display =>
                string.Equals(
                    display.Id,
                    placement.MonitorId,
                    StringComparison.OrdinalIgnoreCase));
            if (matchingDisplay is not null)
            {
                return matchingDisplay;
            }
        }

        var bestIntersection = displays
            .Select(display => new
            {
                Display = display,
                Area = IntersectionArea(placement, display),
            })
            .OrderByDescending(candidate => candidate.Area)
            .First();

        if (bestIntersection.Area > 0)
        {
            return bestIntersection.Display;
        }

        return displays.FirstOrDefault(display => display.IsPrimary) ??
            displays[0];
    }

    private static double IntersectionArea(
        SavedWindowPlacement placement,
        DisplayWorkArea display)
    {
        var left = Math.Max(placement.Left, display.Left);
        var top = Math.Max(placement.Top, display.Top);
        var right = Math.Min(
            placement.Left + placement.Width,
            display.Left + display.Width);
        var bottom = Math.Min(
            placement.Top + placement.Height,
            display.Top + display.Height);
        var width = Math.Max(0, right - left);
        var height = Math.Max(0, bottom - top);
        return width * height;
    }

    private static bool IsValidDisplay(DisplayWorkArea? display)
    {
        return display is not null &&
            !string.IsNullOrWhiteSpace(display.Id) &&
            double.IsFinite(display.Left) &&
            double.IsFinite(display.Top) &&
            double.IsFinite(display.Width) &&
            double.IsFinite(display.Height) &&
            double.IsFinite(display.Left + display.Width) &&
            double.IsFinite(display.Top + display.Height) &&
            display.Width >= MinimumVisibleWindowEdge &&
            display.Height >= MinimumVisibleWindowEdge;
    }

    private static IReadOnlyList<Guid> NormalizeExpandedFolders(
        IReadOnlyList<Guid>? folderIds)
    {
        if (folderIds is null || folderIds.Count == 0)
        {
            return [];
        }

        var normalized = new List<Guid>(
            Math.Min(folderIds.Count, MaximumExpandedFolders));
        var included = new HashSet<Guid>();

        foreach (var folderId in folderIds)
        {
            if (folderId == Guid.Empty || !included.Add(folderId))
            {
                continue;
            }

            normalized.Add(folderId);
            if (normalized.Count == MaximumExpandedFolders)
            {
                break;
            }
        }

        return normalized;
    }

    private static IReadOnlyList<Guid> NormalizeManualTreeItemOrder(
        IReadOnlyList<Guid>? itemIds)
    {
        if (itemIds is null || itemIds.Count == 0)
        {
            return [];
        }

        var normalized = new List<Guid>(
            Math.Min(itemIds.Count, MaximumManualTreeItems));
        var included = new HashSet<Guid>();
        foreach (var itemId in itemIds)
        {
            if (itemId == Guid.Empty || !included.Add(itemId))
            {
                continue;
            }

            normalized.Add(itemId);
            if (normalized.Count == MaximumManualTreeItems)
            {
                break;
            }
        }

        return normalized;
    }
}
