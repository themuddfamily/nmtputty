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
        ArgumentNullException.ThrowIfNull(tree);

        if (originalSource is not DependencyObject source ||
            ItemsControl.ContainerFromElement(tree, source) is not
                TreeViewItem item)
        {
            return false;
        }

        item.IsSelected = true;
        _ = item.Focus();
        return true;
    }
}
