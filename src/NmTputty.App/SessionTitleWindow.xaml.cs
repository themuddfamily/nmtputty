using System.Windows;
using NmTputty.Core.Services;

namespace NmTputty.App;

public partial class SessionTitleWindow : Window
{
    private readonly OpenSessionOperations _operations = new();

    public SessionTitleWindow(string? currentTitle)
    {
        InitializeComponent();

        TitleTextBox.MaxLength = OpenSessionOperations.MaximumTitleLength;
        TitleTextBox.Text = currentTitle ?? string.Empty;
        Loaded += (_, _) =>
        {
            TitleTextBox.Focus();
            TitleTextBox.SelectAll();
        };
    }

    public string? ResultTitle { get; private set; }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            ResultTitle = _operations.ValidateTitle(TitleTextBox.Text);
            DialogResult = true;
        }
        catch (ArgumentException exception)
        {
            AppMessageBox.Show(
                this,
                exception.Message,
                "Rename session tab",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            TitleTextBox.Focus();
            TitleTextBox.SelectAll();
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }
}
