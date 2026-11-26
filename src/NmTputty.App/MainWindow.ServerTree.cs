using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using NmTputty.App.Interop;
using NmTputty.App.Services;
using NmTputty.App.ViewModels;
using NmTputty.Core.Automation;
using NmTputty.Core.Commands;
using NmTputty.Core.Models;
using NmTputty.Core.Services;
using NmTputty.Core.Sources;
using NmTputty.Core.Terminal;

namespace NmTputty.App;

// Server tree: selection, multi-highlight, drag/drop, filtering, sorting and
// open-session indicators.
public partial class MainWindow
{
    private void ServerTree_SelectedItemChanged(
        object sender,
        RoutedPropertyChangedEventArgs<object> e)
    {
        var tree = Shell.ServerTree;
        tree.SelectedItem = e.NewValue as TreeItemViewModel;
        if (!tree.IsRebuilding && !tree.IsChangingHighlight && tree.SelectedItem is { } item)
            tree.Highlight(item, Keyboard.Modifiers.HasFlag(ModifierKeys.Control), Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
        UpdateTreeSelectionActions();
    }

    private void UpdateTreeSelectionActions()
    {
        var tree = Shell.ServerTree;
        tree.RefreshSelectionActions();
        var contextActions =
            TreeContextMenuSelection.GetActionState(tree.SelectedItem);
        ServerPropertiesContextMenu.Visibility =
            contextActions.ShowServerProperties
                ? Visibility.Visible
                : Visibility.Collapsed;
        ServerPropertiesContextSeparator.Visibility =
            ServerPropertiesContextMenu.Visibility;
        RenameFolderContextMenu.Visibility =
            contextActions.ShowFolderRename
                ? Visibility.Visible
                : Visibility.Collapsed;
        RefreshCommandAvailability();
    }

    private async void MoveSelectedTreeItem()
    {
        var item = Shell.ServerTree.SelectedItem;
        if (item is null)
        {
            return;
        }

        IReadOnlyList<ConnectionTreeMoveDestination> destinations;
        try
        {
            destinations = Shell.ServerTree.GetMoveDestinations(item);
        }
        catch (InvalidOperationException exception)
        {
            StatusText.Text = exception.Message;
            RebuildTree(SearchText.Text);
            return;
        }

        if (destinations.Count == 0)
        {
            StatusText.Text =
                $"{item.Name} has no other valid destination.";
            UpdateTreeSelectionActions();
            return;
        }

        var dialog = new MoveTreeItemWindow(item.Name, destinations)
        {
            Owner = this,
        };
        if (dialog.ShowDialog() != true ||
            dialog.SelectedDestination is not { } destination)
        {
            return;
        }

        await MoveTreeItemAsync(
            item,
            destination.FolderId,
            destination.DisplayName);
    }

    private void BatchSelection_Changed(object sender, RoutedEventArgs e)
    {
        if (Shell.ServerTree.IsUpdatingBatchSelection ||
            sender is not CheckBox { Tag: TreeItemViewModel item } checkBox)
        {
            return;
        }

        Shell.ServerTree.SetBatchSelection(item, checkBox.IsChecked == true);
        RefreshBatchSelection();
        e.Handled = true;
    }

    private async void ServerTree_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _treeDragStart = e.GetPosition(ServerTree);
        _treeDragCandidate = null;
        if (e.OriginalSource is not DependencyObject source ||
            FindVisualAncestor<ToggleButton>(source) is not null ||
            GetTreeViewItem(source) is not { DataContext: TreeItemViewModel item } container)
        {
            return;
        }

        _treeDragCandidate = item;
        var modifiers = Keyboard.Modifiers;
        Shell.ServerTree.Highlight(item, modifiers.HasFlag(ModifierKeys.Control), modifiers.HasFlag(ModifierKeys.Shift));
        Shell.ServerTree.IsChangingHighlight = true;
        try
        {
            container.IsSelected = true;
            _ = container.Focus();
        }
        finally
        {
            Shell.ServerTree.IsChangingHighlight = false;
        }
        e.Handled = true;

        // The preview handler consumes the input to manage tree selection.
        if (e.ClickCount != 2 || modifiers != ModifierKeys.None)
        {
            return;
        }

        _treeDragCandidate = null;
        if (item.Profile is ConnectionProfile profile)
        {
            await OpenSessionAsync(profile);
        }
        else if (container.HasItems)
        {
            container.SetCurrentValue(TreeViewItem.IsExpandedProperty, !container.IsExpanded);
        }
    }

