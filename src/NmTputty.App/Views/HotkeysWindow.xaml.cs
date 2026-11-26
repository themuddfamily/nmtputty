using System.Collections.ObjectModel;
using System.Windows;
using NmTputty.App.ViewModels;
using NmTputty.Core.Models;
using NmTputty.Core.Services;

namespace NmTputty.App.Views;

public partial class HotkeysWindow : Window
{
    private readonly HotkeyParser _parser = new();

    public HotkeysWindow(IReadOnlyDictionary<HotkeyAction, string> configured)
    {
        InitializeComponent();
        foreach (var action in Enum.GetValues<HotkeyAction>())
        {
            Rows.Add(new HotkeyRow(
                action,
                DisplayName(action),
                configured.GetValueOrDefault(action, string.Empty)));
        }

        HotkeyGrid.ItemsSource = Rows;
    }

    public ObservableCollection<HotkeyRow> Rows { get; } = [];

    public Dictionary<HotkeyAction, string> Hotkeys { get; private set; } = [];

    private void Defaults_Click(object sender, RoutedEventArgs e)
    {
        var defaults = HotkeyDefaults.Create();
        foreach (var row in Rows)
        {
            row.Gesture = defaults[row.Action];
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        HotkeyGrid.CommitEdit();
        var result = new Dictionary<HotkeyAction, string>();
        var used = new Dictionary<HotkeyGesture, HotkeyAction>();
        foreach (var row in Rows)
        {
            if (string.IsNullOrWhiteSpace(row.Gesture))
            {
                result[row.Action] = string.Empty;
                continue;
            }

            if (!_parser.TryParse(row.Gesture, out var gesture, out var error))
            {
                AppMessageBox.Show(
                    this,
                    $"{row.DisplayName}: {error}",
                    "Invalid hotkey",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            if (used.TryGetValue(gesture, out var otherAction))
            {
                AppMessageBox.Show(
                    this,
                    $"{gesture} is assigned to both {DisplayName(otherAction)} and {row.DisplayName}.",
                    "Duplicate hotkey",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            used[gesture] = row.Action;
            result[row.Action] = gesture.ToString();
            row.Gesture = gesture.ToString();
        }

        Hotkeys = result;
        DialogResult = true;
    }

    private static string DisplayName(HotkeyAction action)
    {
        return action switch
        {
            HotkeyAction.CommandPalette => "Open command palette",
            HotkeyAction.NextSession => "Next session",
            HotkeyAction.PreviousSession => "Previous session",
            HotkeyAction.FocusQuickConnect => "Focus Quick connect",
            HotkeyAction.FocusServerTree => "Focus server tree",
            HotkeyAction.FocusTerminal => "Toggle application / terminal focus",
            HotkeyAction.CloseSession => "Close selected session",
            HotkeyAction.ReconnectSession => "Reconnect selected session",
            HotkeyAction.ToggleServerTree => "Show or hide server tree",
            HotkeyAction.SendScript => "Open Send script",
            HotkeyAction.DuplicateSession => "Duplicate selected session",
            HotkeyAction.ConnectChecked => "Connect checked servers",
            HotkeyAction.NewServer => "Add server",
            HotkeyAction.NewFolder => "Add folder",
            HotkeyAction.ServerProperties => "Server properties / rename folder",
            HotkeyAction.DuplicateServer => "Duplicate selected servers",
            HotkeyAction.RenameSession => "Rename session",
            HotkeyAction.AttachWindows => "Attach terminal windows",
            HotkeyAction.DetachSession => "Detach session",
            HotkeyAction.TerminalSettings => "Terminal settings",
            HotkeyAction.TerminalMenu => "Terminal context menu (terminal focus only)",
            HotkeyAction.FindSession => "Find open session",
            HotkeyAction.FocusQuickSend => "Focus Quick Send",
            HotkeyAction.ToggleToolbar => "Show or hide toolbar",
            HotkeyAction.StartPage => "Open Start page",
            HotkeyAction.Settings => "Application settings",
            HotkeyAction.Help => "Getting started",
            HotkeyAction.ConnectSelected => "Connect highlighted servers",
            HotkeyAction.DeleteServers => "Remove highlighted servers / folders",
            HotkeyAction.ImportTree => "Import server tree",
            HotkeyAction.ExportTree => "Export server tree",
            HotkeyAction.UpdateCheckedServers => "Update checked usernames / credentials",
            HotkeyAction.ToggleSessionsPane => "Show or hide Open sessions pane",
            _ => action.ToString()
        };
    }

    public sealed class HotkeyRow : ObservableObject
    {
        private string _gesture;

        public HotkeyRow(HotkeyAction action, string displayName, string gesture)
        {
            Action = action;
            DisplayName = displayName;
            _gesture = gesture;
        }

        public HotkeyAction Action { get; }

        public string DisplayName { get; }

        public string EditorAutomationId => $"HotkeyEditor{Action}";

        public string EditorAutomationName => $"{DisplayName} hotkey";

        public string Gesture
        {
            get => _gesture;
            set => SetProperty(ref _gesture, value);
        }
    }
}
