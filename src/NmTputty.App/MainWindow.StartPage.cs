using System.Windows;

namespace NmTputty.App;

// Start page layout: primary actions first, recent connections, and a small
// help/update footer, with tighter margins when the terminal area is narrow.
public partial class MainWindow
{
    internal const double StartPageNarrowWidth = 560;

    private void RefreshStartPageLayout()
    {
        RecentConnectionsEmptyText.Visibility =
            _document.RecentConnections.Count == 0
                ? Visibility.Visible
                : Visibility.Collapsed;
        ClearRecentConnectionsButton.Visibility =
            _document.RecentConnections.Count == 0
                ? Visibility.Collapsed
                : Visibility.Visible;
        ApplyStartPageMargin(EmptyState.ActualWidth);
    }

    private void EmptyState_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        _ = sender;
        ApplyStartPageMargin(e.NewSize.Width);
    }

    private void ApplyStartPageMargin(double width)
    {
        var key = width > 0 && width < StartPageNarrowWidth ? "Inset4" : "Inset6";
        StartPageContent.SetResourceReference(MarginProperty, key);
    }
}
