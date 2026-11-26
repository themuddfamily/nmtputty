using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using NmTputty.App;
using NmTputty.App.Services;
using NmTputty.App.ViewModels;
using NmTputty.App.Views;
using NmTputty.Core.Lifecycle;
using NmTputty.Core.Models;
using NmTputty.Core.Services;

/// <summary>
/// Private-desktop checks for richer session tabs: protocol and backend
/// glyphs, folder colour tags inherited by tabs, the folder properties
/// dialog and the new-session button after the last tab.
/// </summary>
internal static class SessionTabPresentationScenarios
{
    public static void RunAll()
    {
        CheckSwatchStyleUsesTagTokens();
        CheckProtocolPresentation();
        CheckFolderPropertiesWindow();
        CheckInheritedTabTags();
        CheckNewSessionButton();
    }

    private static void CheckSwatchStyleUsesTagTokens()
    {
        var style = (Style)Application.Current.FindResource("FolderTagSwatchStyle");
        foreach (var tag in FolderColorTags.All)
        {
            // Host the swatch so its DataTriggers and DynamicResource setters resolve.
            var swatch = new Border { Style = style, DataContext = new TagHolder(tag) };
            var host = new Window { Content = swatch, ShowInTaskbar = false, ShowActivated = false, Width = 40, Height = 40 };
            host.Show();
            host.UpdateLayout();
            host.Close();
            if (tag == FolderColorTag.None)
            {
                Check(swatch.Visibility == Visibility.Collapsed, "An untagged item showed a colour swatch.");
                continue;
            }

            var expected = ((SolidColorBrush)Application.Current.FindResource($"FolderTag{tag}Brush")).Color;
            Check(swatch.Visibility == Visibility.Visible &&
                swatch.Background is SolidColorBrush { Color: var actual } && actual == expected,
                $"The {tag} swatch did not use its FolderTag{tag}Brush token ({swatch.Visibility}, {swatch.Background}).");
        }

        Console.WriteLine("PASS folder tag swatches map each tag to its named brush token");
    }

    private static void CheckProtocolPresentation()
    {
        using var host = new Program.RecordingTerminalHost();
        TerminalSessionViewModel Session(ConnectionProtocol protocol, string? backend) => new(
            new ConnectionProfile { Protocol = protocol, TerminalBackendId = backend, Host = "h" },
            "Tab", host, new TerminalLifecycleCoordinator(new Program.NoOpLifecycleAdapter()));
        var ssh = Session(ConnectionProtocol.Ssh, null);
        var telnet = Session(ConnectionProtocol.Telnet, BuiltInTerminalBackends.KittyBackendId);
        Check(ssh.ProtocolGlyph == ConnectionProtocolGlyphs.For(ConnectionProtocol.Ssh) &&
            telnet.ProtocolGlyph != ssh.ProtocolGlyph &&
            ssh.ConnectionDescription == "SSH · PuTTY" && telnet.ConnectionDescription == "Telnet · KiTTY",
            "Tabs did not expose a protocol glyph and protocol/backend description.");
        var notified = false;
        ssh.PropertyChanged += (_, e) => notified |= e.PropertyName == nameof(TerminalSessionViewModel.ColorTag);
        ssh.ColorTag = FolderColorTag.Blue;
        Check(notified && ssh.ColorTagLabel == "Blue folder tag", "A tab colour tag change was not announced.");
        Console.WriteLine("PASS tabs expose protocol glyphs and a protocol and backend description");
    }

    private static void CheckFolderPropertiesWindow()
    {
        var window = new FolderPropertiesWindow("Production", FolderColorTag.Green);
        var list = (ListBox)window.FindName("ColorTagList");
        Check(list.Items.Count == FolderColorTags.All.Count && window.ColorTag == FolderColorTag.Green &&
            AutomationProperties.GetAutomationId(list) == "FolderColorTagList",
            "Folder properties did not offer every tag with the current tag selected.");
        list.SelectedItem = list.Items.Cast<FolderColorTagOption>().Single(option => option.ColorTag == FolderColorTag.Orange);
        ((TextBox)window.FindName("FolderNameText")).Text = "  Staging  ";
        Check(window.ColorTag == FolderColorTag.Orange && window.FolderName == "Staging",
            "Folder properties did not report the edited name and tag.");
        window.Close();
        Console.WriteLine("PASS folder properties edits the folder name and colour tag");
    }

