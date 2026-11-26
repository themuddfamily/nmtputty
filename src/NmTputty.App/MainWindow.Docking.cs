using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using NmTputty.App.Interop;
using NmTputty.App.Services;
using NmTputty.App.ViewModels;
using NmTputty.Core.Automation;
using NmTputty.Core.Commands;
using NmTputty.Core.Lifecycle;
using NmTputty.Core.Models;
using NmTputty.Core.Services;
using NmTputty.Core.Sessions;
using NmTputty.Core.Sources;
using NmTputty.Core.Terminal;

namespace NmTputty.App;

// Docked terminal layout: drag-to-dock targets, the dock menu and the
// persistent split-tree rendering.
public partial class MainWindow
{
    private void TerminalSurface_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(typeof(TerminalSessionViewModel)) is not TerminalSessionViewModel dragged ||
            (Sessions.Count < 2 && !IsCopyDrop(e)))
        {
            ResetDockTarget();
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        var point = e.GetPosition(TerminalSurface);
        TerminalDockPaneBounds? fallbackBounds = _dockFallbackTarget is { } fallback
            ? new TerminalDockPaneBounds(
                fallback.Id,
                0,
                0,
                TerminalSurface.ActualWidth,
                TerminalSurface.ActualHeight)
            : null;
        var target = _dockOperations.FindDropTarget(
            IsCopyDrop(e) ? Guid.Empty : dragged.Id,
            point.X,
            point.Y,
            _dockDragPaneBounds,
            fallbackBounds);
        if (target is null)
        {
            ResetDockTarget();
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        var session = Sessions.FirstOrDefault(candidate =>
            candidate.Id == target.Value.SessionId);
        if (session is null)
        {
            ResetDockTarget();
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        var targetBounds = target.Value.Bounds;
        var bounds = new Rect(
            targetBounds.X,
            targetBounds.Y,
            targetBounds.Width,
            targetBounds.Height);
        _dockTargetSession = session;
        _dockTargetEdge = target.Value.Edge;
        ShowDockPreview(bounds, _dockTargetEdge.Value);
        e.Effects = IsCopyDrop(e) ? DragDropEffects.Copy : DragDropEffects.Move;
        e.Handled = true;
    }

    private void TerminalSurface_DragLeave(object sender, DragEventArgs e)
    {
        ResetDockTarget();
    }

    private async void TerminalSurface_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(typeof(TerminalSessionViewModel)) is not TerminalSessionViewModel dragged ||
            _dockTargetSession is not { } target ||
            _dockTargetEdge is not { } edge)
        {
            ResetDockTarget();
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        var copy = IsCopyDrop(e);
        var dropped = copy ? await DuplicateDraggedSessionAsync(dragged) : dragged;
        e.Effects = dropped is not null && await DockSessionAsync(dropped, target, edge)
            ? (copy ? DragDropEffects.Copy : DragDropEffects.Move)
            : DragDropEffects.None;
        ResetDockTarget();
        e.Handled = true;
    }

    private async Task<bool> DockSessionAsync(
        TerminalSessionViewModel dragged,
        TerminalSessionViewModel target,
        TerminalDockEdge edge)
    {
        using var transaction = await _workspaceTransactions.EnterAsync();
        if (ReferenceEquals(dragged, target) ||
            !Sessions.Contains(dragged) ||
            !Sessions.Contains(target))
        {
            StatusText.Text = "Docking target is no longer available.";
            return false;
        }

        var previousSettings = _document.Settings.Copy();
        var previousDockLayout = _document.DockLayout?.Copy();
        try
        {
            _document.DockLayout = _dockOperations.Normalize(
                _document.DockLayout,
                Sessions.Select(session => session.Id).ToArray());
            _document.DockLayout = _dockOperations.Dock(
                _document.DockLayout,
                dragged.Id,
                target.Id,
                edge);
            _document.Settings.TerminalLayout = TerminalLayoutMode.Docked;
            SessionStrip.SelectedItem = dragged;
            UpdateLayoutMenuChecks();
            UpdateSessionVisibility();
            if (!await SaveWorkspaceAsync())
            {
                _document.Settings = previousSettings;
                _document.DockLayout = previousDockLayout;
                UpdateLayoutMenuChecks();
                UpdateSessionVisibility();
                return false;
            }

            StatusText.Text = $"Docked {dragged.Title} {edge.ToString().ToLowerInvariant()} " +
                $"of {target.Title}.";
            return true;
        }
        catch (InvalidOperationException exception)
        {
            _document.Settings = previousSettings;
            _document.DockLayout = previousDockLayout;
            UpdateLayoutMenuChecks();
            UpdateSessionVisibility();
            StatusText.Text = $"Docking failed: {exception.Message}";
            return false;
        }
    }

    private void DockSessionMenu_SubmenuOpened(
        object sender,
        RoutedEventArgs e)
    {
        FillDockMenu(DockSessionMenu);
    }

    private void FillDockMenu(MenuItem dockMenu)
    {
        dockMenu.Items.Clear();
        if (SessionStrip.SelectedItem is not TerminalSessionViewModel dragged)
        {
            dockMenu.Items.Add(new MenuItem
            {
                Header = "No selected tab",
                IsEnabled = false
            });
            return;
        }

        var targets = Sessions
            .Where(session => !ReferenceEquals(session, dragged))
            .ToArray();
        for (var targetIndex = 0; targetIndex < targets.Length; targetIndex++)
        {
            if (targetIndex > 0)
            {
                dockMenu.Items.Add(new Separator());
            }

            var target = targets[targetIndex];
            foreach (var (label, edge) in new[]
                     {
                         ("_Left of", TerminalDockEdge.Left),
                         ("_Right of", TerminalDockEdge.Right),
                         ("_Above", TerminalDockEdge.Top),
                         ("_Below", TerminalDockEdge.Bottom)
                     })
            {
                var edgeMenu = new MenuItem
                {
                    Header = $"{label} {EscapeMenuHeader(target.Title)}",
                    Tag = new DockMenuRequest(
                        dragged.Id,
                        target.Id,
                        edge)
                };
                AutomationProperties.SetName(
                    edgeMenu,
                    $"{edge} of {target.Title}");
                edgeMenu.Click += DockSessionEdge_Click;
                dockMenu.Items.Add(edgeMenu);
            }
        }
    }

    private async void DockSessionEdge_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: DockMenuRequest request })
        {
            return;
        }

        var dragged = Sessions.FirstOrDefault(session =>
            session.Id == request.DraggedSessionId);
        var target = Sessions.FirstOrDefault(session =>
            session.Id == request.TargetSessionId);
        if (dragged is null || target is null)
        {
            StatusText.Text = "Docking target is no longer available.";
            return;
        }

        await DockSessionAsync(dragged, target, request.Edge);
    }

    private static string EscapeMenuHeader(string value)
    {
        return value.Replace("_", "__", StringComparison.Ordinal);
    }

    private void CaptureDockDragPaneBounds()
    {
        var bounds = new List<TerminalDockPaneBounds>();
        foreach (var (sessionId, target) in _terminalPaneTargets)
        {
            var origin = target.TranslatePoint(new Point(), TerminalSurface);
            var pane = new TerminalDockPaneBounds(
                sessionId,
                origin.X,
                origin.Y,
                target.ActualWidth,
                target.ActualHeight);
            if (pane.IsUsable)
            {
                bounds.Add(pane);
            }
        }

        _dockDragPaneBounds = bounds;
    }

    private void ShowDockPreview(Rect targetBounds, TerminalDockEdge edge)
    {
        var preview = edge switch
        {
            TerminalDockEdge.Left => new Rect(
                targetBounds.Left,
                targetBounds.Top,
                targetBounds.Width / 2,
                targetBounds.Height),
            TerminalDockEdge.Right => new Rect(
                targetBounds.Left + targetBounds.Width / 2,
                targetBounds.Top,
                targetBounds.Width / 2,
                targetBounds.Height),
            TerminalDockEdge.Top => new Rect(
                targetBounds.Left,
                targetBounds.Top,
                targetBounds.Width,
                targetBounds.Height / 2),
            TerminalDockEdge.Bottom => new Rect(
                targetBounds.Left,
                targetBounds.Top + targetBounds.Height / 2,
                targetBounds.Width,
                targetBounds.Height / 2),
            _ => targetBounds
        };
        DockPreview.Width = Math.Max(1, preview.Width);
        DockPreview.Height = Math.Max(1, preview.Height);
        DockPreview.Margin = new Thickness(preview.Left, preview.Top, 0, 0);
        DockPreview.Visibility = Visibility.Visible;
    }

    private void ResetDockTarget()
    {
        _dockTargetSession = null;
        _dockTargetEdge = null;
        DockPreview.Visibility = Visibility.Collapsed;
    }

    private void RenderDockedLayout()
    {
        RemoveTerminalSplitters();
        ClearDockSplitterBindings();
        ClearTerminalStatePresenters();
        _terminalPaneTargets.Clear();
        foreach (var session in Sessions)
        {
            RemoveElementFromParent(session.Host.View);
        }

        if (_dockedLayoutRoot is not null)
        {
            RemoveElementFromParent(_dockedLayoutRoot);
            _dockedLayoutRoot = null;
        }

        TerminalSurface.RowDefinitions.Clear();
        TerminalSurface.ColumnDefinitions.Clear();
        TerminalSurface.RowDefinitions.Add(new RowDefinition());
        TerminalSurface.ColumnDefinitions.Add(new ColumnDefinition());
        _terminalRowCount = 1;
        _terminalColumnCount = 1;
        var renderPlan = TerminalDockRenderPlanner.Create(
            _dockOperations,
            _document.DockLayout,
            Sessions.Select(session => session.Id).ToArray(),
            _restoringOpenSessions);
        if (renderPlan.CommitToWorkspace)
        {
            _document.DockLayout = renderPlan.Layout;
        }

        if (renderPlan.Layout is not null)
        {
            var sessionsById = Sessions.ToDictionary(session => session.Id);
            _dockedLayoutRoot = BuildDockedLayoutElement(
                renderPlan.Layout,
                sessionsById);
            Grid.SetRow(_dockedLayoutRoot, 0);
            Grid.SetColumn(_dockedLayoutRoot, 0);
            Panel.SetZIndex(_dockedLayoutRoot, 1);
            TerminalSurface.Children.Add(_dockedLayoutRoot);
        }

        Grid.SetRow(EmptyState, 0);
        Grid.SetColumn(EmptyState, 0);
        Grid.SetRowSpan(EmptyState, 1);
        Grid.SetColumnSpan(EmptyState, 1);
        var showEmptyState =
            Sessions.Count == 0 &&
            _document.ShellPreferences.ShowStartPage;
        EmptyState.Visibility = showEmptyState
            ? Visibility.Visible
            : Visibility.Collapsed;
        Panel.SetZIndex(EmptyState, showEmptyState ? 10 : -1);
        Grid.SetRow(DockPreview, 0);
        Grid.SetColumn(DockPreview, 0);
        Grid.SetRowSpan(DockPreview, 1);
        Grid.SetColumnSpan(DockPreview, 1);
        Panel.SetZIndex(DockPreview, 500);
    }

    private FrameworkElement BuildDockedLayoutElement(
        TerminalDockLayoutNode node,
        IReadOnlyDictionary<Guid, TerminalSessionViewModel> sessionsById)
    {
        if (node.SessionId is Guid sessionId)
        {
            var session = sessionsById[sessionId];
            var container = new Grid
            {
                ClipToBounds = true,
                Background = Brushes.Transparent
            };
            var unavailable = HasUnavailableTerminalState(session);
            session.Host.View.Visibility = unavailable
                ? Visibility.Hidden
                : Visibility.Visible;
            session.Host.View.Margin = new Thickness(2);
            session.Host.SetTerminalVisible(!unavailable);
            container.Children.Add(session.Host.View);
            Panel.SetZIndex(
                session.Host.View,
                unavailable ? 0 : Sessions.Count + 1);
            if (unavailable)
            {
                var presenter = CreateTerminalStatePresenter(session);
                presenter.Margin = new Thickness(2);
                Panel.SetZIndex(presenter, Sessions.Count + 2);
                container.Children.Add(presenter);
            }

            _terminalPaneTargets[sessionId] = container;
            return container;
        }

        var grid = new Grid { ClipToBounds = true };
        var first = BuildDockedLayoutElement(node.First!, sessionsById);
        var second = BuildDockedLayoutElement(node.Second!, sessionsById);
        var ratio = double.IsFinite(node.Ratio) ? Math.Clamp(node.Ratio, 0.05, 0.95) : 0.5;
        node.Ratio = ratio;
        GridSplitter splitter;
        if (node.Orientation == TerminalSplitOrientation.Columns)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = new GridLength(ratio, GridUnitType.Star)
            });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5) });
            grid.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = new GridLength(1 - ratio, GridUnitType.Star)
            });
            Grid.SetColumn(first, 0);
            Grid.SetColumn(second, 2);
            splitter = CreateTerminalSplitter(
                GridResizeDirection.Columns,
                Cursors.SizeWE,
                "Resize docked terminal panes");
            Grid.SetColumn(splitter, 1);
        }
        else
        {
            grid.RowDefinitions.Add(new RowDefinition
            {
                Height = new GridLength(ratio, GridUnitType.Star)
            });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(5) });
            grid.RowDefinitions.Add(new RowDefinition
            {
                Height = new GridLength(1 - ratio, GridUnitType.Star)
            });
            Grid.SetRow(first, 0);
            Grid.SetRow(second, 2);
            splitter = CreateTerminalSplitter(
                GridResizeDirection.Rows,
                Cursors.SizeNS,
                "Resize docked terminal panes");
            Grid.SetRow(splitter, 1);
        }

        grid.Children.Add(first);
        grid.Children.Add(second);
        var binding = new DockSplitterBinding(node, grid, splitter);
        splitter.Tag = binding;
        splitter.DragStarted += DockedSplitter_DragStarted;
        splitter.DragCompleted += DockedSplitter_DragCompleted;
        AttachDockSplitterDefinitionObserver(binding);
        _dockSplitterBindings.Add(binding);
        Panel.SetZIndex(splitter, Sessions.Count + 20);
        grid.Children.Add(splitter);
        return grid;
    }

    private static void DockedSplitter_DragStarted(
        object sender,
        DragStartedEventArgs e)
    {
        _ = e;
        if (sender is GridSplitter { Tag: DockSplitterBinding binding })
        {
            binding.IsDragging = true;
            binding.SaveGeneration++;
            binding.PendingPreviousRatio = null;
            binding.DragStartRatio = binding.Node.Ratio;
        }
    }

    private async void DockedSplitter_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (sender is not GridSplitter { Tag: DockSplitterBinding binding })
        {
            return;
        }

        var previousRatio = binding.DragStartRatio ?? binding.Node.Ratio;
        binding.DragStartRatio = null;
        binding.IsDragging = false;
        if (e.Canceled)
        {
            binding.Node.Ratio = previousRatio;
            ApplyDockedSplitterRatio(binding);
            StatusText.Text = "Docked pane resize cancelled.";
            return;
        }

        using var transaction = await _workspaceTransactions.EnterAsync();
        double firstSize;
        double secondSize;
        if (binding.Node.Orientation == TerminalSplitOrientation.Columns)
        {
            firstSize = binding.Grid.ColumnDefinitions[0].ActualWidth;
            secondSize = binding.Grid.ColumnDefinitions[2].ActualWidth;
        }
        else
        {
            firstSize = binding.Grid.RowDefinitions[0].ActualHeight;
            secondSize = binding.Grid.RowDefinitions[2].ActualHeight;
        }

        var total = firstSize + secondSize;
        if (total > 0)
        {
            binding.Node.Ratio = Math.Clamp(firstSize / total, 0.05, 0.95);
            ApplyDockedSplitterRatio(binding);
        }

        if (!await SaveWorkspaceAsync())
        {
            binding.Node.Ratio = previousRatio;
            ApplyDockedSplitterRatio(binding);
            return;
        }

        StatusText.Text = "Docked pane sizes saved.";
    }

    private void AttachDockSplitterDefinitionObserver(
        DockSplitterBinding binding)
    {
        var descriptor = binding.Node.Orientation ==
                         TerminalSplitOrientation.Columns
            ? DependencyPropertyDescriptor.FromProperty(
                ColumnDefinition.WidthProperty,
                typeof(ColumnDefinition))
            : DependencyPropertyDescriptor.FromProperty(
                RowDefinition.HeightProperty,
                typeof(RowDefinition));
        if (descriptor is null)
        {
            throw new InvalidOperationException(
                "Could not observe the dock splitter definitions.");
        }

        object first;
        object second;
        if (binding.Node.Orientation == TerminalSplitOrientation.Columns)
        {
            first = binding.Grid.ColumnDefinitions[0];
            second = binding.Grid.ColumnDefinitions[2];
        }
        else
        {
            first = binding.Grid.RowDefinitions[0];
            second = binding.Grid.RowDefinitions[2];
        }

        EventHandler handler = (_, _) =>
            QueueAccessibleDockSplitterMeasurement(binding);
        binding.DefinitionDescriptor = descriptor;
        binding.ObservedDefinitions = [first, second];
        binding.DefinitionChangedHandler = handler;
        descriptor.AddValueChanged(first, handler);
        descriptor.AddValueChanged(second, handler);
    }

    private void QueueAccessibleDockSplitterMeasurement(
        DockSplitterBinding binding)
    {
        if (Shell.IsClosing || binding.IsDragging)
        {
            return;
        }

        var generation = ++binding.MeasureGeneration;
        var operation = Dispatcher.InvokeAsync(
            () =>
            {
                if (Shell.IsClosing ||
                    binding.IsDragging ||
                    binding.MeasureGeneration != generation)
                {
                    return;
                }

                CaptureAccessibleDockSplitterChange(binding);
            },
            System.Windows.Threading.DispatcherPriority.Render);
        BackgroundTaskObserver.Observe(
            operation.Task,
            Dispatcher,
            "Measuring an accessible docked pane resize");
    }

    private void CaptureAccessibleDockSplitterChange(
        DockSplitterBinding binding)
    {
        if (!TryMeasureDockedSplitterRatio(binding, out var measuredRatio) ||
            Math.Abs(measuredRatio - binding.Node.Ratio) < 0.0001)
        {
            return;
        }

        binding.PendingPreviousRatio ??= binding.Node.Ratio;
        var saveGeneration = ++binding.SaveGeneration;
        BackgroundTaskObserver.Observe(
            PersistAccessibleDockSplitterAsync(
                binding,
                saveGeneration,
                measuredRatio),
            Dispatcher,
            "Saving an accessible docked pane resize");
    }

    private async Task PersistAccessibleDockSplitterAsync(
        DockSplitterBinding binding,
        long generation,
        double measuredRatio)
    {
        await Task.Delay(TimeSpan.FromMilliseconds(500));
        if (Shell.IsClosing ||
            binding.SaveGeneration != generation ||
            binding.IsDragging ||
            !ContainsDockNode(_document.DockLayout, binding.Node))
        {
            return;
        }

        using var transaction = await _workspaceTransactions.EnterAsync();
        if (Shell.IsClosing ||
            binding.SaveGeneration != generation ||
            binding.IsDragging ||
            !ContainsDockNode(_document.DockLayout, binding.Node))
        {
            return;
        }

        var previousRatio =
            binding.PendingPreviousRatio ?? binding.Node.Ratio;
        binding.PendingPreviousRatio = null;
        binding.Node.Ratio = measuredRatio;
        ApplyDockedSplitterRatio(binding);
        if (!await SaveWorkspaceAsync())
        {
            binding.Node.Ratio = previousRatio;
            ApplyDockedSplitterRatio(binding);
            return;
        }

        StatusText.Text = "Accessible docked pane size saved.";
    }

    private static bool TryMeasureDockedSplitterRatio(
        DockSplitterBinding binding,
        out double ratio)
    {
        double firstSize;
        double secondSize;
        if (binding.Node.Orientation == TerminalSplitOrientation.Columns)
        {
            firstSize = binding.Grid.ColumnDefinitions[0].ActualWidth;
            secondSize = binding.Grid.ColumnDefinitions[2].ActualWidth;
        }
        else
        {
            firstSize = binding.Grid.RowDefinitions[0].ActualHeight;
            secondSize = binding.Grid.RowDefinitions[2].ActualHeight;
        }

        var total = firstSize + secondSize;
        ratio = total > 0
            ? Math.Clamp(firstSize / total, 0.05, 0.95)
            : binding.Node.Ratio;
        return total > 0;
    }

    private static bool ContainsDockNode(
        TerminalDockLayoutNode? current,
        TerminalDockLayoutNode target)
    {
        return current is not null &&
               (ReferenceEquals(current, target) ||
                ContainsDockNode(current.First, target) ||
                ContainsDockNode(current.Second, target));
    }

    private static void ApplyDockedSplitterRatio(
        DockSplitterBinding binding)
    {
        if (binding.Node.Orientation == TerminalSplitOrientation.Columns)
        {
            binding.Grid.ColumnDefinitions[0].Width =
                new GridLength(binding.Node.Ratio, GridUnitType.Star);
            binding.Grid.ColumnDefinitions[2].Width =
                new GridLength(1 - binding.Node.Ratio, GridUnitType.Star);
            return;
        }

        binding.Grid.RowDefinitions[0].Height =
            new GridLength(binding.Node.Ratio, GridUnitType.Star);
        binding.Grid.RowDefinitions[2].Height =
            new GridLength(1 - binding.Node.Ratio, GridUnitType.Star);
    }

    private void ClearDockedLayoutVisual()
    {
        ClearDockSplitterBindings();
        if (_dockedLayoutRoot is null)
        {
            return;
        }

        foreach (var session in Sessions)
        {
            RemoveElementFromParent(session.Host.View);
        }

        RemoveElementFromParent(_dockedLayoutRoot);
        _dockedLayoutRoot = null;
    }

    private void ClearDockSplitterBindings()
    {
        foreach (var binding in _dockSplitterBindings)
        {
            binding.SaveGeneration++;
            binding.MeasureGeneration++;
            binding.Splitter.DragStarted -= DockedSplitter_DragStarted;
            binding.Splitter.DragCompleted -= DockedSplitter_DragCompleted;
            if (binding.DefinitionDescriptor is { } descriptor &&
                binding.DefinitionChangedHandler is { } handler)
            {
                foreach (var definition in binding.ObservedDefinitions)
                {
                    descriptor.RemoveValueChanged(definition, handler);
                }
            }
        }

        _dockSplitterBindings.Clear();
    }

    private void EnsureTerminalSurfaceChild(FrameworkElement element)
    {
        if (VisualTreeHelper.GetParent(element) is null)
        {
            TerminalSurface.Children.Add(element);
        }
    }

    private static bool HasUnavailableTerminalState(
        TerminalSessionViewModel session)
    {
        return session.LifecycleSnapshot.Phase is
            TerminalLifecyclePhase.Failed or
            TerminalLifecyclePhase.Exited;
    }

    private FrameworkElement CreateTerminalStatePresenter(
        TerminalSessionViewModel session)
    {
        var presenter = new ContentControl
        {
            Content = session,
            ContentTemplate = (DataTemplate)FindResource(
                "UnavailableSessionTemplate"),
            Focusable = false,
        };
        AutomationProperties.SetName(
            presenter,
            $"{session.Title}: {session.Status}");
        return presenter;
    }

    private void ClearTerminalStatePresenters()
    {
        foreach (var presenter in _terminalStatePresenters)
        {
            TerminalSurface.Children.Remove(presenter);
        }

        _terminalStatePresenters.Clear();
    }

    private static void RemoveElementFromParent(FrameworkElement element)
    {
        switch (VisualTreeHelper.GetParent(element))
        {
            case Panel panel:
                panel.Children.Remove(element);
                break;
            case Decorator decorator when ReferenceEquals(decorator.Child, element):
                decorator.Child = null;
                break;
            case ContentControl contentControl when ReferenceEquals(contentControl.Content, element):
                contentControl.Content = null;
                break;
        }
    }

    private sealed class DockSplitterBinding(
        TerminalDockLayoutNode node,
        Grid grid,
        GridSplitter splitter)
    {
        public TerminalDockLayoutNode Node { get; } = node;

        public Grid Grid { get; } = grid;

        public GridSplitter Splitter { get; } = splitter;

        public double? DragStartRatio { get; set; }

        public double? PendingPreviousRatio { get; set; }

        public bool IsDragging { get; set; }

        public DependencyPropertyDescriptor? DefinitionDescriptor { get; set; }

        public EventHandler? DefinitionChangedHandler { get; set; }

        public object[] ObservedDefinitions { get; set; } = [];

        public long MeasureGeneration { get; set; }

        public long SaveGeneration { get; set; }
    }

    private sealed class TerminalSplitterBinding(
        DependencyPropertyDescriptor definitionDescriptor,
        object firstDefinition,
        object secondDefinition,
        EventHandler definitionChangedHandler)
    {
        public DependencyPropertyDescriptor DefinitionDescriptor { get; } =
            definitionDescriptor;

        public object FirstDefinition { get; } = firstDefinition;

        public object SecondDefinition { get; } = secondDefinition;

        public EventHandler DefinitionChangedHandler { get; } =
            definitionChangedHandler;

        public Dictionary<TerminalLayoutMode, TerminalPaneLayout>?
            DragStartLayouts
        { get; set; }

        public bool IsDragging { get; set; }
    }

    private readonly record struct DockMenuRequest(
        Guid DraggedSessionId,
        Guid TargetSessionId,
        TerminalDockEdge Edge);
}
