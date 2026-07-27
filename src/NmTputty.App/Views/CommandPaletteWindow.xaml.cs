using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NmTputty.Core.Commands;

namespace NmTputty.App.Views;

public partial class CommandPaletteWindow : Window
{
    private readonly IReadOnlyList<ShellCommandDescriptor> _commands;

    public CommandPaletteWindow(
        IReadOnlyList<ShellCommandDescriptor> commands)
    {
        ArgumentNullException.ThrowIfNull(commands);
        _commands = commands.ToArray();
        _ = CommandPaletteSearch.Filter(_commands, string.Empty);

        InitializeComponent();
        ApplyFilter();
        Loaded += (_, _) =>
        {
            CommandPaletteSearchTextBox.Focus();
            CommandPaletteSearchTextBox.SelectAll();
        };
    }

    public string? SelectedCommandId { get; private set; }

    private void SearchTextBox_TextChanged(
        object sender,
        TextChangedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (!IsInitialized)
        {
            return;
        }

        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var matches = CommandPaletteSearch.Filter(
            _commands,
            CommandPaletteSearchTextBox.Text);
        CommandPaletteList.ItemsSource = matches;
        CommandPaletteResultText.Text = matches.Count switch
        {
            0 => "No matching commands",
            1 => "1 matching command",
            _ => $"{matches.Count} matching commands",
        };

        CommandPaletteList.SelectedItem =
            matches.FirstOrDefault(command => command.IsAvailable) ??
            matches.FirstOrDefault();
        UpdateSelection();
    }

    private void SearchTextBox_KeyDown(
        object sender,
        KeyEventArgs e)
    {
        _ = sender;
        if (e.Key == Key.Down && CommandPaletteList.Items.Count > 0)
        {
            CommandPaletteList.Focus();
            if (CommandPaletteList.SelectedIndex < 0)
            {
                CommandPaletteList.SelectedIndex = 0;
            }

            if (CommandPaletteList.ItemContainerGenerator.ContainerFromItem(
                    CommandPaletteList.SelectedItem) is ListBoxItem item)
            {
                item.Focus();
            }

            e.Handled = true;
            return;
        }

        if (e.Key == Key.Enter)
        {
            RunSelectedCommand();
            e.Handled = true;
        }
    }

    private void CommandPaletteList_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        _ = sender;
        _ = e;
        UpdateSelection();
    }

    private void UpdateSelection()
    {
        if (CommandPaletteList.SelectedItem is not
            ShellCommandDescriptor command)
        {
            CommandPaletteRunButton.IsEnabled = false;
            CommandPaletteSelectionText.Text = "Select a command.";
            return;
        }

        CommandPaletteRunButton.IsEnabled = command.IsAvailable;
        CommandPaletteSelectionText.Text = command.IsAvailable
            ? command.ChangesPersistedState
                ? "This command can change saved application state."
                : "Ready to run."
            : string.IsNullOrWhiteSpace(command.UnavailableReason)
                ? "This command is currently unavailable."
                : command.UnavailableReason;
    }

    private void CommandPaletteList_MouseDoubleClick(
        object sender,
        MouseButtonEventArgs e)
    {
        _ = sender;
        _ = e;
        RunSelectedCommand();
    }

    private void CommandPaletteList_KeyDown(
        object sender,
        KeyEventArgs e)
    {
        _ = sender;
        if (e.Key == Key.Enter)
        {
            RunSelectedCommand();
            e.Handled = true;
        }
    }

    private void Run_Click(
        object sender,
        RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        RunSelectedCommand();
    }

    private void RunSelectedCommand()
    {
        if (CommandPaletteList.SelectedItem is not
            ShellCommandDescriptor { IsAvailable: true } command)
        {
            return;
        }

        SelectedCommandId = command.Id;
        DialogResult = true;
    }
}
