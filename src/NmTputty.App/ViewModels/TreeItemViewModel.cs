using System.Collections.ObjectModel;
using NmTputty.App.Services;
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
    private int _openSessionCount;
    private FolderColorTag _colorTag;
    private readonly bool _persistExpansion;

    public TreeItemViewModel(
        ConnectionFolder folder,
        bool? isExpanded = null,
        bool persistExpansion = true,
        TreeSearchMatchKind searchMatchKind = TreeSearchMatchKind.None)
    {
        Folder = folder;
        _colorTag = FolderColorTags.Normalize(folder.Color);
        _isExpanded = isExpanded ?? folder.IsExpanded;
        _persistExpansion = persistExpansion;
        SearchMatchKind = searchMatchKind;
        Children.CollectionChanged += (_, _) => OnPropertyChanged(nameof(Glyph));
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

    /// <summary>
    /// An open or closed folder glyph, or the server's protocol glyph.
    /// </summary>
    public string Glyph => Folder is not null
        ? IsExpanded && Children.Count > 0 ? ConnectionProtocolGlyphs.FolderOpen : ConnectionProtocolGlyphs.Folder
        : ConnectionProtocolGlyphs.For(Profile!.Protocol);

    public string Detail => Profile is null
        ? $"{Children.Count} item{(Children.Count == 1 ? string.Empty : "s")}"
        : BuildProfileDetail(Profile);

    /// <summary>The number of open session tabs for this saved server.</summary>
    public int OpenSessionCount
    {
        get => _openSessionCount;
        set
        {
            var count = Profile is null ? 0 : Math.Max(0, value);
            if (SetProperty(ref _openSessionCount, count))
            {
                OnPropertyChanged(nameof(IsOpen));
                OnPropertyChanged(nameof(AutomationHelpText));
                OnPropertyChanged(nameof(ToolTipText));
            }
        }
    }

    /// <summary>
    /// A folder's own colour tag, shown as a swatch in the tree. Servers keep
    /// <see cref="FolderColorTag.None"/>; their inherited tag shows on tabs.
    /// </summary>
    public FolderColorTag ColorTag
    {
        get => _colorTag;
        set
        {
            var tag = Folder is null ? FolderColorTag.None : FolderColorTags.Normalize(value);
            if (SetProperty(ref _colorTag, tag))
            {
                OnPropertyChanged(nameof(ToolTipText));
            }
        }
    }

    /// <summary>True while at least one tab is open for this saved server.</summary>
    public bool IsOpen => _openSessionCount > 0;

    /// <summary>
    /// Hover summary: host, user, port and protocol for a server, or the item
    /// count for a folder. Never includes credentials, scripts or arguments.
    /// </summary>
    public string ToolTipText => (Profile is null
        ? $"{Name}\n{Detail}"
        : BuildProfileToolTip(Profile, _openSessionCount)) +
        (_colorTag == FolderColorTag.None ? string.Empty : $"\nColour tag: {_colorTag}");

    public TreeSearchMatchKind SearchMatchKind { get; }

    public string AutomationHelpText => SearchMatchKind switch
    {
        TreeSearchMatchKind.Direct =>
            $"{Detail}{OpenSuffix}. Matches the current search.",
        TreeSearchMatchKind.Descendant =>
            $"{Detail}{OpenSuffix}. Contains matching sessions.",
        _ => Detail + OpenSuffix,
    };

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (SetProperty(ref _isExpanded, value) && Folder is not null)
            {
                OnPropertyChanged(nameof(Glyph));
                if (_persistExpansion)
                {
                    Folder.IsExpanded = value;
                }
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

    private string OpenSuffix => IsOpen ? $". {OpenSessionText(_openSessionCount)}" : string.Empty;

    private static string OpenSessionText(int count) =>
        count == 1 ? "Open in 1 tab" : $"Open in {count} tabs";

    private static string BuildProfileToolTip(ConnectionProfile profile, int openSessionCount)
    {
        var lines = new List<string> { profile.Name };
        if (!string.IsNullOrWhiteSpace(profile.Host))
        {
            lines.Add($"Host: {profile.Host}");
        }

        if (!string.IsNullOrWhiteSpace(profile.PuttySessionName))
        {
            lines.Add($"Saved session: {profile.PuttySessionName}");
        }

        if (ConnectionProtocolTraits.UsesUsername(profile.Protocol) &&
            !string.IsNullOrWhiteSpace(profile.Username))
        {
            lines.Add($"User: {profile.Username}");
        }

        if (ConnectionProtocolTraits.UsesNetworkPort(profile.Protocol) &&
            (profile.Port ?? ConnectionProtocolTraits.DefaultPort(profile.Protocol)) is int port)
        {
            lines.Add($"Port: {port}");
        }

        lines.Add($"Protocol: {ConnectionProtocolOption.For(profile.Protocol).DisplayName}");
        if (!profile.IncludeInBatch)
        {
            lines.Add("Batch connect: off");
        }

        if (openSessionCount > 0)
        {
            lines.Add(OpenSessionText(openSessionCount));
        }

        return string.Join("\n", lines);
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