    private static void CheckInheritedTabTags()
    {
        var parent = new ConnectionFolder { Name = "Production", Color = FolderColorTag.Red };
        var child = new ConnectionFolder { Name = "London", ParentId = parent.Id };
        var profile = new ConnectionProfile { Name = "Edge", Host = "edge.test", FolderId = child.Id };
        var document = new WorkspaceDocument
        {
            Folders = [parent, child],
            Profiles = [profile],
            ShellPreferences = new ShellPreferences { ConfirmQuitWithOpenSessions = false },
        };
        var main = new MainWindow(new MemoryStore(), document, false);
        try
        {
            using var host = new Program.RecordingTerminalHost();
            var saved = new TerminalSessionViewModel(profile.Copy(), "Edge", host, new TerminalLifecycleCoordinator(new Program.NoOpLifecycleAdapter()));
            var temporary = new TerminalSessionViewModel(new ConnectionProfile { Host = "adhoc.test" }, "Adhoc", host, new TerminalLifecycleCoordinator(new Program.NoOpLifecycleAdapter()));
            main.Sessions.Add(saved);
            main.Sessions.Add(temporary);
            var folderNode = main.TreeRoots.Single(node => node.Folder?.Id == parent.Id);
            Check(saved.ColorTag == FolderColorTag.Red && temporary.ColorTag == FolderColorTag.None &&
                folderNode.ColorTag == FolderColorTag.Red && folderNode.ToolTipText.Contains("Colour tag: Red", StringComparison.Ordinal),
                "A tab did not inherit its server's folder tag, or the tree did not show the folder swatch.");

            var update = typeof(MainWindow).GetMethod("UpdateSavedFolderAsync", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            var saved1 = ((Task<bool>)update.Invoke(main, [child.Id, "London", FolderColorTag.Purple])!).GetAwaiter().GetResult();
            typeof(MainWindow).GetMethod("RebuildTree", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(main, [null, null]);
            Check(saved1 && child.Color == FolderColorTag.Purple && saved.ColorTag == FolderColorTag.Purple,
                "Tagging a nearer folder did not update the open tab.");
            Console.WriteLine("PASS tabs inherit the nearest folder tag and follow folder edits");
            main.Sessions.Clear();
        }
        finally
        {
            main.Close();
            main.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }
    }

    private static void CheckNewSessionButton()
    {
        var document = new WorkspaceDocument { ShellPreferences = new ShellPreferences { ConfirmQuitWithOpenSessions = false } };
        var main = new MainWindow(new MemoryStore(), document, false);
        main.Show();
        try
        {
            main.UpdateLayout();
            var button = (Button)main.FindName("NewSessionTabButton");
            var strip = (ListBox)main.FindName("SessionStrip");
            Check(button is not null && AutomationProperties.GetAutomationId(button) == "NewSessionTabButton" &&
                ReferenceEquals(VisualTreeHelper.GetParent(button), VisualTreeHelper.GetParent(strip)) &&
                ((Panel)VisualTreeHelper.GetParent(button)).Children.IndexOf(button) >
                    ((Panel)VisualTreeHelper.GetParent(strip)).Children.IndexOf(strip),
                "The new-session button is not placed after the last tab.");
            var quickHost = (IInputElement)main.FindName("QuickHost");
            button!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            // Quick connect opens its toolbar flyout and focuses Host there.
            main.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Check(main.QuickConnectPopup.IsOpen &&
                (quickHost.IsKeyboardFocused ||
                 ReferenceEquals(FocusManager.GetFocusedElement(FocusManager.GetFocusScope((DependencyObject)quickHost)), quickHost)),
                "The new-session button did not run the Quick connect command.");
            main.QuickConnectPopup.IsOpen = false;
        }
        finally
        {
            main.Close();
            main.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }

        Console.WriteLine("PASS the new-session button after the last tab opens Quick connect");
    }

    private sealed record TagHolder(FolderColorTag ColorTag);

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class MemoryStore : IWorkspaceStore
    {
        public string FilePath => "memory";
        public Task<WorkspaceDocument> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(new WorkspaceDocument());
        public Task SaveAsync(WorkspaceDocument document, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
