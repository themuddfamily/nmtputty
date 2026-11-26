using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;

namespace NmTputty.App.Views;

public partial class HelpWindow : Window
{
    public HelpWindow(string title, string text)
    {
        InitializeComponent();
        Title = title;
        Heading.Text = title;
        ContentText.Text = text;
    }

    private void Link_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string url })
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            AppMessageBox.Show(this, exception.Message, "Could not open link", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }
}
