using System.Windows;
using NmTputty.Core.Automation;

namespace NmTputty.App.Views;

public partial class ScriptReferenceWindow : Window
{
    private sealed record CommandEntry(string Syntax, string Description);

    public ScriptReferenceWindow()
    {
        InitializeComponent();
        CommandsList.ItemsSource = new[] { new CommandEntry("_SLEEP:1000", "Wait for 1,000 milliseconds") }
            .Concat(Enum.GetValues<TerminalAutomationKey>().Select(key =>
                new CommandEntry("_KEY:" + TerminalAutomationKeys.DisplayName(key),
                    "Send " + TerminalAutomationKeys.DisplayName(key))))
            .ToArray();
    }

    public string? SelectedSyntax { get; private set; }

    private void Insert_Click(object sender, RoutedEventArgs e)
    {
        if (CommandsList.SelectedItem is CommandEntry entry)
        {
            SelectedSyntax = entry.Syntax;
            DialogResult = true;
        }
    }
}
