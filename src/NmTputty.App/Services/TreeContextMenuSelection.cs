using System.Windows;
using System.Windows.Controls;
using NmTputty.App.ViewModels;

namespace NmTputty.App.Services;

internal static class TreeContextMenuSelection
{
    internal readonly record struct ActionState(
        bool ShowServerProperties,
        bool ShowFolderRename);

    internal static ActionState GetActionState(TreeItemViewModel? item) =>
        new(
            ShowServerProperties: item?.Profile is not null,
            ShowFolderRename: item?.Folder is not null);

    internal static bool TrySelectItem(
        TreeView tree,
        object? originalSource)
    {
        if (FindItem(tree, originalSource) is not { } item)
        {
            return false;
        }

        item.IsSelected = true;
        _ = item.Focus();
        return true;
    }

    internal static TreeViewItem? FindItem(TreeView tree, object? originalSource)
    {
        ArgumentNullException.ThrowIfNull(tree);
        return originalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(null, source) is TreeViewItem item &&
            tree.IsAncestorOf(item)
                ? item
                : null;
    }
}
