using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using NmTputty.App.ViewModels;
using NmTputty.Core.Automation;

namespace NmTputty.App;

// Visible broadcast mode: an explicit Quick Send target picker, a warning
// banner in the Send bar, and warning outlines on every targeted tab and
// terminal pane. Outlines sit in the pane margin around the hosted window,
// so they never cover or intercept terminal input.
public partial class MainWindow
{
    private const double BroadcastOutlineThickness = 3;
    private readonly List<(Panel Parent, Border Outline)> _broadcastOutlines = [];
    private QuickSendTargetMode _quickSendTargetMode = QuickSendTargetMode.Selected;
    private bool _updatingQuickSendTarget;

    /// <summary>Who Quick Send currently addresses.</summary>
    internal QuickSendTargetMode QuickSendTargetMode => _quickSendTargetMode;

    /// <summary>Sessions a Quick Send would address right now.</summary>
    internal IReadOnlyList<TerminalSessionViewModel> ResolveQuickSendCandidates() =>
        QuickSendTargeting.Resolve(
            _quickSendTargetMode,
            Sessions,
            SessionStrip.SelectedItem as TerminalSessionViewModel,
            session => session.IncludeInBroadcast);

    /// <summary>Switches the Quick Send target and refreshes every indicator.</summary>
    internal void SetQuickSendTargetMode(QuickSendTargetMode mode)
    {
        _quickSendTargetMode = Enum.IsDefined(mode) ? mode : QuickSendTargetMode.Selected;
        _updatingQuickSendTarget = true;
        try
        {
            QuickSendTarget.SelectedItem = QuickSendTarget.Items
                .OfType<ComboBoxItem>()
                .First(item => (string)item.Tag == _quickSendTargetMode.ToString());
        }
        finally
        {
            _updatingQuickSendTarget = false;
        }

        QuickSendChooseButton.Visibility = _quickSendTargetMode == QuickSendTargetMode.Chosen
            ? Visibility.Visible
            : Visibility.Collapsed;
        // Re-render panes so host margins make room for (or drop) outlines.
        UpdateSessionVisibility();
        UpdateBroadcastIndicators();
    }

    /// <summary>Opens the multi-select list of broadcast targets.</summary>
    internal void OpenQuickSendTargetChooser() => QuickSendChoosePopup.IsOpen = true;

    private void InitializeBroadcastMode()
    {
        Sessions.CollectionChanged += BroadcastSessions_CollectionChanged;
        UpdateBroadcastIndicators();
    }

    private void BroadcastSessions_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        _ = sender;
        foreach (var session in e.OldItems?.OfType<TerminalSessionViewModel>() ?? [])
        {
            session.PropertyChanged -= BroadcastSession_PropertyChanged;
            session.IsBroadcastTarget = false;
        }

