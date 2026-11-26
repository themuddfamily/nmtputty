using System.Windows.Automation;
using System.Windows.Controls;
using NmTputty.App;
using NmTputty.App.ViewModels;
using NmTputty.Core.Commands;
using NmTputty.Core.Lifecycle;
using NmTputty.Core.Models;
using NmTputty.Core.Services;

/// <summary>
/// Private-desktop checks for the informative server tree: protocol and
/// folder glyphs, the hover summary, the live-session indicator and the
/// Move to folder entry points that replace the sidebar button.
/// </summary>
internal static class ServerTreePresentationScenarios
{
    public static void RunAll()
    {
        CheckGlyphsAndToolTips();
        CheckOpenIndicatorAndMoveEntryPoints();
    }

    private static void CheckGlyphsAndToolTips()
    {
        var glyphs = Enum.GetValues<ConnectionProtocol>()
            .Select(protocol => new TreeItemViewModel(new ConnectionProfile { Protocol = protocol }).Glyph)
            .ToArray();
        var folder = new TreeItemViewModel(new ConnectionFolder { Name = "Group", IsExpanded = false });
        var closedGlyph = folder.Glyph;
        folder.Children.Add(new TreeItemViewModel(new ConnectionProfile()));
        var glyphNotified = false;
        folder.PropertyChanged += (_, e) => glyphNotified |= e.PropertyName == nameof(TreeItemViewModel.Glyph);
        folder.IsExpanded = true;
        Check(glyphs.Distinct().Count() == glyphs.Length && !glyphs.Contains(closedGlyph) &&
            folder.Glyph != closedGlyph && glyphNotified,
            "Tree glyphs do not distinguish protocols, folders and open folders.");

        var ssh = new ConnectionProfile
        {
            Name = "Web",
            Host = "web.example.test",
            Username = "deploy",
            Port = 2222,
            Protocol = ConnectionProtocol.Ssh,
            StartupScript = "SCRIPT-CANARY",
            ExtraArguments = "-pw ARGUMENT-CANARY",
        };
        var tip = new TreeItemViewModel(ssh).ToolTipText;
        Check(tip.Contains("Host: web.example.test", StringComparison.Ordinal) &&
            tip.Contains("User: deploy", StringComparison.Ordinal) &&
            tip.Contains("Port: 2222", StringComparison.Ordinal) &&
            tip.Contains("Protocol: SSH", StringComparison.Ordinal) &&
            !tip.Contains("CANARY", StringComparison.Ordinal),
            "The server tooltip did not summarise host, user, port and protocol without secrets: " + tip);
        var serial = new TreeItemViewModel(new ConnectionProfile
        {
            Name = "Console",
            Host = "COM3",
            Username = "ignored",
            Protocol = ConnectionProtocol.Serial,
            Port = null,
        }).ToolTipText;
        var telnetDefault = new TreeItemViewModel(new ConnectionProfile { Host = "t", Protocol = ConnectionProtocol.Telnet, Port = null }).ToolTipText;
        Check(!serial.Contains("Port:", StringComparison.Ordinal) && !serial.Contains("User:", StringComparison.Ordinal) &&
            serial.Contains("Protocol: Serial", StringComparison.Ordinal) && telnetDefault.Contains("Port: 23", StringComparison.Ordinal),
            "The server tooltip showed settings the protocol ignores, or omitted its default port.");
        Console.WriteLine("PASS tree shows protocol and folder glyphs and a secret-free host, user, port and protocol tooltip");
    }

    private static void CheckOpenIndicatorAndMoveEntryPoints()
    {
        var group = new ConnectionFolder { Name = "Group" };
        var other = new ConnectionFolder { Name = "Other" };
        var profile = new ConnectionProfile { Name = "Alpha", Host = "alpha.test", FolderId = group.Id };
        var document = new WorkspaceDocument
        {
            Folders = [group, other],
            Profiles = [profile],
            ShellPreferences = new ShellPreferences { ConfirmQuitWithOpenSessions = false },
        };
        var main = new MainWindow(new MemoryStore(), document, false);
        try
        {
            Check(main.FindName("MoveTreeItemButton") is null,
                "The permanent Move button beside the search box is still present.");
            TreeItemViewModel Node() => Enumerate(main.TreeRoots).Single(node => node.Profile?.Id == profile.Id);
            Check(!Node().IsOpen, "A server without a session was marked open.");

            using var host = new Program.RecordingTerminalHost();
            var session = new TerminalSessionViewModel(
                profile.Copy(), "Alpha", host, new TerminalLifecycleCoordinator(new Program.NoOpLifecycleAdapter()));
            main.Sessions.Add(session);
            Check(Node().IsOpen && Node().OpenSessionCount == 1 &&
                Node().AutomationHelpText.Contains("Open in 1 tab", StringComparison.Ordinal) &&
                Node().ToolTipText.Contains("Open in 1 tab", StringComparison.Ordinal),
                "Opening a session did not mark its saved server as open.");
            typeof(MainWindow).GetMethod("RebuildTree", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(main, [null, null]);
            Check(Node().IsOpen, "A tree rebuild lost the open-session indicator.");
            main.Sessions.Remove(session);
            Check(!Node().IsOpen, "Closing the session left its saved server marked open.");
            Console.WriteLine("PASS tree marks servers with live sessions and clears the mark when they close");

            // Move to folder… stays reachable from the Server menu, the tree
            // context menu and the command palette, all enabled by selection.
            var serverMenuItem = (MenuItem)main.FindName("MoveTreeItemMenu");
            var contextMenuItem = (MenuItem)main.FindName("MoveTreeItemContextMenu");
            var serverMenu = MenuStructureScenarios.TopLevel(main, "ServerMenu");
            var contextMenu = ((TreeView)main.FindName("ServerTree")).ContextMenu;
            Check(serverMenu.Items.Contains(serverMenuItem) && contextMenu.Items.Contains(contextMenuItem) &&
                AutomationProperties.GetAutomationId(serverMenuItem) == "MoveTreeItemMenuItem" &&
                AutomationProperties.GetAutomationId(contextMenuItem) == "MoveTreeItemContextMenuItem" &&
                !serverMenuItem.IsEnabled && !contextMenuItem.IsEnabled && !MoveCommand(main).IsAvailable,
                "Move to folder was not reachable, or was enabled without a selection.");
            typeof(MainWindow).GetField("_selectedTreeItem", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .SetValue(main, Node());
            typeof(MainWindow).GetMethod("UpdateTreeSelectionActions", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(main, []);
            Check(serverMenuItem.IsEnabled && contextMenuItem.IsEnabled && MoveCommand(main).IsAvailable,
                "Selecting a movable server did not enable every Move to folder entry point.");
            Console.WriteLine("PASS Move to folder is available from the Server menu, tree context menu and command palette");
        }
        finally
        {
            main.Close();
            main.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }
    }

    private static ShellCommandDescriptor MoveCommand(MainWindow main) =>
        ((System.Collections.IEnumerable)typeof(MainWindow)
            .GetMethod("BuildCommandPaletteCommands", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(main, [])!).Cast<object>()
            .Select(command => (ShellCommandDescriptor)command.GetType().GetProperty("Descriptor")!.GetValue(command)!)
            .Single(descriptor => descriptor.Id == ShellCommandIds.ServerMove);

    private static IEnumerable<TreeItemViewModel> Enumerate(IEnumerable<TreeItemViewModel> nodes) =>
        nodes.SelectMany(node => new[] { node }.Concat(Enumerate(node.Children)));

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
