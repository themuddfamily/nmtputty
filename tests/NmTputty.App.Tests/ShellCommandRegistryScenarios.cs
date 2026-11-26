using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using NmTputty.App;
using NmTputty.App.ViewModels;
using NmTputty.Core.Commands;
using NmTputty.Core.Models;
using NmTputty.Core.Services;

/// <summary>
/// Checks for the shell command registry: one registration per stable ID,
/// and the command palette, toolbar actions, menus and hotkeys resolving the
/// same command objects on a real (unshown-desktop) MainWindow.
/// </summary>
internal static class ShellCommandRegistryScenarios
{
    public static void RunAll()
    {
        CheckRegistryRules();
        var document = new WorkspaceDocument
        {
            Profiles = [new ConnectionProfile { Name = "Alpha", Host = "alpha.test" }],
            ShellPreferences = new ShellPreferences { ConfirmQuitWithOpenSessions = false },
        };
        var main = new MainWindow(new MemoryStore(), document, false);
        try
        {
            CheckEveryIdRegisteredOnce(main);
            CheckSurfacesShareCommands(main, document);
            CheckHotkeysResolve(main);
            CheckAvailabilityPerSurface(main);
        }
        finally
        {
            main.Close();
            main.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }
    }

    /// <summary>Performs a real button click: raises Click and executes its Command.</summary>
    internal static void Click(ButtonBase button) =>
        typeof(ButtonBase).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(button, []);

    private static void CheckRegistryRules()
    {
        var registry = new ShellCommandRegistry(action => action == HotkeyAction.NewServer ? "Ctrl+N" : string.Empty);
        var available = false;
        var runs = 0;
        var tracked = registry.Register(new("test.tracked", "Tracked", "Test", () => runs++)
        {
            Hotkey = HotkeyAction.NewServer,
            IsAvailable = () => available,
            UnavailableReason = "Not yet.",
        });
        var untracked = registry.Register(new("test.untracked", "Untracked", "Test", () => runs++)
        {
            IsAvailable = () => false,
            IsListed = false,
        });
        Check(Throws(() => registry.Register(new("test.tracked", "Again", "Test", () => { }))),
            "A command ID could be registered twice.");
        Check(Throws(() => registry.Register(new("Not Stable", "Bad", "Test", () => { }))),
            "A non-stable command ID was accepted.");
        Check(registry.Listed.SequenceEqual([tracked]) && registry.All.Count == 2 &&
              registry.DescribeListed().Single().Shortcut == "Ctrl+N" &&
              registry.DescribeListed().Single().UnavailableReason == "Not yet." &&
              !registry.DescribeListed().Single().IsAvailable,
            "The registry did not list, describe and explain commands as declared.");

        ICommand gated = tracked;
        Check(!gated.CanExecute(null) && !tracked.IsAvailable &&
              tracked.MenuCommand.CanExecute(null) && untracked.MenuCommand.CanExecute(null),
            "The gated command did not follow availability, or a menu command was gated.");
        gated.Execute(null);
        Check(runs == 0, "An unavailable command ran through its gated ICommand.");
        untracked.MenuCommand.Execute(null);
        registry.Invoke("test.tracked");
        Check(runs == 2, "Menu commands and Invoke did not run the action unconditionally.");

        var raised = 0;
        gated.CanExecuteChanged += (_, _) => raised++;
        tracked.PropertyChanged += (_, e) => raised += e.PropertyName == nameof(ShellCommand.IsAvailable) ? 1 : 0;
        available = true;
        registry.RefreshAvailability();
        Check(raised == 2 && gated.CanExecute(null) && tracked.IsAvailable,
            "Refreshing availability did not re-query the command and notify IsAvailable bindings.");
        Console.WriteLine("PASS shell command registry rejects duplicates and gates surfaces by declared availability");
    }

    private static void CheckEveryIdRegisteredOnce(MainWindow main)
    {
        static string[] Ids(Type type) => type
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral && field.FieldType == typeof(string))
            .Select(field => (string)field.GetRawConstantValue()!)
            .ToArray();

