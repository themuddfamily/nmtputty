using System.Windows;
using System.Windows.Input;

namespace NmTputty.App.Views;

public partial class PromptWindow : Window
{
    public PromptWindow(string title, string prompt, string initialValue = "")
    {
        InitializeComponent();
        Title = title;
        PromptText.Text = prompt;
        ValueText.Text = initialValue;
        Loaded += (_, _) =>
        {
            ValueText.Focus();
            ValueText.SelectAll();
        };
    }

    public string Value => ValueText.Text.Trim();

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(ValueText.Text))
        {
            AppMessageBox.Show(this, "Enter a name.", Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        DialogResult = true;
    }

    private void ValueText_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            Ok_Click(sender, e);
            e.Handled = true;
        }
    }

    private void ValueText_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        ValueText.SelectAll();
    }
}
