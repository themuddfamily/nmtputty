using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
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
using NmTputty.Core.Sources;
using NmTputty.Core.Terminal;

namespace NmTputty.App;

// Session strip: tab selection, the session navigator, tab drag/reorder,
// terminal focus requests and per-selection command availability.
public partial class MainWindow
{
    private void SessionStrip_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.AddedItems.Count > 0) Shell.IsStartPageRequested = false;
        var selected =
            SessionStrip.SelectedItem as TerminalSessionViewModel;
        SynchronizeSessionNavigatorSelection(selected);
        UpdateSessionVisibility();
        if (selected is not null)
        {
            StatusText.Text = $"{selected.Title}: {selected.Status}";
            if (!_focusSessionAfterNavigatorCloses)
            {
                QueueTerminalFocus(selected);
            }
        }
    }

    private void SessionStrip_GotKeyboardFocus(
        object sender,
        KeyboardFocusChangedEventArgs e)
    {
        _ = sender;
        if (e.NewFocus is DependencyObject focused &&
            FindVisualAncestor<Button>(focused) is not null)
        {
            return;
        }

        if (SessionStrip.SelectedItem is TerminalSessionViewModel selected)
        {
            QueueTerminalFocus(selected);
        }
    }

    private void SessionNavigator_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        if (_updatingSessionSelection ||
            SessionNavigator.SelectedItem is not
                TerminalSessionViewModel selected ||
            !Sessions.Contains(selected))
        {
            return;
        }

        var selectionChanged =
            !ReferenceEquals(SessionStrip.SelectedItem, selected);
        _focusSessionAfterNavigatorCloses =
            SessionNavigator.IsDropDownOpen;
        if (selectionChanged)
        {
            _updatingSessionSelection = true;
            try
            {
                SessionStrip.SelectedItem = selected;
            }
            finally
            {
                _updatingSessionSelection = false;
            }
        }

        if (!_focusSessionAfterNavigatorCloses && !selectionChanged)
        {
            QueueTerminalFocus(selected);
        }
    }

    private void SessionNavigator_DropDownClosed(
        object sender,
        EventArgs e)
    {
        if (!_focusSessionAfterNavigatorCloses)
        {
            return;
        }

        _focusSessionAfterNavigatorCloses = false;
        if (SessionNavigator.SelectedItem is
                TerminalSessionViewModel selected &&
            ReferenceEquals(SessionStrip.SelectedItem, selected))
        {
            QueueTerminalFocus(selected);
        }
    }

    private void SynchronizeSessionNavigatorSelection(
        TerminalSessionViewModel? selected)
    {
        if (_updatingSessionSelection ||
            ReferenceEquals(SessionNavigator.SelectedItem, selected))
        {
            return;
        }

        _updatingSessionSelection = true;
        try
        {
            SessionNavigator.SelectedItem = selected;
        }
        finally
        {
            _updatingSessionSelection = false;
        }
    }

    private void SessionStrip_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _sessionDragStart = e.GetPosition(SessionStrip);
        _sessionDragCandidate = e.OriginalSource is DependencyObject source &&
                                FindVisualAncestor<Button>(source) is null
            ? GetSessionItem(source)
            : null;
        _dockFallbackTarget = SessionStrip.SelectedItem as TerminalSessionViewModel;
        if (ReferenceEquals(_dockFallbackTarget, _sessionDragCandidate))
        {
            _dockFallbackTarget = Sessions.FirstOrDefault(
                session => !ReferenceEquals(session, _sessionDragCandidate));
        }
    }

    private void SessionStrip_PreviewMouseLeftButtonUp(
        object sender,
        MouseButtonEventArgs e)
    {
        _ = sender;
        _sessionDragCandidate = null;
        if (e.OriginalSource is not DependencyObject source ||
            FindVisualAncestor<Button>(source) is not null ||
            GetSessionItem(source) is not { } selected)
        {
            return;
        }

        SessionStrip.SelectedItem = selected;
        Shell.IsStartPageRequested = false;
        UpdateSessionVisibility();
        QueueTerminalFocus(selected);
    }

    private void QueueTerminalFocus(TerminalSessionViewModel session)
    {
        var generation = ++_terminalFocusRequestGeneration;
        QueueTerminalFocusAttempt(session, generation, attempt: 0);
    }

    private void QueueTerminalFocusAttempt(
        TerminalSessionViewModel session,
        long generation,
        int attempt)
    {
        Dispatcher.BeginInvoke(
            () => RestoreTerminalFocus(session, generation, attempt),
            attempt == 0
                ? System.Windows.Threading.DispatcherPriority.Input
                : System.Windows.Threading.DispatcherPriority.ContextIdle);
    }

    private void RestoreTerminalFocus(
        TerminalSessionViewModel session,
        long generation,
        int attempt)
    {
        if (Shell.IsClosing || generation != _terminalFocusRequestGeneration ||
            !ReferenceEquals(SessionStrip.SelectedItem, session) ||
            !Sessions.Contains(session) ||
            Shell.IsStartPageRequested || session.LifecycleSnapshot.Phase != TerminalLifecyclePhase.Running ||
            !session.Host.IsAttached)
        {
            return;
        }

        if (!session.Host.FocusTerminal() && attempt < 2)
        {
            QueueTerminalFocusAttempt(session, generation, attempt + 1);
        }
    }

    private void SessionStrip_MouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _sessionDragCandidate is null)
        {
            return;
        }

        var current = e.GetPosition(SessionStrip);
        if (Math.Abs(current.X - _sessionDragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(current.Y - _sessionDragStart.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        var dragged = _sessionDragCandidate;
        _sessionDragCandidate = null;
        CaptureDockDragPaneBounds();
        foreach (var session in Sessions)
        {
            session.Host.SetTerminalVisible(false);
        }

        try
        {
            DragDrop.DoDragDrop(
                SessionStrip,
                new DataObject(typeof(TerminalSessionViewModel), dragged),
                DragDropEffects.Move | DragDropEffects.Copy);
        }
        finally
        {
            ResetDockTarget();
            _dockDragPaneBounds = [];
            _dockFallbackTarget = null;
            UpdateSessionVisibility();
        }
    }

    private void SessionStrip_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetData(typeof(TerminalSessionViewModel)) is TerminalSessionViewModel
            ? (IsCopyDrop(e) ? DragDropEffects.Copy : DragDropEffects.Move)
            : DragDropEffects.None;
        e.Handled = true;
    }

    private async void SessionStrip_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(typeof(TerminalSessionViewModel)) is not TerminalSessionViewModel dragged)
        {
            return;
        }

        var sourceIndex = Sessions.IndexOf(dragged);
        if (sourceIndex < 0)
        {
            return;
        }

        if (IsCopyDrop(e))
        {
            var insertionIndex = GetSessionInsertionIndex(e.OriginalSource, e);
            if (await DuplicateDraggedSessionAsync(dragged) is { } copy &&
                Shell.SessionStrip.PlanDrop(copy, insertionIndex) is { } copyPlan)
                await MoveSessionAsync(copy, copyPlan);
            e.Handled = true;
            return;
        }

        var plan = Shell.SessionStrip.PlanDrop(
            dragged,
            GetSessionInsertionIndex(e.OriginalSource, e));
        await MoveSessionAsync(dragged, plan!.Value);

        e.Handled = true;
    }

    private async void MoveSelectedSessionEarlier()
    {
        await MoveSelectedSessionAsync(SessionMoveDirection.Earlier);
    }

    private static bool IsCopyDrop(DragEventArgs e) => (e.KeyStates & DragDropKeyStates.ControlKey) != 0;

    private async Task<TerminalSessionViewModel?> DuplicateDraggedSessionAsync(TerminalSessionViewModel source)
    {
        if (!source.CanRelaunch) { StatusText.Text = "This externally owned session cannot be duplicated."; return null; }
        var id = Guid.NewGuid();
        return await OpenSessionAsync(source.Profile, id, includeInBroadcast: source.IncludeInBroadcast)
            ? Sessions.FirstOrDefault(session => session.Id == id) : null;
    }

    private async void MoveSelectedSessionLater()
    {
        await MoveSelectedSessionAsync(SessionMoveDirection.Later);
    }

    private async Task MoveSelectedSessionAsync(
        SessionMoveDirection direction)
    {
        if (SessionStrip.SelectedItem is TerminalSessionViewModel selected &&
            Shell.SessionStrip.PlanAdjacentMove(selected, direction) is { } plan)
        {
            await MoveSessionAsync(selected, plan);
        }
    }

    private async Task<bool> MoveSessionAsync(
        TerminalSessionViewModel session,
        SessionMovePlan plan)
    {
        using var transaction = await _workspaceTransactions.EnterAsync();
        if (!plan.ChangesOrder ||
            plan.SourceIndex < 0 ||
            plan.SourceIndex >= Sessions.Count ||
            plan.DestinationIndex < 0 ||
            plan.DestinationIndex >= Sessions.Count ||
            !ReferenceEquals(Sessions[plan.SourceIndex], session))
        {
            return false;
        }

        Sessions.Move(plan.SourceIndex, plan.DestinationIndex);
        SessionStrip.SelectedItem = session;
        CaptureOpenProfileIds();
        UpdateSessionVisibility();
        if (!await SaveWorkspaceAsync())
        {
            Sessions.Move(plan.DestinationIndex, plan.SourceIndex);
            SessionStrip.SelectedItem = session;
            CaptureOpenProfileIds();
            UpdateSessionVisibility();
            return false;
        }

        StatusText.Text =
            $"Moved {session.Title} to tab {plan.DestinationIndex + 1}.";
        return true;
    }

    private TerminalSessionViewModel? GetSessionItem(object originalSource)
    {
        return originalSource is DependencyObject dependencyObject
            ? (ItemsControl.ContainerFromElement(SessionStrip, dependencyObject) as ListBoxItem)
                ?.DataContext as TerminalSessionViewModel
            : null;
    }

    private int GetSessionInsertionIndex(object originalSource, DragEventArgs e)
    {
        if (originalSource is not DependencyObject dependencyObject ||
            ItemsControl.ContainerFromElement(SessionStrip, dependencyObject) is not ListBoxItem item)
        {
            return Sessions.Count;
        }

        var index = SessionStrip.ItemContainerGenerator.IndexFromContainer(item);
        return e.GetPosition(item).X >= item.ActualWidth / 2 ? index + 1 : index;
    }

    private static T? FindVisualAncestor<T>(DependencyObject? source)
        where T : DependencyObject
    {
        while (source is not null)
        {
            if (source is T match)
            {
                return match;
            }

            source = source switch
            {
                FrameworkContentElement content => content.Parent,
                Visual => VisualTreeHelper.GetParent(source),
                System.Windows.Media.Media3D.Visual3D => VisualTreeHelper.GetParent(source),
                _ => LogicalTreeHelper.GetParent(source)
            };
        }

        return null;
    }

    private void UpdateSessionVisibility()
    {
        if (Shell.IsStartPageRequested)
        {
            foreach (var session in Sessions)
            {
                session.Host.View.Visibility = Visibility.Hidden;
                session.Host.SetTerminalVisible(false);
            }
            Grid.SetRow(EmptyState, 0);
            Grid.SetColumn(EmptyState, 0);
            Grid.SetRowSpan(EmptyState, Math.Max(1, TerminalSurface.RowDefinitions.Count));
            Grid.SetColumnSpan(EmptyState, Math.Max(1, TerminalSurface.ColumnDefinitions.Count));
            EmptyState.Visibility = Visibility.Visible;
            Panel.SetZIndex(EmptyState, int.MaxValue);
            RefreshStartPage();
            return;
        }
        var selected = SessionStrip.SelectedItem as TerminalSessionViewModel;
        if (selected is null && Sessions.Count > 0)
        {
            selected = Sessions[0];
            SessionStrip.SelectedItem = selected;
        }

        var layout = _document.Settings.TerminalLayout;
        if (layout == TerminalLayoutMode.Docked)
        {
            RenderDockedLayout();
            UpdateSessionCommandAvailability(selected);
            UpdateBroadcastIndicators();
            return;
        }

        ClearDockedLayoutVisual();
        RemoveTerminalSplitters();
        ClearTerminalStatePresenters();
        _terminalPaneTargets.Clear();
        TerminalSurface.RowDefinitions.Clear();
        TerminalSurface.ColumnDefinitions.Clear();
        var tiled = layout != TerminalLayoutMode.Single;
        var visibleCount = tiled ? Sessions.Count : Math.Min(1, Sessions.Count);
        var columns = layout switch
        {
            TerminalLayoutMode.Columns => Math.Max(1, visibleCount),
            TerminalLayoutMode.Rows => 1,
            TerminalLayoutMode.Grid => Math.Max(1, (int)Math.Ceiling(Math.Sqrt(visibleCount))),
            _ => 1
        };
        var rows = layout switch
        {
            TerminalLayoutMode.Columns => 1,
            TerminalLayoutMode.Rows => Math.Max(1, visibleCount),
            TerminalLayoutMode.Grid => Math.Max(1, (int)Math.Ceiling((double)visibleCount / columns)),
            _ => 1
        };
        _terminalColumnCount = columns;
        _terminalRowCount = rows;
        _document.Settings.TerminalPaneLayouts.TryGetValue(layout, out var paneLayout);
        AddTerminalColumns(columns, paneLayout?.ColumnWeights);
        AddTerminalRows(rows, paneLayout?.RowWeights);

        for (var index = 0; index < Sessions.Count; index++)
        {
            var session = Sessions[index];
            EnsureTerminalSurfaceChild(session.Host.View);
            var visible = tiled || ReferenceEquals(session, selected);
            var unavailable = HasUnavailableTerminalState(session);
            var showHost = visible && !unavailable;
            session.Host.View.Visibility = showHost
                ? Visibility.Visible
                : Visibility.Hidden;
            session.Host.SetTerminalVisible(showHost);
            session.Host.View.Margin = tiled ? new Thickness(2) : new Thickness(0);
            Grid.SetRow(session.Host.View, tiled ? (index / columns) * 2 : 0);
            Grid.SetColumn(session.Host.View, tiled ? (index % columns) * 2 : 0);
            Panel.SetZIndex(
                session.Host.View,
                showHost ? Sessions.Count + 1 : 0);
            if (visible && unavailable)
            {
                var presenter = CreateTerminalStatePresenter(session);
                presenter.Margin = tiled
                    ? new Thickness(2)
                    : new Thickness(0);
                Grid.SetRow(
                    presenter,
                    tiled ? (index / columns) * 2 : 0);
                Grid.SetColumn(
                    presenter,
                    tiled ? (index % columns) * 2 : 0);
                Panel.SetZIndex(presenter, Sessions.Count + 2);
                _terminalStatePresenters.Add(presenter);
                TerminalSurface.Children.Add(presenter);
                _terminalPaneTargets[session.Id] = presenter;
            }
            else if (visible)
            {
                _terminalPaneTargets[session.Id] = session.Host.View;
            }
        }

        AddTerminalSplitters(tiled, rows, columns);
        Grid.SetRow(EmptyState, 0);
        Grid.SetColumn(EmptyState, 0);
        Grid.SetRowSpan(EmptyState, TerminalSurface.RowDefinitions.Count);
        Grid.SetColumnSpan(EmptyState, TerminalSurface.ColumnDefinitions.Count);
        var showEmptyState =
            Sessions.Count == 0 &&
            _document.ShellPreferences.ShowStartPage;
        EmptyState.Visibility = showEmptyState
            ? Visibility.Visible
            : Visibility.Collapsed;
        Panel.SetZIndex(EmptyState, showEmptyState ? 10 : -1);
        Grid.SetRow(DockPreview, 0);
        Grid.SetColumn(DockPreview, 0);
        Grid.SetRowSpan(DockPreview, TerminalSurface.RowDefinitions.Count);
        Grid.SetColumnSpan(DockPreview, TerminalSurface.ColumnDefinitions.Count);
        UpdateSessionCommandAvailability(selected);
        UpdateBroadcastIndicators();
    }

    private void UpdateSessionCommandAvailability(TerminalSessionViewModel? selected)
    {
        // Command-bound menus and buttons follow the snapshot through the
        // registry; containers without a command are updated here.
        var availability = Shell.SessionStrip.RefreshAvailability(
            selected,
            SupportsSessionAction);
        DockSessionMenu.IsEnabled = availability.CanDock;
        SessionActionsButton.IsEnabled = availability.HasSelection;
        SendKeyMenu.IsEnabled = availability.CanSendKey;
        RefreshCommandAvailability();
    }

    private TerminalBackendDescriptor? ResolveSessionBackend(
        TerminalSessionViewModel session)
    {
        return session.Profile
            .ResolveTerminalBackend(_terminalBackends.Descriptors)
            .Backend;
    }

    private bool SupportsSessionAction(
        TerminalSessionViewModel session,
        TerminalBackendAction action)
    {
        var backend = ResolveSessionBackend(session);
        return backend is not null &&
            TerminalBackendActionPolicy.Evaluate(backend, action).IsAvailable;
    }
}