        var registry = main.Shell.Commands;
        var listed = Ids(typeof(ShellCommandIds));
        var auxiliary = Ids(typeof(ShellAuxiliaryCommandIds));
        var registered = registry.All.Select(command => command.Id).ToArray();
        Check(registered.Length == registered.Distinct(StringComparer.Ordinal).Count(),
            "A shell command ID is registered more than once.");
        Check(listed.Length == listed.Distinct().Count() && auxiliary.Intersect(listed).Count() == 0,
            "Shell command ID constants collide.");
        Check(listed.All(id => registry.TryGet(id, out var command) && command.IsListed),
            "A ShellCommandIds command is not registered as a palette command: " +
            string.Join(",", listed.Where(id => !registry.TryGet(id, out var command) || !command.IsListed)));
        Check(auxiliary.All(id => registry.TryGet(id, out var command) && !command.IsListed),
            "An auxiliary command is missing or listed in the palette.");
        Check(registered.OrderBy(id => id).SequenceEqual(listed.Concat(auxiliary).OrderBy(id => id)),
            "The registry contains a command without a stable ID constant.");
        Check(registry.Listed.Select(command => command.Id).SequenceEqual(registry.DescribeListed().Select(d => d.Id)),
            "The palette snapshot is not the listed registry commands in order.");
        Console.WriteLine("PASS every shell command ID is registered exactly once");
    }

    private static void CheckSurfacesShareCommands(MainWindow main, WorkspaceDocument document)
    {
        var registry = main.Shell.Commands;
        var rebuild = typeof(MainWindow).GetMethod("RebuildToolbarActions", BindingFlags.Instance | BindingFlags.NonPublic)!;
        foreach (var chunk in registry.Listed.Select(command => command.Id).Chunk(ToolbarCommandPreferences.MaximumCommandCount))
        {
            document.ShellPreferences = document.ShellPreferences with { ToolbarCommandIds = chunk };
            rebuild.Invoke(main, []);
            var buttons = main.ToolbarActionsPanel.Children.OfType<Button>().ToArray();
            Check(buttons.Length == chunk.Length &&
                  buttons.Zip(chunk).All(pair => ReferenceEquals(pair.First.Command, registry[pair.Second]) &&
                      AutomationProperties.GetAutomationId(pair.First) == ToolbarCommandPresentation.AutomationIdFor(pair.Second) &&
                      AutomationProperties.GetName(pair.First) == registry[pair.Second].DisplayName),
                "A toolbar action does not run the registry command for its ID.");
        }

        document.ShellPreferences = document.ShellPreferences with { ToolbarCommandIds = ["tools.not-installed", ShellAuxiliaryCommandIds.Exit] };
        rebuild.Invoke(main, []);
        Check(main.ToolbarActionsPanel.Children.OfType<Button>().All(button => button.Command is null && !button.IsEnabled),
            "Unknown or unlisted toolbar IDs were not rendered as disabled placeholders.");
        document.ShellPreferences = document.ShellPreferences with { ToolbarCommandIds = ToolbarCommandDefaults.Create() };
        rebuild.Invoke(main, []);

        // Menus bind to the same registry entries the toolbar and palette use.
        var menuCommands = new Dictionary<string, string>
        {
            ["AddServerMenuItem"] = ShellCommandIds.ServerAdd,
            ["EditTreeItemMenuItem"] = ShellCommandIds.ServerEdit,
            ["DeleteTreeItemMenuItem"] = ShellCommandIds.ServerDelete,
            ["MoveTreeItemMenuItem"] = ShellCommandIds.ServerMove,
            ["MoveTreeItemContextMenuItem"] = ShellCommandIds.ServerMove,
            ["AttachPuttyWindowMenuItem"] = ShellCommandIds.SessionAttach,
            ["SendScriptMenuItem"] = ShellCommandIds.SessionSendScript,
            ["FocusTerminalMenuItem"] = ShellCommandIds.SessionFocusTerminal,
            ["RenameSessionMenuItem"] = ShellCommandIds.SessionRename,
            ["DetachSessionMenuItem"] = ShellCommandIds.SessionDetach,
            ["CloseSessionMenuItem"] = ShellCommandIds.SessionClose,
            ["TerminalSettingsMenuItem"] = ShellCommandIds.SessionTerminalSettings,
            ["ResetDockedLayoutMenuItem"] = ShellCommandIds.ViewLayoutResetDocked,
            ["CommandPaletteMenuItem"] = ShellAuxiliaryCommandIds.CommandPalette,
            ["PuttyConfigurationMenuItem"] = ShellCommandIds.ToolsPuttyConfiguration,
            ["SettingsMenuItem"] = ShellCommandIds.ToolsSettings,
            ["ExportServerTreeMenuItem"] = ShellAuxiliaryCommandIds.ServerExportTree,
            ["ImportMenu.NmtputtyTree"] = ShellAuxiliaryCommandIds.ServerImportTree,
            ["CommandPaletteAccessButton"] = ShellAuxiliaryCommandIds.CommandPalette,
            ["FocusTerminalAccessButton"] = ShellCommandIds.SessionFocusTerminal,
            ["HotkeysAccessButton"] = ShellCommandIds.ToolsHotkeys,
            ["SendBarToggleButton"] = ShellCommandIds.ViewToggleSendBar,
        };
        var roots = new DependencyObject[] { main, ((TreeView)main.FindName("ServerTree")).ContextMenu };
        var sources = roots.SelectMany(Descendants).OfType<ICommandSource>().OfType<FrameworkElement>()
            .GroupBy(AutomationProperties.GetAutomationId)
            .ToDictionary(group => group.Key, group => group.First());
        foreach (var (automationId, commandId) in menuCommands)
        {
            Check(sources.TryGetValue(automationId, out var source) &&
                  ReferenceEquals(((ICommandSource)source).Command, registry[commandId].MenuCommand),
                $"{automationId} does not run the registry command {commandId}.");
        }

        Check(new[] { ShellCommandIds.ViewLayoutTabbed, ShellCommandIds.ViewLayoutGrid, ShellCommandIds.ViewLayoutColumns,
                  ShellCommandIds.ViewLayoutRows, ShellCommandIds.ViewLayoutDocked }
                .Zip(new[] { "SingleLayoutMenu", "GridLayoutMenu", "ColumnsLayoutMenu", "RowsLayoutMenu", "DockedLayoutMenu" })
                .All(pair => ReferenceEquals(((MenuItem)main.FindName(pair.Second)).Command, registry[pair.First].MenuCommand)),
            "Terminal layout menu items do not run the palette's layout commands.");
        var commandBound = roots.SelectMany(Descendants).OfType<MenuItem>().Where(item => item.Command is not null).ToArray();
        Check(commandBound.Length > 40 && commandBound.All(item =>
                  registry.All.Any(command => ReferenceEquals(item.Command, command.MenuCommand))),
            "A menu item is bound to a command outside the shell registry.");
        Console.WriteLine("PASS command palette, toolbar actions and menus resolve the same registry commands");
    }

    private static void CheckHotkeysResolve(MainWindow main)
    {
        Check(Enum.GetValues<HotkeyAction>().All(action =>
                main.Shell.Commands.TryGet(HotkeyCommandRouting.CommandIdFor(action), out _)),
            "A hotkey routes to a command that is not registered.");
        Console.WriteLine("PASS every application hotkey routes to a registered shell command");
    }

    private static void CheckAvailabilityPerSurface(MainWindow main)
    {
        // Without a tree selection Edit is unavailable in the palette and on
        // the toolbar, but the menu item stays enabled as it always has.
        var registry = main.Shell.Commands;
        var editButton = main.ToolbarActionsPanel.Children.OfType<Button>()
            .Single(button => AutomationProperties.GetAutomationId(button) == "EditTreeItemButton");
        var editMenu = (MenuItem)main.FindName("EditTreeItemMenu");
        var edit = registry.DescribeListed().Single(descriptor => descriptor.Id == ShellCommandIds.ServerEdit);
        Check(main.Shell.ServerTree.SelectedItem is null && !edit.IsAvailable &&
              edit.UnavailableReason == "Select a server or folder first." &&
              !editButton.IsEnabled && editMenu.IsEnabled &&
              AutomationProperties.GetHelpText(editButton).EndsWith("Select a server or folder first.", StringComparison.Ordinal),
            "Unavailable Edit was not explained in the palette and toolbar while its menu item stayed enabled.");

        var node = main.TreeRoots.Single();
        main.Shell.ServerTree.SelectedItem = node;
        typeof(MainWindow).GetMethod("UpdateTreeSelectionActions", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(main, []);
        Check(editButton.IsEnabled && editMenu.IsEnabled &&
              registry.DescribeListed().Single(descriptor => descriptor.Id == ShellCommandIds.ServerEdit).IsAvailable &&
              AutomationProperties.GetHelpText(editButton) == "Edit the selected saved tree item.",
            "Selecting a server did not make Edit available on every surface.");
        main.Shell.ServerTree.SelectedItem = null;
        typeof(MainWindow).GetMethod("UpdateTreeSelectionActions", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(main, []);
        Console.WriteLine("PASS unavailable commands stay discoverable with an explanation on each surface");
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            foreach (var descendant in Descendants(child))
            {
                yield return descendant;
            }
        }
    }

    private static bool Throws(Action action)
    {
        try
        {
            action();
            return false;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            return true;
        }
    }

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
