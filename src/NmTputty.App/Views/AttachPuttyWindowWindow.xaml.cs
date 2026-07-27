using System.Windows;
using System.Windows.Input;
using NmTputty.App.Services;

namespace NmTputty.App.Views;

public partial class AttachPuttyWindowWindow : Window
{
    private readonly Func<IReadOnlyList<AttachablePuttyWindow>> _refresh;

    public AttachPuttyWindowWindow(Func<IReadOnlyList<AttachablePuttyWindow>> refresh)
    {
        ArgumentNullException.ThrowIfNull(refresh);
        InitializeComponent();
        _refresh = refresh;
        RefreshWindows();
    }

    public AttachablePuttyWindow? SelectedWindow { get; private set; }

    private void Refresh_Click(object sender, RoutedEventArgs e)
    {
        RefreshWindows();
    }

    private void RefreshWindows()
    {
        var windows = _refresh();
        WindowGrid.ItemsSource = windows;
        WindowGrid.SelectedIndex = windows.Count > 0 ? 0 : -1;
    }

    private void Attach_Click(object sender, RoutedEventArgs e)
    {
        AcceptSelection();
    }

    private void WindowGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        AcceptSelection();
    }

    private void AcceptSelection()
    {
        if (WindowGrid.SelectedItem is not AttachablePuttyWindow selected)
        {
            AppMessageBox.Show(
                this,
                "No standalone supported terminal window is available.",
                "Attach terminal window",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        SelectedWindow = selected;
        DialogResult = true;
    }
}
