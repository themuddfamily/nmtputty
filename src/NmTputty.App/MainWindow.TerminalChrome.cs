using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using NmTputty.Core.Commands;
using NmTputty.Core.Models;

namespace NmTputty.App;

// Terminal-area chrome: the compact toolbar's Quick connect flyout and the
// collapsible Send bar docked below the terminals.
public partial class MainWindow
{
    /// <summary>Whether the Send bar is currently shown.</summary>
    internal bool IsSendBarVisible => _document.ShellPreferences.ShowSendBar;

    /// <summary>
    /// Shows or hides the Send bar and persists the choice like the other
    /// chrome toggles. Returns <see langword="false"/> when saving failed and
    /// the previous visibility was restored.
    /// </summary>
    internal async Task<bool> SetSendBarVisibleAsync(bool visible)
    {
        if (_document.ShellPreferences.ShowSendBar == visible)
        {
            ApplySendBarPreference(_document.ShellPreferences);
            return true;
        }

        await SaveToolPanePreferencesAsync(
            _document.ShellPreferences with { ShowSendBar = visible });
        return _document.ShellPreferences.ShowSendBar == visible;
    }

    /// <summary>Toggles the Send bar; focuses its input when shown.</summary>
    internal async Task ToggleSendBarAsync()
    {
        var show = !_document.ShellPreferences.ShowSendBar;
        if (await SetSendBarVisibleAsync(show) && show)
        {
            FocusQuickSendInput();
        }
    }

    /// <summary>Opens the Quick connect flyout and focuses its Host field.</summary>
    internal void OpenQuickConnect()
    {
        if (Toolbar.IsVisible)
        {
            QuickConnectPopup.PlacementTarget = QuickConnectToggleButton;
            QuickConnectPopup.Placement = PlacementMode.Bottom;
        }
        else
        {
            // The toolbar can be hidden; anchor the flyout to the terminals.
            QuickConnectPopup.PlacementTarget = TerminalPane;
            QuickConnectPopup.Placement = PlacementMode.Center;
        }

        if (QuickConnectPopup.IsOpen)
        {
            FocusQuickConnectHost();
            return;
        }

        QuickConnectPopup.IsOpen = true;
    }

    private void ApplySendBarPreference(ShellPreferences preferences)
    {
        SendBar.Visibility = preferences.ShowSendBar
            ? Visibility.Visible
            : Visibility.Collapsed;
        AutomationProperties.SetItemStatus(
            SendBarToggleButton,
            preferences.ShowSendBar ? "Shown" : "Hidden");
    }

    private IReadOnlyList<RegisteredShellCommand> BuildTerminalChromeCommands()
    {
        return
        [
            RegisterShellCommand(
                ShellCommandIds.ViewToggleSendBar,
                _document.ShellPreferences.ShowSendBar
                    ? "Hide send bar"
                    : "Show send bar",
                "View",
                "Show or hide the Quick Send bar below the terminals.",
                "quick send keys broadcast text command bar",
                () => _ = ToggleSendBarAsync(),
                shortcut: HotkeyLabel(HotkeyAction.FocusQuickSend),
                changesPersistedState: true),
            RegisterShellCommand(
                ShellCommandIds.ViewStartPage,
                "Open Start page",
                "View",
                "Show the Start page with recent connections.",
                "home welcome recent history getting started",
                () => StartPage_Click(this, new RoutedEventArgs()),
                shortcut: HotkeyLabel(HotkeyAction.StartPage)),
            RegisterShellCommand(
                ShellCommandIds.SessionFind,
                "Find open session",
                "Session",
                "Search the open terminal sessions and switch to one.",
                "search switch filter tabs pane",
                () => OpenSessions_Click(this, new RoutedEventArgs()),
                shortcut: HotkeyLabel(HotkeyAction.FindSession),
                changesPersistedState: true),
        ];
    }

    private async void FocusQuickSend()
    {
        if (!_document.ShellPreferences.ShowSendBar)
        {
            await SetSendBarVisibleAsync(true);
        }

        FocusQuickSendInput();
    }

    private void FocusQuickSendInput()
    {
        if (SendBar.Visibility != Visibility.Visible)
        {
            return;
        }

        Dispatcher.BeginInvoke(
            () =>
            {
                QuickSendText.Focus();
                Keyboard.Focus(QuickSendText);
            },
            DispatcherPriority.Input);
    }

    private async void ToggleSendBar_Click(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        await ToggleSendBarAsync();
    }

    private async void CloseSendBar_Click(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        await SetSendBarVisibleAsync(false);
    }

    private void QuickConnectToggle_Click(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (QuickConnectPopup.IsOpen)
        {
            QuickConnectPopup.IsOpen = false;
            return;
        }

        OpenQuickConnect();
    }

    private void QuickConnectPopup_Opened(object? sender, EventArgs e)
    {
        _ = sender;
        _ = e;
        // A click on the toggle while open would otherwise close the
        // StaysOpen=False popup and immediately reopen it.
        QuickConnectToggleButton.IsHitTestVisible = false;
        FocusQuickConnectHost();
    }

    private void QuickConnectPopup_Closed(object? sender, EventArgs e)
    {
        _ = sender;
        _ = e;
        QuickConnectToggleButton.IsHitTestVisible = true;
    }

    private void QuickConnectPopup_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        _ = sender;
        if (e.Key != Key.Escape)
        {
            return;
        }

        e.Handled = true;
        QuickConnectPopup.IsOpen = false;
        if (QuickConnectToggleButton.IsVisible)
        {
            QuickConnectToggleButton.Focus();
        }
    }

    private void FocusQuickConnectHost()
    {
        Dispatcher.BeginInvoke(
            () =>
            {
                QuickHost.Focus();
                Keyboard.Focus(QuickHost);
                QuickHost.SelectAll();
            },
            DispatcherPriority.Input);
    }
}
