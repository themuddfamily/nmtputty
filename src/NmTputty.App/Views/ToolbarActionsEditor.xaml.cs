using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NmTputty.Core.Commands;

namespace NmTputty.App.Views;

public partial class ToolbarActionsEditor : UserControl
{
    private readonly List<ToolbarActionChoice> _configured = [];
    private IReadOnlyDictionary<string, ShellCommandDescriptor> _catalog =
        new Dictionary<string, ShellCommandDescriptor>(StringComparer.Ordinal);

    public ToolbarActionsEditor()
    {
        InitializeComponent();
        ReloadLists();
    }

    /// <summary>
    /// The normalized toolbar command order currently shown in the editor.
    /// </summary>
    public IReadOnlyList<string> ToolbarCommandIds =>
        ToolbarCommandPreferences.Normalize(
            _configured.Select(choice => choice.Id).ToArray());

    public void Load(
        IReadOnlyList<ShellCommandDescriptor> commands,
        IReadOnlyList<string>? configuredCommandIds)
    {
        ArgumentNullException.ThrowIfNull(commands);
        _ = CommandPaletteSearch.Filter(commands, string.Empty);
        _catalog = commands.ToDictionary(
            command => command.Id,
            StringComparer.Ordinal);

        _configured.Clear();
        foreach (var commandId in ToolbarCommandPreferences.Normalize(
            configuredCommandIds))
        {
            _configured.Add(CreateChoice(commandId));
        }

        ReloadLists();
    }

    private void ReloadLists(
        string? configuredSelectionId = null,
        string? availableSelectionId = null)
    {
        var configuredIds = _configured
            .Select(choice => choice.Id)
            .ToHashSet(StringComparer.Ordinal);
        var available = _catalog.Values
            .Where(command => !configuredIds.Contains(command.Id))
            .OrderBy(command => command.Category, StringComparer.OrdinalIgnoreCase)
            .ThenBy(command => command.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Select(command => CreateChoice(command.Id))
            .ToArray();

        AvailableToolbarCommandList.ItemsSource = available;
        ConfiguredToolbarCommandList.ItemsSource = _configured.ToArray();
        AvailableToolbarCommandList.SelectedItem =
            available.FirstOrDefault(choice =>
                choice.Id == availableSelectionId);
        ConfiguredToolbarCommandList.SelectedItem =
            _configured.FirstOrDefault(choice =>
                choice.Id == configuredSelectionId);
        ToolbarActionsStatusText.Text =
            $"{_configured.Count} of " +
            $"{ToolbarCommandPreferences.MaximumCommandCount} actions selected.";
        UpdateButtons();
    }

    private ToolbarActionChoice CreateChoice(string commandId)
    {
        if (_catalog.TryGetValue(commandId, out var command))
        {
            return new ToolbarActionChoice(
                command.Id,
                command.DisplayName,
                $"{command.Category} · {command.Id}",
                true);
        }

        return new ToolbarActionChoice(
            commandId,
            $"Unavailable command · {commandId}",
            commandId,
            false);
    }

    private void CommandList_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        _ = sender;
        _ = e;
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        ToolbarCommandAddButton.IsEnabled =
            AvailableToolbarCommandList.SelectedItem is ToolbarActionChoice &&
            _configured.Count < ToolbarCommandPreferences.MaximumCommandCount;
        ToolbarCommandRemoveButton.IsEnabled =
            ConfiguredToolbarCommandList.SelectedItem is ToolbarActionChoice;
        var index = ConfiguredToolbarCommandList.SelectedIndex;
        ToolbarCommandMoveUpButton.IsEnabled = index > 0;
        ToolbarCommandMoveDownButton.IsEnabled =
            index >= 0 && index < _configured.Count - 1;
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        AddSelectedCommand();
    }

    private void AddSelectedCommand()
    {
        if (AvailableToolbarCommandList.SelectedItem is not
                ToolbarActionChoice choice ||
            _configured.Count >=
                ToolbarCommandPreferences.MaximumCommandCount)
        {
            return;
        }

        _configured.Add(choice);
        ReloadLists(configuredSelectionId: choice.Id);
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        RemoveSelectedCommand();
    }

    private void RemoveSelectedCommand()
    {
        if (ConfiguredToolbarCommandList.SelectedItem is not
            ToolbarActionChoice choice)
        {
            return;
        }

        var index = _configured.IndexOf(choice);
        _configured.RemoveAt(index);
        var nextSelection = _configured.Count == 0
            ? null
            : _configured[Math.Min(index, _configured.Count - 1)].Id;
        ReloadLists(
            configuredSelectionId: nextSelection,
            availableSelectionId: choice.IsKnown ? choice.Id : null);
    }

    private void MoveUp_Click(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        MoveSelectedCommand(-1);
    }

    private void MoveDown_Click(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        MoveSelectedCommand(1);
    }

    private void MoveSelectedCommand(int offset)
    {
        var index = ConfiguredToolbarCommandList.SelectedIndex;
        var destination = index + offset;
        if (index < 0 ||
            destination < 0 ||
            destination >= _configured.Count)
        {
            return;
        }

        var choice = _configured[index];
        _configured.RemoveAt(index);
        _configured.Insert(destination, choice);
        ReloadLists(configuredSelectionId: choice.Id);
    }

    private void RestoreDefaults_Click(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        _configured.Clear();
        foreach (var commandId in ToolbarCommandDefaults.Create())
        {
            _configured.Add(CreateChoice(commandId));
        }

        ReloadLists(
            configuredSelectionId: _configured.FirstOrDefault()?.Id);
    }

    private void AvailableList_MouseDoubleClick(
        object sender,
        MouseButtonEventArgs e)
    {
        _ = sender;
        _ = e;
        AddSelectedCommand();
    }

    private void ConfiguredList_MouseDoubleClick(
        object sender,
        MouseButtonEventArgs e)
    {
        _ = sender;
        _ = e;
        RemoveSelectedCommand();
    }

    private sealed record ToolbarActionChoice(
        string Id,
        string DisplayName,
        string Detail,
        bool IsKnown)
    {
        public string AccessibleName =>
            IsKnown
                ? $"{DisplayName}, {Detail}"
                : $"{DisplayName}, command is not installed";
    }
}
