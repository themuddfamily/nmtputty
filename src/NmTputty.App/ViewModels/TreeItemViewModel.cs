using System.Collections.ObjectModel;
using NmTputty.Core.Models;

namespace NmTputty.App.ViewModels;

public enum TreeSearchMatchKind
{
    None,
    Direct,
    Descendant,
}

public enum TreeDropIndicator
{
    None,
    Before,
    After,
    Inside,
}

public sealed class TreeItemViewModel : ObservableObject
{
    private bool _isExpanded;
    private bool _isSelected;
    private bool _isHighlighted;
    private bool? _isBatchSelected;
    private TreeDropIndicator _dropIndicator;
    private readonly bool _persistExpansion;

    public TreeItemViewModel(
        ConnectionFolder folder,
        bool? isExpanded = null,
        bool persistExpansion = true,
        TreeSearchMatchKind searchMatchKind = TreeSearchMatchKind.None)
    {
        Folder = folder;
        _isExpanded = isExpanded ?? folder.IsExpanded;
        _persistExpansion = persistExpansion;
        SearchMatchKind = searchMatchKind;
    }

    public TreeItemViewModel(
        ConnectionProfile profile,
        TreeSearchMatchKind searchMatchKind = TreeSearchMatchKind.None)
    {
        Profile = profile;
        SearchMatchKind = searchMatchKind;
    }

    public ConnectionFolder? Folder { get; }

    public ConnectionProfile? Profile { get; }

    public ObservableCollection<TreeItemViewModel> Children { get; } = [];

    public string Name => Folder?.Name ?? Profile?.Name ?? string.Empty;

    public string Glyph => Folder is not null ? "\uE8B7" : "\uE968";

    public string Detail => Profile is null
        ? $"{Children.Count} item{(Children.Count == 1 ? string.Empty : "s")}"
        : BuildProfileDetail(Profile);

    public TreeSearchMatchKind SearchMatchKind { get; }

    public string AutomationHelpText => SearchMatchKind switch
    {
        TreeSearchMatchKind.Direct =>
            $"{Detail}. Matches the current search.",
        TreeSearchMatchKind.Descendant =>
            $"{Detail}. Contains matching sessions.",
        _ => Detail,
    };

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (SetProperty(ref _isExpanded, value)
                && _persistExpansion
                && Folder is not null)
            {
                Folder.IsExpanded = value;
            }
        }
    }

    public bool? IsBatchSelected
    {
        get => _isBatchSelected;
        set => SetProperty(ref _isBatchSelected, value);
    }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    public bool IsHighlighted
    {
        get => _isHighlighted;
        set => SetProperty(ref _isHighlighted, value);
    }

    public TreeDropIndicator DropIndicator
    {
        get => _dropIndicator;
        set => SetProperty(ref _dropIndicator, value);
    }

    private static string BuildProfileDetail(ConnectionProfile profile)
    {
        var endpoint = string.IsNullOrWhiteSpace(profile.Host)
            ? profile.PuttySessionName
            : profile.Host;
        return profile.IncludeInBatch
            ? endpoint
            : $"{endpoint} · batch off";
    }
}
