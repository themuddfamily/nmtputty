using NmTputty.App.ViewModels;

namespace NmTputty.App.Services;

internal static class TreeSearchFilter
{
    public static TreeItemViewModel? Apply(
        TreeItemViewModel source,
        string? filter)
    {
        ArgumentNullException.ThrowIfNull(source);
        var term = filter?.Trim();
        return string.IsNullOrEmpty(term)
            ? source
            : ApplyCore(source, term);
    }

    private static TreeItemViewModel? ApplyCore(
        TreeItemViewModel source,
        string term)
    {
        var directMatch =
            source.Name.Contains(
                term,
                StringComparison.CurrentCultureIgnoreCase) ||
            source.Profile is not null &&
            source.Detail.Contains(
                term,
                StringComparison.CurrentCultureIgnoreCase);
        if (source.Profile is not null)
        {
            return directMatch
                ? new TreeItemViewModel(
                    source.Profile,
                    TreeSearchMatchKind.Direct)
                : null;
        }

        var filteredChildren = source.Children
            .Select(child => ApplyCore(child, term))
            .Where(child => child is not null)
            .Cast<TreeItemViewModel>()
            .ToArray();
        if (!directMatch && filteredChildren.Length == 0)
        {
            return null;
        }

        var copy = new TreeItemViewModel(
            source.Folder!,
            source.IsExpanded,
            persistExpansion: false,
            directMatch
                ? TreeSearchMatchKind.Direct
                : TreeSearchMatchKind.Descendant);
        foreach (var child in filteredChildren)
        {
            copy.Children.Add(child);
        }

        copy.IsExpanded = copy.Children.Count > 0;
        return copy;
    }
}
