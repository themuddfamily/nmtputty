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
        ContextualTabActions(main);
        SpecialKeys(main);
        LeanStartPage(main);
        VisibleBroadcast(main);
    }

    private static void VisibleBroadcast(MainWindow main)
    {
        Check(main.FindName("QuickSendAll") is null, "The plain Send to all checkbox is still present.");
        Check(main.QuickSendTarget.Items.OfType<ComboBoxItem>().Select(item => (string)item.Content)
                .SequenceEqual(["Selected session", "All sessions", "Choose…"]),
            "The Quick Send target picker does not offer Selected, All and Choose.");
        Check(System.Windows.Automation.AutomationProperties.GetLiveSetting(main.BroadcastBannerText) ==
              System.Windows.Automation.AutomationLiveSetting.Assertive,
            "The broadcast banner is not an assertive live region.");
        var alpha = TerminalChromeFakes.Session("Alpha", out var alphaHost);
        var beta = TerminalChromeFakes.Session("Beta", out var betaHost);
        var gamma = TerminalChromeFakes.Session("Gamma", out _);
        main.Sessions.Add(alpha);
        main.Sessions.Add(beta);
        main.Sessions.Add(gamma);
        try
        {
            main.SessionStrip.SelectedItem = beta;
            Idle(main);
            Check(main.BroadcastBanner.Visibility != Visibility.Visible && main.Sessions.All(session => !session.IsBroadcastTarget),
                "Quick Send looks like a broadcast while targeting the selected session.");
            Check(main.ResolveQuickSendCandidates().SequenceEqual([beta]), "Selected mode does not target only the selected tab.");

            main.SetQuickSendTargetMode(NmTputty.Core.Automation.QuickSendTargetMode.All);
            Idle(main);
            Check(main.BroadcastBanner.Visibility == Visibility.Visible &&
                  main.BroadcastBannerText.Text == "Broadcasting to 3 sessions",
                $"The broadcast banner did not announce every target: '{main.BroadcastBannerText.Text}'.");
            Check(main.Sessions.All(session => session.IsBroadcastTarget), "Not every tab is marked as a broadcast target.");
            var betaTab = (ListBoxItem)main.SessionStrip.ItemContainerGenerator.ContainerFromItem(beta);
            Check(betaTab.Template.FindName("BroadcastIndicator", betaTab) is Border { Visibility: Visibility.Visible },
                "A targeted tab shows no broadcast indicator.");
            var outlines = main.BroadcastOutlines;
            Check(outlines.Count >= 1 && outlines.All(outline => !outline.IsHitTestVisible &&
                      ReferenceEquals(outline.BorderBrush, main.FindResource("WarningBrush"))),
                "Targeted terminal panes have no warning outline, or the outline intercepts input.");
            Check(betaHost.View.Margin.Left >= 3, "The outline overlaps the hosted terminal instead of surrounding it.");

            main.SetQuickSendTargetMode(NmTputty.Core.Automation.QuickSendTargetMode.Chosen);
            gamma.IncludeInBroadcast = false;
            Idle(main);
            Check(main.BroadcastBannerText.Text == "Broadcasting to 2 sessions" && !gamma.IsBroadcastTarget &&
                  main.ResolveQuickSendCandidates().SequenceEqual([alpha, beta]),
                "Chosen targets were not reflected in the banner and indicators.");
            Check(main.QuickSendChooseButton.Visibility == Visibility.Visible, "Chosen mode has no way to edit its targets.");
            main.QuickSendChoosePopup.IsOpen = false;

            main.SetQuickSendTargetMode(NmTputty.Core.Automation.QuickSendTargetMode.Selected);
            Idle(main);
            Check(main.BroadcastBanner.Visibility != Visibility.Visible && main.BroadcastOutlines.Count == 0 &&
                  main.Sessions.All(session => !session.IsBroadcastTarget),
                "Leaving broadcast mode left broadcast indicators behind.");
            _ = alphaHost;
        }
        finally
        {
            main.SetQuickSendTargetMode(NmTputty.Core.Automation.QuickSendTargetMode.Selected);
            main.Sessions.Remove(alpha);
            main.Sessions.Remove(beta);
            main.Sessions.Remove(gamma);
            Idle(main);
        }

        Console.WriteLine("PASS broadcast mode uses an explicit target picker, a live banner and tab and pane outlines");
    }

    private static void LeanStartPage(MainWindow main)
    {
        var content = main.StartPageContent;
        Check(double.IsNaN(content.Width) && content.MaxWidth <= 900,
            "The Start page uses a fixed width instead of a maximum width.");
        Check(ReferenceEquals(main.StartAddServerButton.Style, main.FindResource("AccentButtonStyle")),
            "Add a server is not the primary (accent) Start action.");
        var primary = main.StartPrimaryActions.Children.OfType<FrameworkElement>().Select(child => child.Name).ToArray();
        Check(primary.SequenceEqual(["StartAddServerButton", "StartQuickConnectButton", "ResumeSessionsButton"]),
            $"Start actions are not primary-first: {string.Join(",", primary)}.");
        var footer = main.StartFooterLinks.Children.OfType<FrameworkElement>().Select(child => child.Name).ToArray();
        Check(footer.SequenceEqual(["StartGuideButton", "StartFaqButton", "StartUpdateButton"]),
            "Getting started, FAQ and updates are not in the Start page footer.");
        Check(main.RecentConnectionsEmptyText.Visibility == Visibility.Visible && main.ResumeSessionsButton.Visibility != Visibility.Visible,
            "An empty Start page does not explain recent connections or still offers Return to terminals.");

        main.StartQuickConnectButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Idle(main);
        Check(main.QuickConnectPopup.IsOpen, "Start page Quick connect did not open the Quick connect flyout.");
        main.QuickConnectPopup.IsOpen = false;

        var narrow = typeof(MainWindow).GetMethod("ApplyStartPageMargin", BindingFlags.Instance | BindingFlags.NonPublic)!;
        narrow.Invoke(main, [400d]);
        Check(content.Margin.Left == 16, "The Start page keeps wide margins at narrow widths.");
        narrow.Invoke(main, [1000d]);
        Check(content.Margin.Left == 24, "The Start page lost its wide margins.");
        Console.WriteLine("PASS the Start page is responsive with primary actions, recents and a help footer");
    }

    private static void SpecialKeys(MainWindow main)
    {
        Check(main.FindName("SendKeySelector") is null && main.FindName("SendSelectedKeyButton") is null,
            "The session header still has the special-key selector.");
        Pump(main.SetSendBarVisibleAsync(true));
        Idle(main);
        try
        {
            Check(main.QuickSendHint.Visibility == Visibility.Visible &&
                  main.QuickSendHint.Text.Contains("Ctrl+C", StringComparison.Ordinal),
                "The empty Send input does not hint at named keys.");
            var groups = main.QuickSendKeypad.Children.OfType<WrapPanel>().ToArray();
            Check(groups.Length == 4 &&
                  groups.Sum(group => group.Children.Count) == Enum.GetValues<NmTputty.Core.Automation.TerminalAutomationKey>().Length &&
                  FindByAutomationId(main.QuickSendKeypad, "SendKey.CtrlC") is Button,
                "The keypad does not list every named key in four groups.");

            main.QuickSendText.Text = "esc";
            Idle(main);
            Check(main.QuickSendSuggestions.SequenceEqual(["Escape"]) &&
                  main.QuickSendHint.Visibility == Visibility.Collapsed,
                $"Typing a key-like token did not suggest the matching key: [{string.Join(",", main.QuickSendSuggestions)}].");
            main.QuickSendText.Text = "ls -la";
            Idle(main);
            Check(main.QuickSendSuggestions.Count == 0, "Ordinary command text suggested keys.");
            main.QuickSendText.Text = string.Empty;

            var beta = TerminalChromeFakes.Session("Beta", out _);
            main.Sessions.Add(beta);
            try
            {
                main.SessionStrip.SelectedItem = beta;
                Idle(main);
                Pump(main.SendQuickSendKeyAsync(NmTputty.Core.Automation.TerminalAutomationKey.Escape));
                Check(main.StatusText.Text.Contains("Beta", StringComparison.Ordinal),
                    "A keypad key was not sent to the selected session.");
            }
            finally
            {
                main.Sessions.Remove(beta);
                Idle(main);
            }
        }
        finally
        {
            Pump(main.SetSendBarVisibleAsync(false));
        }

        Console.WriteLine("PASS the Send bar hints, suggests and offers a grouped keypad for named keys");
    }

    private static readonly string[] TabMenuIds =
    [
        "RenameSessionTabMenuItem", "DuplicateSessionTabMenuItem", "ReconnectSessionTabMenuItem",
        "DetachSessionTabMenuItem", "PuttySystemMenuTabMenuItem", "TerminalSettingsTabMenuItem",
        "MoveSessionLeftTabMenuItem", "MoveSessionRightTabMenuItem", "DockSessionTabMenuItem",
        "CloseSessionTabMenuItem",
    ];

    private static void ContextualTabActions(MainWindow main)
    {
        foreach (var removed in new[] { "RenameSessionButton", "PuttySystemMenuButton", "TerminalSettingsButton", "DetachSessionButton" })
        {
            Check(main.FindName(removed) is null, $"{removed} is still always visible in the session header.");
        }

        Check(!main.SessionActionsButton.IsEnabled, "Tab actions are enabled without a selected tab.");
        var alpha = TerminalChromeFakes.Session("Alpha", out _);
        var beta = TerminalChromeFakes.Session("Beta", out var betaHost);
        main.Sessions.Add(alpha);
        main.Sessions.Add(beta);
        try
        {
            main.SessionStrip.SelectedItem = beta;
            Idle(main);
            Check(main.SessionActionsButton.IsEnabled, "The tab overflow button is disabled for a selected tab.");
            var alphaTab = (ListBoxItem)main.SessionStrip.ItemContainerGenerator.ContainerFromItem(alpha);
            var betaTab = (ListBoxItem)main.SessionStrip.ItemContainerGenerator.ContainerFromItem(beta);
            Check(alphaTab.ContextMenu is not null && betaTab.ContextMenu is not null &&
                  !ReferenceEquals(alphaTab.ContextMenu, betaTab.ContextMenu),
                "Session tabs have no per-tab context menu.");

            var menu = main.CreateSessionTabContextMenu(beta, main.SessionActionsButton);
            menu.IsOpen = true;
            Idle(main);
            var items = menu.Items.OfType<MenuItem>().ToDictionary(item => System.Windows.Automation.AutomationProperties.GetAutomationId(item));
            Check(TabMenuIds.All(items.ContainsKey), "The tab menu is missing an action.");
            Check(items["MoveSessionLeftTabMenuItem"].IsEnabled && !items["MoveSessionRightTabMenuItem"].IsEnabled,
                "The tab menu did not mirror move availability for the last tab.");
            items["TerminalSettingsTabMenuItem"].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Check(betaHost.OpenSettingsCount == 1, "The tab menu did not open terminal settings for its tab.");
            items["MoveSessionLeftTabMenuItem"].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var moved = DateTime.UtcNow + TimeSpan.FromSeconds(5);
            while (!ReferenceEquals(main.Sessions[0], beta) && DateTime.UtcNow < moved) Idle(main);
            Check(ReferenceEquals(main.Sessions[0], beta), "The tab menu did not move its tab left.");
            menu.IsOpen = false;

            // A right-click on Alpha's tab acts on Alpha, not the selected tab.
            var alphaMenu = main.CreateSessionTabContextMenu(alpha, alphaTab);
            alphaMenu.IsOpen = true;
            Idle(main);
            Check(ReferenceEquals(main.SessionStrip.SelectedItem, alpha), "Opening a tab menu did not select its tab.");
            alphaMenu.IsOpen = false;
        }
        finally
        {
            main.Sessions.Remove(alpha);
            main.Sessions.Remove(beta);
            Idle(main);
        }

        Console.WriteLine("PASS tab actions live in a per-tab context menu and the header overflow button");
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
