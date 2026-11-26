using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using NmTputty.App.Interop;
using NmTputty.App.ViewModels;

namespace NmTputty.App;

// Contextual tab actions: one menu shared by the tab right-click, Shift+F10
// and the session header's "More tab actions" button. Every item acts on the
// tab the menu was opened for, through the existing Session handlers.
public partial class MainWindow
{
    /// <summary>
    /// Creates the tab-actions menu for <paramref name="session"/>, anchored
    /// below <paramref name="placementTarget"/>. The caller opens it.
    /// </summary>
    internal ContextMenu CreateSessionTabContextMenu(
        TerminalSessionViewModel session,
        UIElement placementTarget)
    {
        var menu = (ContextMenu)FindResource("SessionTabContextMenu");
        menu.Tag = session;
        menu.DataContext = session;
        menu.PlacementTarget = placementTarget;
        menu.Placement = PlacementMode.Bottom;
        return menu;
    }

    private void SessionActionsButton_Click(object sender, RoutedEventArgs e)
    {
        _ = e;
        if (sender is not Button button ||
            SessionStrip.SelectedItem is not TerminalSessionViewModel session)
        {
            return;
        }

        CreateSessionTabContextMenu(session, button).IsOpen = true;
    }

    private void SessionTabContextMenu_Opened(object sender, RoutedEventArgs e)
    {
        _ = e;
        if (sender is not ContextMenu menu ||
            ResolveTabMenuSession(menu) is not { } session)
        {
            return;
        }

        // Selecting the tab refreshes the Session menu's availability, which
        // the tab menu mirrors so both entry points agree.
        if (!ReferenceEquals(SessionStrip.SelectedItem, session))
        {
            SessionStrip.SelectedItem = session;
        }

        UpdateSessionCommandAvailability(session);
        foreach (var item in menu.Items.OfType<MenuItem>())
        {
            item.IsEnabled = AutomationProperties.GetAutomationId(item) switch
            {
                "RenameSessionTabMenuItem" => RenameSessionMenu.IsEnabled,
                "DuplicateSessionTabMenuItem" => DuplicateSessionMenu.IsEnabled,
                "ReconnectSessionTabMenuItem" => ReconnectSessionMenu.IsEnabled,
                "DetachSessionTabMenuItem" => DetachSessionMenu.IsEnabled,
                "PuttySystemMenuTabMenuItem" => PuttySystemMenu.IsEnabled,
                "TerminalSettingsTabMenuItem" => TerminalSettingsMenu.IsEnabled,
                "MoveSessionLeftTabMenuItem" => MoveSessionEarlierMenu.IsEnabled,
                "MoveSessionRightTabMenuItem" => MoveSessionLaterMenu.IsEnabled,
                "DockSessionTabMenuItem" => DockSessionMenu.IsEnabled,
                _ => true,
            };
        }
    }

    private void SessionTabRename_Click(object sender, RoutedEventArgs e) =>
        RunTabAction(sender, () => RenameSession_Click(this, e));

    private void SessionTabDuplicate_Click(object sender, RoutedEventArgs e) =>
        RunTabAction(sender, () => DuplicateSession_Click(this, e));

    private void SessionTabReconnect_Click(object sender, RoutedEventArgs e) =>
        RunTabAction(sender, () => Reconnect_Click(this, e));

    private void SessionTabDetach_Click(object sender, RoutedEventArgs e) =>
        RunTabAction(sender, () => Detach_Click(this, e));

    private void SessionTabTerminalSettings_Click(object sender, RoutedEventArgs e) =>
        RunTabAction(sender, () => TerminalSettings_Click(this, e));

    private void SessionTabMoveLeft_Click(object sender, RoutedEventArgs e) =>
        RunTabAction(sender, () => MoveSessionEarlier_Click(this, e));

    private void SessionTabMoveRight_Click(object sender, RoutedEventArgs e) =>
        RunTabAction(sender, () => MoveSessionLater_Click(this, e));

    private void SessionTabClose_Click(object sender, RoutedEventArgs e) =>
        RunTabAction(sender, () => CloseSession_Click(this, e));

    private void SessionTabPuttyMenu_Click(object sender, RoutedEventArgs e)
    {
        _ = e;
        if (sender is not MenuItem item ||
            FindTabMenu(item) is not { } menu ||
            ResolveTabMenuSession(menu) is not { } session ||
            !Sessions.Contains(session))
        {
            return;
        }

        SessionStrip.SelectedItem = session;
        ShowPuttySystemMenu(session, AnchorBelow(menu.PlacementTarget));
    }

    private void SessionTabDock_SubmenuOpened(object sender, RoutedEventArgs e)
    {
        _ = e;
        if (sender is not MenuItem dockMenu ||
            FindTabMenu(dockMenu) is not { } menu ||
            ResolveTabMenuSession(menu) is not { } session ||
            !Sessions.Contains(session))
        {
            return;
        }

        SessionStrip.SelectedItem = session;
        FillDockMenu(dockMenu);
    }

    private void RunTabAction(object sender, Action execute)
    {
        if (_closing ||
            sender is not MenuItem item ||
            FindTabMenu(item) is not { } menu ||
            ResolveTabMenuSession(menu) is not { } session ||
            !Sessions.Contains(session))
        {
            return;
        }

        SessionStrip.SelectedItem = session;
        execute();
    }

    private static TerminalSessionViewModel? ResolveTabMenuSession(
        ContextMenu menu)
    {
        return menu.Tag as TerminalSessionViewModel ??
            (menu.PlacementTarget as FrameworkElement)?.DataContext
                as TerminalSessionViewModel ??
            menu.DataContext as TerminalSessionViewModel;
    }

    private static ContextMenu? FindTabMenu(DependencyObject item)
    {
        for (DependencyObject? current = item;
             current is not null;
             current = LogicalTreeHelper.GetParent(current))
        {
            if (current is ContextMenu menu)
            {
                return menu;
            }
        }

        return null;
    }

    private static NativeMenuAnchor? AnchorBelow(UIElement? target)
    {
        if (target is not FrameworkElement element ||
            PresentationSource.FromVisual(element) is null)
        {
            return null;
        }

        var point = element.PointToScreen(new Point(0, element.ActualHeight));
        if (!double.IsFinite(point.X) || !double.IsFinite(point.Y))
        {
            return null;
        }

        return new NativeMenuAnchor(
            (int)Math.Clamp(Math.Round(point.X), int.MinValue, int.MaxValue),
            (int)Math.Clamp(Math.Round(point.Y), int.MinValue, int.MaxValue));
    }
}