    private void ServerTree_PreviewMouseRightButtonDown(
        object sender,
        MouseButtonEventArgs e)
    {
        if (GetTreeItem(e.OriginalSource) is { } item && !Shell.ServerTree.IsHighlighted(item))
            Shell.ServerTree.Highlight(item, false, false);
        Shell.ServerTree.IsChangingHighlight = true;
        try
        {
            _ = sender;
            _ = TreeContextMenuSelection.TrySelectItem(
                ServerTree,
                e.OriginalSource);
        }
        finally { Shell.ServerTree.IsChangingHighlight = false; }
    }

    private void ServerTree_MouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _treeDragCandidate is null)
        {
            return;
        }

        var current = e.GetPosition(ServerTree);
        if (Math.Abs(current.X - _treeDragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(current.Y - _treeDragStart.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        var dragged = _treeDragCandidate;
        _treeDragCandidate = null;
        try
        {
            DragDrop.DoDragDrop(
                ServerTree,
                new DataObject(typeof(TreeItemViewModel), dragged),
                DragDropEffects.Move | DragDropEffects.Copy);
        }
        finally
        {
            SetTreeDropIndicator(null);
        }
    }

    private void ServerTree_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(typeof(TreeItemViewModel)) is not TreeItemViewModel dragged)
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        var action = ResolveTreeDropAction(dragged, e.OriginalSource, e);
        SetTreeDropIndicator(action);
        e.Effects = action is not null
            ? (IsCopyDrop(e) ? DragDropEffects.Copy : DragDropEffects.Move)
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void ServerTree_DragLeave(object sender, DragEventArgs e)
    {
        _ = sender;
        _ = e;
        SetTreeDropIndicator(null);
    }

    private async void ServerTree_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(typeof(TreeItemViewModel)) is not TreeItemViewModel dragged)
        {
            return;
        }

        var action = ResolveTreeDropAction(dragged, e.OriginalSource, e);
        SetTreeDropIndicator(null);
        if (action is null)
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        var copy = IsCopyDrop(e);
        var moved = copy ? await DuplicateTreeDropAsync(dragged, action) : await ReorderTreeItemAsync(dragged, action);

        e.Effects = moved
            ? (copy ? DragDropEffects.Copy : DragDropEffects.Move)
            : DragDropEffects.None;
        e.Handled = true;
    }

    private TreeDropAction? ResolveTreeDropAction(
        TreeItemViewModel dragged,
        object originalSource,
        DragEventArgs e)
    {
        var targetContainer = GetTreeViewItem(originalSource);
        var target = targetContainer?.DataContext as TreeItemViewModel;
        if (target is null || targetContainer is null)
        {
            return new TreeDropAction(
                null,
                TreeDropPlacement.After,
                null,
                null);
        }

        if (!IsCopyDrop(e) && (ReferenceEquals(dragged, target) ||
            (dragged.Folder?.Id ?? dragged.Profile?.Id) ==
            (target.Folder?.Id ?? target.Profile?.Id)))
        {
            return null;
        }

        if (target.Folder is ConnectionFolder targetFolder)
        {
            var targetSurface = GetTreeItemHeaderSurface(targetContainer);
            var position = e.GetPosition(targetSurface).Y /
                Math.Max(1, targetSurface.ActualHeight);
            var placement = position < 0.3
                ? TreeDropPlacement.Before
                : position > 0.7
                    ? TreeDropPlacement.After
                    : TreeDropPlacement.Inside;
            var destinationFolderId = placement == TreeDropPlacement.Inside
                ? targetFolder.Id
                : targetFolder.ParentId;
            var canMove = IsCopyDrop(e) || (placement == TreeDropPlacement.Inside
                ? Shell.ServerTree.CanMoveTo(dragged, destinationFolderId)
                : Shell.ServerTree.CanManuallyMoveTo(
                    dragged,
                    destinationFolderId));
            return canMove
                ? new TreeDropAction(
                    target,
                    placement,
                    destinationFolderId,
                    placement == TreeDropPlacement.Inside
                        ? null
                        : targetFolder.Id)
                : null;
        }

        if (target.Profile is ConnectionProfile targetProfile)
        {
            var destinationFolderId = targetProfile.FolderId;
            if (!IsCopyDrop(e) && !Shell.ServerTree.CanManuallyMoveTo(
                    dragged,
                    destinationFolderId))
            {
                return null;
            }

            var targetSurface = GetTreeItemHeaderSurface(targetContainer);
            var placement = e.GetPosition(targetSurface).Y <
                targetSurface.ActualHeight / 2
                ? TreeDropPlacement.Before
                : TreeDropPlacement.After;
            return new TreeDropAction(
                target,
                placement,
                destinationFolderId,
                targetProfile.Id);
        }

        return null;
    }

    private void SetTreeDropIndicator(TreeDropAction? action)
    {
        if (_treeDropIndicatorTarget is not null)
        {
            _treeDropIndicatorTarget.DropIndicator = TreeDropIndicator.None;
        }

        _treeDropIndicatorTarget = action?.Target;
        if (_treeDropIndicatorTarget is null)
        {
            return;
        }

        _treeDropIndicatorTarget.DropIndicator = action!.Placement switch
        {
            TreeDropPlacement.Before => TreeDropIndicator.Before,
            TreeDropPlacement.After => TreeDropIndicator.After,
            TreeDropPlacement.Inside => TreeDropIndicator.Inside,
            _ => TreeDropIndicator.None,
        };
    }

    private async Task<bool> ReorderTreeItemAsync(
        TreeItemViewModel item,
        TreeDropAction action)
    {
        var itemId = item.Folder?.Id ?? item.Profile?.Id;
        if (itemId is not Guid id)
        {
            return false;
        }

        var expandedDestinationIds = Shell.ServerTree.GetFolderAndAncestorIds(
            action.DestinationFolderId);
        try
        {
            var preparedShellPreferences =
                CreateExpandedFolderPreferences(
                    _document.Folders,
                    expandedDestinationIds);
            await _treeCommit.ReorderTreeItemAsync(
                _document,
                id,
                action.DestinationFolderId,
                action.RelativeItemId,
                insertAfter: action.Placement == TreeDropPlacement.After,
                preparedShellPreferences);
            foreach (var expandedFolder in _document.Folders.Where(folder =>
                         expandedDestinationIds.Contains(folder.Id)))
            {
                expandedFolder.IsExpanded = true;
            }

            StatusText.Text = action.Target is null
                ? $"Moved {item.Name} to the end of the top level. " +
                  "Tree sort is now Manual."
                : $"Moved {item.Name} " +
                  $"{action.Placement.ToString().ToLowerInvariant()} " +
                  $"{action.Target.Name}. Tree sort is now Manual.";
            RebuildTree(SearchText.Text, id);
            return true;
        }
        catch (InvalidOperationException exception)
        {
            StatusText.Text = exception.Message;
            RebuildTree(SearchText.Text, id);
            return false;
        }
        catch (Exception exception)
        {
            ShowWorkspaceSaveFailure(exception);
            RebuildTree(SearchText.Text, id);
            return false;
        }
    }

    private async Task<bool> DuplicateTreeDropAsync(TreeItemViewModel item, TreeDropAction action)
    {
        try
        {
            var ids = Shell.ServerTree.IsHighlighted(item) ? Shell.ServerTree.HighlightedRoots() : [ServerTreeViewModel.ItemId(item)];
            var copies = await _treeCommit.DuplicateAsync(_document, ids, action.DestinationFolderId,
                action.RelativeItemId, action.Placement == TreeDropPlacement.After);
            RebuildTree(SearchText.Text, copies[0]);
            Shell.ServerTree.SetHighlights(copies);
            StatusText.Text = $"Copied {copies.Count} item(s).";
            return true;
        }
        catch (Exception exception) { ShowWorkspaceSaveFailure(exception); return false; }
    }

    private async Task<bool> MoveTreeItemAsync(
        TreeItemViewModel item,
        Guid? targetFolderId,
        string targetDisplayName)
    {
        var itemId = item.Folder?.Id ?? item.Profile?.Id;
        if (itemId is null ||
            !Shell.ServerTree.CanMoveTo(item, targetFolderId))
        {
            StatusText.Text =
                $"{item.Name} is already in that location or cannot be moved there.";
            return false;
        }

        var expandedDestinationIds =
            Shell.ServerTree.GetFolderAndAncestorIds(targetFolderId);
        try
        {
            var preparedShellPreferences =
                CreateExpandedFolderPreferences(
                    _document.Folders,
                    expandedDestinationIds);
            if (item.Folder is ConnectionFolder folder)
            {
                await _treeCommit.MoveFolderAsync(
                    _document,
                    folder.Id,
                    targetFolderId,
                    preparedShellPreferences);
            }
            else if (item.Profile is ConnectionProfile profile)
            {
                await _treeCommit.MoveProfileAsync(
                    _document,
                    profile.Id,
                    targetFolderId,
                    preparedShellPreferences);
            }

            foreach (var expandedFolder in _document.Folders.Where(folder =>
                         expandedDestinationIds.Contains(folder.Id)))
            {
                expandedFolder.IsExpanded = true;
            }

            StatusText.Text =
                $"Moved {item.Name} to {targetDisplayName}.";
            RebuildTree(SearchText.Text, itemId);
            return true;
        }
        catch (InvalidOperationException exception)
        {
            StatusText.Text = exception.Message;
            RebuildTree(SearchText.Text, itemId);
            return false;
        }
        catch (Exception exception)
        {
            ShowWorkspaceSaveFailure(exception);
            RebuildTree(SearchText.Text, itemId);
            return false;
        }
    }

    private TreeItemViewModel? GetTreeItem(object originalSource)
    {
        return GetTreeViewItem(originalSource)?.DataContext as
            TreeItemViewModel;
    }

    private TreeViewItem? GetTreeViewItem(object originalSource)
        => TreeContextMenuSelection.FindItem(ServerTree, originalSource);

    private static FrameworkElement GetTreeItemHeaderSurface(
        TreeViewItem item)
    {
        return item.Template.FindName("HeaderSurface", item) as
            FrameworkElement ?? item;
    }

    private void SearchText_Changed(object sender, TextChangedEventArgs e)
    {
        RebuildTree(SearchText.Text);
    }

    private void RebuildTree(
        string? filter = null,
        Guid? selectedItemId = null)
    {
        var tree = Shell.ServerTree;
        tree.IsRebuilding = true;
        selectedItemId = tree.Rebuild(filter, selectedItemId);
        RefreshBatchSelection();
        RefreshTreeOpenIndicators();
        RefreshSessionColorTags();
        tree.RestoreHighlights(selectedItemId);
        tree.IsRebuilding = false;
        UpdateTreeSelectionActions();
        RefreshStartPage();
    }

    /// <summary>
    /// Marks saved servers that currently have an open session tab so the
    /// tree can show a live indicator. Runs on every tree rebuild and
    /// whenever a tab opens or closes.
    /// </summary>
    private void RefreshTreeOpenIndicators() =>
        Shell.ServerTree.RefreshOpenIndicators(Sessions);

    /// <summary>
    /// Gives each open tab the colour tag inherited from its saved server's
    /// folder. Runs on every tree rebuild (folder edits, moves, imports) and
    /// whenever a tab opens. Temporary sessions stay untagged.
    /// </summary>
    private void RefreshSessionColorTags() =>
        Shell.SessionStrip.RefreshColorTags(_document);

    /// <summary>
    /// The "+" button after the last tab runs the Quick connect command by
    /// its stable ID, so it follows wherever Quick connect is presented.
    /// </summary>
    private void NewSessionTab_Click(object sender, RoutedEventArgs e)
    {
        _ = sender;
        e.Handled = true;
        Shell.Commands.Invoke(ShellCommandIds.ServerQuickConnectFocus);
    }

    private void RefreshBatchSelection()
    {
        Shell.ServerTree.RefreshBatchSelection();
        RefreshCommandAvailability();
    }
}
