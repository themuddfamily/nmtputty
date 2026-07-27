using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NmTputty.Core.Services;

namespace NmTputty.App.Views;

public partial class MoveTreeItemWindow : Window
{
    public MoveTreeItemWindow(
        string itemName,
        IReadOnlyList<ConnectionTreeMoveDestination> destinations)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(itemName);
        ArgumentNullException.ThrowIfNull(destinations);
        if (destinations.Count == 0)
        {
            throw new ArgumentException(
                "At least one destination is required.",
                nameof(destinations));
        }

        InitializeComponent();
        PromptText.Text = $"Move “{itemName}” to:";
        DestinationList.ItemsSource = destinations;
        DestinationList.SelectedIndex = 0;
        Loaded += (_, _) =>
        {
            DestinationList.Focus();
            if (DestinationList.ItemContainerGenerator.ContainerFromIndex(0)
                is ListBoxItem item)
            {
                item.Focus();
            }
        };
    }

    public ConnectionTreeMoveDestination? SelectedDestination
    {
        get;
        private set;
    }

    private void DestinationList_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        MoveButton.IsEnabled =
            DestinationList.SelectedItem is ConnectionTreeMoveDestination;
    }

    private void DestinationList_MouseDoubleClick(
        object sender,
        MouseButtonEventArgs e)
    {
        ConfirmMove();
    }

    private void Move_Click(object sender, RoutedEventArgs e)
    {
        ConfirmMove();
    }

    private void ConfirmMove()
    {
        if (DestinationList.SelectedItem
            is not ConnectionTreeMoveDestination destination)
        {
            return;
        }

        SelectedDestination = destination;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }
}
