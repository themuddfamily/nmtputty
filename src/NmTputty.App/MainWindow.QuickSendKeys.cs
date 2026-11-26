using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using NmTputty.Core.Automation;

namespace NmTputty.App;

// Special keys in the Send bar: a hint, key-name suggestions while typing,
// and a grouped keypad that sends a key immediately.
public partial class MainWindow
{
    private ICollectionView? _quickSendKeyView;
    private IReadOnlyList<string> _quickSendSuggestions = [];

    /// <summary>Key names currently suggested for the Quick Send input.</summary>
    internal IReadOnlyList<string> QuickSendSuggestions => _quickSendSuggestions;

    /// <summary>
    /// Sends one named key to the Quick Send target: the selected session,
    /// or every broadcast target when Quick Send is broadcasting.
    /// </summary>
    internal async Task SendQuickSendKeyAsync(TerminalAutomationKey key)
    {
        if (IsQuickSendBroadcasting)
        {
            await RunQuickSendAsync(TerminalAutomationKeys.DisplayName(key));
            return;
        }

        await SendKeyToSelectedSessionAsync(key.ToString());
    }

    private bool IsQuickSendBroadcasting =>
        QuickSendTargeting.IsBroadcast(_quickSendTargetMode);

    private void InitializeQuickSendKeys()
    {
        QuickSendText.ItemsSource = Enum.GetValues<TerminalAutomationKey>()
            .Select(TerminalAutomationKeys.DisplayName)
            .ToArray();
        _quickSendKeyView = CollectionViewSource.GetDefaultView(
            QuickSendText.ItemsSource);
        QuickSendText.AddHandler(
            TextBoxBase.TextChangedEvent,
            new TextChangedEventHandler(QuickSendText_TextChanged));
        QuickSendText.DropDownClosed += (_, _) => ClearQuickSendSuggestions();
        BuildQuickSendKeypad();
        UpdateQuickSendHint();
    }

    private void BuildQuickSendKeypad()
    {
        QuickSendKeypad.Children.Clear();
        foreach (var group in TerminalAutomationKeyCatalog.Groups)
        {
            var header = new TextBlock
            {
                Text = group.Name,
                Margin = new Thickness(0, 0, 0, 4),
            };
            header.SetResourceReference(StyleProperty, "TextCaption");
            header.SetResourceReference(
                TextBlock.ForegroundProperty,
                "MutedTextBrush");
            QuickSendKeypad.Children.Add(header);

            var keys = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
            AutomationProperties.SetName(keys, $"{group.Name} keys");
            foreach (var key in group.Keys)
            {
                var name = TerminalAutomationKeys.DisplayName(key);
                var button = new Button
                {
                    Content = name,
                    Tag = key,
                    MinWidth = 44,
                    Margin = new Thickness(0, 0, 4, 4),
                    ToolTip = $"Send {name}",
                };
                AutomationProperties.SetAutomationId(button, $"SendKey.{key}");
                AutomationProperties.SetName(button, $"Send {name}");
                button.Click += QuickSendKeypadKey_Click;
                keys.Children.Add(button);
            }

            QuickSendKeypad.Children.Add(keys);
        }
    }

    private async void QuickSendKeypadKey_Click(object sender, RoutedEventArgs e)
    {
        _ = e;
        if (sender is not Button { Tag: TerminalAutomationKey key })
        {
            return;
        }

        QuickSendKeysPopup.IsOpen = false;
        await SendQuickSendKeyAsync(key);
    }

    private void QuickSendText_TextChanged(object sender, TextChangedEventArgs e)
    {
        _ = sender;
        _ = e;
        UpdateQuickSendHint();
        var text = QuickSendText.Text;
        if (QuickSendText.SelectedItem is string selected &&
            string.Equals(selected, text, StringComparison.Ordinal))
        {
            // Browsing the drop-down fills the text; keep the list open.
            return;
        }

        var suggestions = TerminalAutomationKeyCatalog.Suggest(text, maximum: 40);
        _quickSendSuggestions = suggestions;
        if (_quickSendKeyView is not null)
        {
            _quickSendKeyView.Filter = suggestions.Count == 0
                ? null
                : item => item is string name && suggestions.Contains(name);
        }

        if (suggestions.Count > 0 && QuickSendText.IsKeyboardFocusWithin)
        {
            QuickSendText.IsDropDownOpen = true;
        }
        else if (suggestions.Count == 0 && QuickSendText.IsDropDownOpen &&
                 QuickSendText.IsKeyboardFocusWithin)
        {
            QuickSendText.IsDropDownOpen = false;
        }
    }

    private void ClearQuickSendSuggestions()
    {
        _quickSendSuggestions = [];
        if (_quickSendKeyView is not null)
        {
            _quickSendKeyView.Filter = null;
        }
    }

    private void UpdateQuickSendHint()
    {
        QuickSendHint.Visibility = string.IsNullOrEmpty(QuickSendText.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void QuickSendKeysButton_Click(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        QuickSendKeysPopup.IsOpen = !QuickSendKeysPopup.IsOpen;
    }

    private void QuickSendKeysPopup_Opened(object? sender, EventArgs e)
    {
        _ = sender;
        _ = e;
        QuickSendKeysButton.IsHitTestVisible = false;
        Dispatcher.BeginInvoke(
            () => QuickSendKeypad.MoveFocus(
                new TraversalRequest(FocusNavigationDirection.First)),
            DispatcherPriority.Input);
    }

    private void QuickSendKeysPopup_Closed(object? sender, EventArgs e)
    {
        _ = sender;
        _ = e;
        QuickSendKeysButton.IsHitTestVisible = true;
    }

    private void QuickSendKeysPopup_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        _ = sender;
        if (e.Key != Key.Escape)
        {
            return;
        }

        e.Handled = true;
        QuickSendKeysPopup.IsOpen = false;
        QuickSendKeysButton.Focus();
    }
}
