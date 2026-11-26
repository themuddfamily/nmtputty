using System.ComponentModel;
using System.Windows.Input;
using NmTputty.Core.Commands;
using NmTputty.Core.Models;

namespace NmTputty.App.ViewModels;

/// <summary>
/// The single definition of a shell command: identity, presentation,
/// availability with its explanation, and the action it runs.
/// </summary>
public sealed class ShellCommandDefinition
{
    public ShellCommandDefinition(
        string id,
        string displayName,
        string category,
        Action execute)
    {
        Id = id ?? throw new ArgumentNullException(nameof(id));
        DisplayName = displayName ??
            throw new ArgumentNullException(nameof(displayName));
        Category = category ?? throw new ArgumentNullException(nameof(category));
        Execute = execute ?? throw new ArgumentNullException(nameof(execute));
    }

    public string Id { get; }

    public string DisplayName { get; }

    public string Category { get; }

    public Action Execute { get; }

    /// <summary>Overrides <see cref="DisplayName"/> for state-dependent labels.</summary>
    public Func<string>? DynamicDisplayName { get; init; }

    public string Description { get; init; } = string.Empty;

    public string Keywords { get; init; } = string.Empty;

    /// <summary>Segoe Fluent glyph used when the command is shown on the toolbar.</summary>
    public string Glyph { get; init; } = ToolbarCommandPresentation.DefaultGlyph;

    /// <summary>A fixed gesture shown beside the command.</summary>
    public string Gesture { get; init; } = string.Empty;

    /// <summary>A configurable hotkey whose current label is shown beside the command.</summary>
    public HotkeyAction? Hotkey { get; init; }

    /// <summary>Whether the command can run now. Omitted means always available.</summary>
    public Func<bool>? IsAvailable { get; init; }

    /// <summary>Why the command is unavailable; shown by the palette and toolbar.</summary>
    public string UnavailableReason { get; init; } = string.Empty;

    /// <summary>A state-dependent replacement for <see cref="UnavailableReason"/>.</summary>
    public Func<string>? DynamicUnavailableReason { get; init; }

    public bool ChangesPersistedState { get; init; }

    public bool RequiresConfirmation { get; init; }

    /// <summary>
    /// Whether the command appears in the command palette and can be chosen
    /// as a toolbar action. Auxiliary commands route through the registry
    /// without being listed.
    /// </summary>
    public bool IsListed { get; init; } = true;
}

/// <summary>
/// A registered shell command exposed to WPF. As an <see cref="ICommand"/> it
/// is gated by availability (toolbar actions use it). Menu items and plain
/// buttons bind <see cref="MenuCommand"/>, which always runs the action, and
/// bind <c>IsEnabled</c> to <see cref="IsAvailable"/> where their enabled
/// state follows availability. (WPF only re-queries a menu item's
/// <c>CanExecute</c> while its submenu is open, so a property binding keeps
/// closed menus accurate.)
/// </summary>
public sealed class ShellCommand : ICommand, INotifyPropertyChanged
{
    private readonly ShellCommandDefinition _definition;
    private readonly Func<HotkeyAction, string> _hotkeyLabel;
    private readonly RelayCommand _menuCommand;

    internal ShellCommand(
        ShellCommandDefinition definition,
        Func<HotkeyAction, string> hotkeyLabel)
    {
        _definition = definition;
        _hotkeyLabel = hotkeyLabel;
        _menuCommand = new RelayCommand(Invoke);
    }

    public event EventHandler? CanExecuteChanged;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Id => _definition.Id;

    public string DisplayName =>
        _definition.DynamicDisplayName?.Invoke() ?? _definition.DisplayName;

    public string Category => _definition.Category;

    public string Description => _definition.Description;

    public string Glyph => _definition.Glyph;

    public bool IsListed => _definition.IsListed;

    /// <summary>The gesture currently shown for the command, if any.</summary>
    public string GestureText => _definition.Hotkey is { } hotkey
        ? _hotkeyLabel(hotkey)
        : _definition.Gesture;

    public bool IsAvailable => _definition.IsAvailable?.Invoke() ?? true;

    public string UnavailableReason =>
        _definition.DynamicUnavailableReason?.Invoke() ??
        _definition.UnavailableReason;

    /// <summary>The command for menu items and plain buttons; it always runs the action.</summary>
    public ICommand MenuCommand => _menuCommand;

    /// <summary>A side-effect-free snapshot for the palette, toolbar and settings.</summary>
    public ShellCommandDescriptor Describe()
    {
        return new ShellCommandDescriptor(
            Id,
            DisplayName,
            Category,
            _definition.Description,
            _definition.Keywords,
            GestureText,
            IsAvailable,
            UnavailableReason,
            _definition.ChangesPersistedState,
            _definition.RequiresConfirmation);
    }

    /// <summary>
    /// Runs the action without consulting availability, matching menu items
    /// and hotkeys whose actions report their own preconditions.
    /// </summary>
    public void Invoke() => _definition.Execute();

    /// <summary>Runs the action only while the command is available.</summary>
    public bool TryExecute()
    {
        if (!IsAvailable)
        {
            return false;
        }

        Invoke();
        return true;
    }

    /// <summary>Re-queries availability (and state-dependent labels) on bound surfaces.</summary>
    public void RaiseCanExecuteChanged()
    {
        CanExecuteChanged?.Invoke(this, EventArgs.Empty);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsAvailable)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayName)));
    }

    bool ICommand.CanExecute(object? parameter) => IsAvailable;

    void ICommand.Execute(object? parameter) => TryExecute();

    public override string ToString() => Id;
}
