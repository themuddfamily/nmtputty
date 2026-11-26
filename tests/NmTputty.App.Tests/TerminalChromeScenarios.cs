using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using NmTputty.App;
using NmTputty.Core.Commands;

// Checks for the compact toolbar, Quick connect flyout, Send bar and the
// other terminal-area chrome on a real (unshown-desktop) MainWindow.
internal static class TerminalChromeScenarios
{
    public static void Run(MainWindow main)
    {
        CompactToolbar(main);
        SendBar(main);
        NoDuplicateEntryPoints(main);
    }

    private static void NoDuplicateEntryPoints(MainWindow main)
    {
        foreach (var removed in new[] { "StartPageButton", "OpenSessionsButton", "StatusAppearanceButton" })
        {
            Check(main.FindName(removed) is null, $"{removed} is still a duplicate entry point.");
        }

        Check(FindButtonByContent(main.SessionNavigatorPanel, "Sessions…") is null,
            "The session navigator still has a Sessions… button.");
        Check(main.FindName("CommandPaletteAccessButton") is not null ||
              FindByAutomationId(main, "CommandPaletteAccessButton") is not null,
            "The status bar lost its command palette button.");
        var ids = CommandIds(main);
        foreach (var id in new[] { ShellCommandIds.ViewStartPage, ShellCommandIds.SessionFind, ShellCommandIds.ToolsAppearance, ShellCommandIds.ToolsSettings })
        {
            Check(ids.Contains(id), $"Removed button action {id} is not reachable from the command palette.");
        }

        Console.WriteLine("PASS removed duplicate buttons stay reachable from the command palette");
    }

    private static Button? FindButtonByContent(DependencyObject root, string content)
    {
        if (root is Button { Content: string text } button && text == content) return button;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (FindButtonByContent(child, content) is { } match) return match;
        }

        return null;
    }

    private static void CompactToolbar(MainWindow main)
    {
        Check(main.Toolbar.Child is Grid { RowDefinitions.Count: 0 },
            "The toolbar is not a single compact row.");
        Check(!main.QuickConnectPopup.IsOpen && !main.QuickHost.IsVisible,
            "The Quick connect fields are visible before the flyout opens.");

        main.OpenQuickConnect();
        Idle(main);
        Check(main.QuickConnectPopup.IsOpen && main.QuickHost.IsVisible,
            "Quick connect did not open its flyout.");
        Check(main.QuickHost.IsKeyboardFocused ||
              FocusManager.GetFocusedElement(FocusManager.GetFocusScope(main.QuickHost)) == main.QuickHost,
            "Opening Quick connect did not focus the Host field.");
        foreach (var id in new[] { "QuickProtocolComboBox", "QuickHostTextBox", "QuickPortTextBox", "QuickUsernameTextBox", "QuickConnectButton" })
        {
            Check(FindByAutomationId(main.QuickConnectFlyout, id) is not null, $"The Quick connect flyout lost {id}.");
        }

        var escape = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(main.QuickHost) ?? PresentationSource.FromVisual(main), 0, Key.Escape)
        {
            RoutedEvent = Keyboard.PreviewKeyDownEvent,
        };
        main.QuickHost.RaiseEvent(escape);
        Idle(main);
        Check(!main.QuickConnectPopup.IsOpen, "Esc did not close the Quick connect flyout.");
        Console.WriteLine("PASS the toolbar is one row and Quick connect opens a focused flyout that Esc closes");
    }

    private static void SendBar(MainWindow main)
    {
        Check(!main.IsSendBarVisible && main.SendBar.Visibility != Visibility.Visible,
            "The Send bar is visible by default.");
        Check(CommandIds(main).Contains(ShellCommandIds.ViewToggleSendBar),
            "The command palette cannot toggle the Send bar.");
        Pump(main.ToggleSendBarAsync());
        Idle(main);
        Check(main.IsSendBarVisible && main.SendBar.Visibility == Visibility.Visible,
            "Toggling did not show the Send bar.");
        Check(main.SendBarToggleButton.IsVisible, "The status bar has no Send bar toggle.");
        Pump(main.SetSendBarVisibleAsync(false));
        Check(!main.IsSendBarVisible && main.SendBar.Visibility == Visibility.Collapsed,
            "The Send bar could not be hidden again.");
        Console.WriteLine("PASS the Send bar is hidden by default and toggles from the command palette");
    }

    internal static IReadOnlyList<string> CommandIds(MainWindow main)
    {
        var commands = (System.Collections.IEnumerable)typeof(MainWindow)
            .GetMethod("BuildCommandPaletteCommands", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(main, [])!;
        return commands.Cast<object>()
            .Select(command => (ShellCommandDescriptor)command.GetType().GetProperty("Descriptor")!.GetValue(command)!)
            .Select(descriptor => descriptor.Id)
            .ToArray();
    }

    internal static DependencyObject? FindByAutomationId(DependencyObject root, string id)
    {
        if (System.Windows.Automation.AutomationProperties.GetAutomationId(root) == id ||
            root is FrameworkElement { Name: var name } && name == id)
        {
            return root;
        }

        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (FindByAutomationId(child, id) is { } match)
            {
                return match;
            }
        }

        return null;
    }

    internal static void Pump(Task task)
    {
        var frame = new DispatcherFrame();
        task.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
        Dispatcher.PushFrame(frame);
        task.GetAwaiter().GetResult();
    }

    internal static void Idle(MainWindow main) =>
        main.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    internal static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