        foreach (var session in e.NewItems?.OfType<TerminalSessionViewModel>() ?? [])
        {
            session.PropertyChanged += BroadcastSession_PropertyChanged;
        }

        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            foreach (var session in Sessions)
            {
                session.PropertyChanged -= BroadcastSession_PropertyChanged;
                session.PropertyChanged += BroadcastSession_PropertyChanged;
            }
        }

        Dispatcher.BeginInvoke(UpdateBroadcastIndicators, DispatcherPriority.Background);
    }

    private void BroadcastSession_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        _ = sender;
        if (e.PropertyName == nameof(TerminalSessionViewModel.IncludeInBroadcast) &&
            _quickSendTargetMode == QuickSendTargetMode.Chosen)
        {
            UpdateBroadcastIndicators();
        }
    }

    private void UpdateBroadcastIndicators()
    {
        if (BroadcastBanner is null)
        {
            return;
        }

        var broadcasting = QuickSendTargeting.IsBroadcast(_quickSendTargetMode);
        var targets = broadcasting
            ? ResolveQuickSendCandidates().ToHashSet()
            : [];
        foreach (var session in Sessions)
        {
            session.IsBroadcastTarget = targets.Contains(session);
        }

        var text = QuickSendTargeting.DescribeBroadcast(_quickSendTargetMode, targets.Count);
        BroadcastBanner.Visibility = broadcasting ? Visibility.Visible : Visibility.Collapsed;
        if (!string.Equals(BroadcastBannerText.Text, text, StringComparison.Ordinal))
        {
            BroadcastBannerText.Text = text;
            if (broadcasting)
            {
                UIElementAutomationPeer.FromElement(BroadcastBannerText)?
                    .RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            }
        }

        UpdateBroadcastOutlines(targets);
    }

    private void UpdateBroadcastOutlines(IReadOnlySet<TerminalSessionViewModel> targets)
    {
        foreach (var (parent, outline) in _broadcastOutlines)
        {
            parent.Children.Remove(outline);
        }

        _broadcastOutlines.Clear();
        if (_showStartPage)
        {
            return;
        }

        foreach (var session in targets)
        {
            if (!_terminalPaneTargets.TryGetValue(session.Id, out var pane))
            {
                continue;
            }

            var host = session.Host.View;
            if (host.Margin.Left < BroadcastOutlineThickness)
            {
                host.Margin = new Thickness(BroadcastOutlineThickness);
            }

            var outline = new Border
            {
                BorderThickness = new Thickness(BroadcastOutlineThickness),
                IsHitTestVisible = false,
                Focusable = false,
                Tag = session.Id,
            };
            outline.SetResourceReference(Border.BorderBrushProperty, "WarningBrush");
            AutomationProperties.SetName(outline, $"Broadcast target: {session.Title}");
            Panel parent;
            if (ReferenceEquals(pane, host) && host.Parent is Panel hostParent)
            {
                parent = hostParent;
                Grid.SetRow(outline, Grid.GetRow(host));
                Grid.SetColumn(outline, Grid.GetColumn(host));
                Grid.SetRowSpan(outline, Grid.GetRowSpan(host));
                Grid.SetColumnSpan(outline, Grid.GetColumnSpan(host));
            }
            else if (pane is Panel container)
            {
                parent = container;
            }
            else
            {
                continue;
            }

            Panel.SetZIndex(outline, Sessions.Count + 3);
            parent.Children.Add(outline);
            _broadcastOutlines.Add((parent, outline));
        }
    }

    /// <summary>Outlines currently drawn around targeted terminal panes.</summary>
    internal IReadOnlyList<Border> BroadcastOutlines =>
        _broadcastOutlines.Select(entry => entry.Outline).ToArray();

    private void QuickSendTarget_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _ = sender;
        _ = e;
        // Selection is first raised during InitializeComponent.
        if (QuickSendChooseButton is null || BroadcastBanner is null)
        {
            return;
        }

        if (_updatingQuickSendTarget || QuickSendTarget.SelectedItem is not ComboBoxItem { Tag: string tag } ||
            !Enum.TryParse<QuickSendTargetMode>(tag, out var mode))
        {
            return;
        }

        SetQuickSendTargetMode(mode);
        if (mode == QuickSendTargetMode.Chosen && IsLoaded)
        {
            Dispatcher.BeginInvoke(OpenQuickSendTargetChooser, DispatcherPriority.Input);
        }
    }

    private void QuickSendChooseButton_Click(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        OpenQuickSendTargetChooser();
    }

    private async void QuickSendChooseTarget_Click(object sender, RoutedEventArgs e)
    {
        _ = e;
        if (sender is not CheckBox { DataContext: TerminalSessionViewModel session } box)
        {
            return;
        }

        // Persist like the Send Script recipient list; on failure the
        // persistence helper restores the previous choice.
        await PersistBroadcastSelectionAsync(session, box.IsChecked == true);
        box.IsChecked = session.IncludeInBroadcast;
        UpdateBroadcastIndicators();
    }

    private void QuickSendChoosePopup_Opened(object? sender, EventArgs e)
    {
        _ = sender;
        _ = e;
        QuickSendChooseButton.IsHitTestVisible = false;
        Dispatcher.BeginInvoke(
            () => QuickSendChooseList.MoveFocus(new TraversalRequest(FocusNavigationDirection.First)),
            DispatcherPriority.Input);
    }

    private void QuickSendChoosePopup_Closed(object? sender, EventArgs e)
    {
        _ = sender;
        _ = e;
        QuickSendChooseButton.IsHitTestVisible = true;
    }

    private void QuickSendChoosePopup_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        _ = sender;
        if (e.Key != Key.Escape)
        {
            return;
        }

        e.Handled = true;
        QuickSendChoosePopup.IsOpen = false;
        QuickSendTarget.Focus();
    }
}
