using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Xml.Linq;
using NmTputty.App;
using NmTputty.App.Services;
using NmTputty.App.Views;
using NmTputty.Core.Automation;
using NmTputty.Core.Commands;
using NmTputty.Core.Models;
using NmTputty.Core.Services;
using NmTputty.Core.Sources;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Diagnostics;
using System.IO;

internal static class FeatureViewScenarios
{
    public static void RunAll()
    {
        var desktopName = "NmtFeatureViews-" + Guid.NewGuid().ToString("N");
        var desktop = CreateDesktop(desktopName, null, IntPtr.Zero, 0, 0x01FF, IntPtr.Zero);
        if (desktop == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            var executable = Environment.ProcessPath ?? throw new InvalidOperationException("The test process executable is unavailable.");
            var start = new ProcessStartInfo(executable)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                start.ArgumentList.Add(typeof(FeatureViewScenarios).Assembly.Location);
            start.ArgumentList.Add("--feature-views");
            start.ArgumentList.Add(desktopName);
            using var child = Process.Start(start) ?? throw new InvalidOperationException("The private-desktop test process did not start.");
            var output = child.StandardOutput.ReadToEndAsync();
            var error = child.StandardError.ReadToEndAsync();
            if (!child.WaitForExit(45_000))
            {
                child.Kill(entireProcessTree: true);
                child.WaitForExit();
                throw new TimeoutException("The private-desktop view checks did not finish.");
            }
            Console.Write(output.GetAwaiter().GetResult());
            if (child.ExitCode != 0) throw new InvalidOperationException(error.GetAwaiter().GetResult());
        }
        finally
        {
            // WPF's process-wide rendering thread releases its desktop when
            // the child exits, before the parent closes the desktop handle.
            if (!CloseDesktop(desktop)) throw new Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    public static int RunChild(string desktopName)
    {
        var desktop = OpenDesktop(desktopName, 0, false, 0x01FF);
        if (desktop == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        Exception? failure = null;
        var worker = new Thread(() =>
        {
            try
            {
                if (!SetThreadDesktop(desktop)) throw new Win32Exception(Marshal.GetLastWin32Error());
                RunViews();
            }
            catch (Exception exception) { failure = exception; }
            finally { Application.Current?.Shutdown(); }
        })
        { IsBackground = true };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        if (!worker.Join(TimeSpan.FromSeconds(40))) throw new TimeoutException("The private view worker did not finish.");
        if (failure is null) return 0;
        Console.Error.WriteLine(failure);
        return 1;
    }

    private static void RunViews()
    {
        var resources = new Application();
        using var sourceResources = typeof(FeatureViewScenarios).Assembly.GetManifestResourceStream("FeatureViewResources.xaml")!;
        var resourceDocument = XDocument.Load(sourceResources).Root!;
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var dictionary = new XElement(presentation + "ResourceDictionary", resourceDocument.Attributes().Where(attribute => attribute.IsNamespaceDeclaration),
            resourceDocument.Element(presentation + "Application.Resources")!.Elements());
        foreach (var attribute in dictionary.Attributes().Where(attribute => attribute.Value.StartsWith("clr-namespace:", StringComparison.Ordinal) && !attribute.Value.Contains(";assembly=", StringComparison.Ordinal)))
            attribute.Value += ";assembly=nmtputty";
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        dictionary.Elements().Where(element => (string?)element.Attribute(xaml + "Key") is "AppWindowStyle" or "WindowCaptionButtonStyle").Remove();
        dictionary.AddFirst(new XElement(presentation + "Style", new XAttribute(xaml + "Key", "AppWindowStyle"), new XAttribute("TargetType", "{x:Type Window}")));
        resources.Resources = (ResourceDictionary)XamlReader.Parse(dictionary.ToString());
        // These unshown views do not need native window chrome. The compiled
        // application chrome is exercised by isolated native acceptance.
        resources.Resources["AppWindowStyle"] = new Style(typeof(Window));
        resources.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var source = new ConnectionProfile { Host = "manual.example.test", Port = 2222, StartupScriptDelaySeconds = 2.5 };
        var putty = new ConnectionSourceItem("putty-test", "Saved test", "putty", "Saved test", "saved.example.test", "source-user", ConnectionProtocol.Telnet, 2323);
        var defaults = new ConnectionSourceItem("default", "Default Settings", "putty", "Default Settings", "", "", ConnectionProtocol.Ssh, null);
        var kitty = new ConnectionSourceItem("kitty-test", "Other backend", "kitty", "Other backend", "kitty.example.test", "", ConnectionProtocol.Ssh, 22);
        var editor = new ProfileEditorWindow(source, [], new TerminalScriptCompiler(), BuiltInTerminalBackends.Adapters,
            _ => Task.FromResult<IReadOnlyList<ConnectionSourceItem>>([putty, defaults, kitty]));
        editor.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        var sessions = Named<ComboBox>(editor, "PuttySessionText");
        Check(sessions.IsEditable && sessions.Items.Count == 2 && !sessions.Items.Contains(kitty), "The saved-session picker did not filter terminal backends.");
        sessions.SelectedItem = putty;
        Check(Named<TextBox>(editor, "HostText").Text == "" && Named<TextBox>(editor, "PortText").Text == "" &&
            Named<TextBlock>(editor, "SavedSessionSummary").Text.Contains("saved.example.test"), "Selecting a saved configuration did not show its endpoint or clear manual overrides.");
        Named<TextBox>(editor, "HostText").Text = "manual.example.test";
        Named<TextBox>(editor, "PortText").Text = "2222";
        sessions.SelectedItem = defaults;
        Check(Named<TextBox>(editor, "HostText").Text == "manual.example.test" && Named<TextBox>(editor, "PortText").Text == "2222", "Default Settings discarded the explicit endpoint.");
        var credentials = Named<ComboBox>(editor, "CredentialChangeCombo");
        var password = Named<PasswordBox>(editor, "CredentialPasswordBox");
        Check(password.Password.Length == 0 && !password.IsEnabled, "The editor exposed an existing stored secret.");
        credentials.SelectedIndex = 1;
        password.Password = "DISPOSABLE-VIEW-CANARY";
        Check(password.IsEnabled, "Replacing a credential did not enable the entry field.");
        credentials.SelectedIndex = 2;
        Check(password.Password.Length == 0 && !password.IsEnabled, "Changing away from replacement retained typed secret text.");
        editor.Close();
        Check(!source.AutoLoginEnabled && source.Host == "manual.example.test" && source.Port == 2222, "Cancelling the editor changed the source profile.");

        var settings = CreateSettings(new WorkspaceSettings { SaveProgramLayout = false, RestoreOpenSessions = true, GlobalAutoReconnect = true, GlobalReconnectIntervalSeconds = 7 });
        Check(Named<CheckBox>(settings, "SaveProgramLayoutCheck").IsChecked == false && Named<CheckBox>(settings, "RestoreSessionsCheck").IsChecked == true &&
            Named<CheckBox>(settings, "GlobalReconnectCheck").IsChecked == true, "Settings combined independent save flags or lost global reconnect.");
        settings.Close();
        var bulk = new BulkCredentialUpdateWindow(["One", "Two"], new WindowsCredentialManagerProvider().Descriptor);
        Named<CheckBox>(bulk, "UpdateCredentialCheck").IsChecked = false;
        Named<CheckBox>(bulk, "UpdateUsernameCheck").IsChecked = true;
        Check(Named<PasswordBox>(bulk, "CredentialPasswordBox").Password.Length == 0, "Username-only bulk editing required or exposed a password.");
        bulk.Close();
        var reference = new ScriptReferenceWindow();
        var commands = Named<ListBox>(reference, "CommandsList");
        Check(commands.Items.Count == Enum.GetValues<TerminalAutomationKey>().Length + 1 && commands.Items.Cast<object>().Any(item => item.ToString()!.Contains("_KEY:Ctrl+C")), "The script reference omitted supported control keys.");
        reference.Close();
        var hotkeysHost = CreateSettings(new WorkspaceSettings { Hotkeys = HotkeyDefaults.Create() }, category: SettingsCategory.Hotkeys);
        var hotkeys = Named<HotkeysEditor>(hotkeysHost, "HotkeysEditorControl");
        Check(hotkeys.Rows.Any(row => row.Action == HotkeyAction.TerminalMenu && row.Gesture == "Apps") && hotkeys.Rows.Any(row => row.Action == HotkeyAction.NewServer && row.Gesture == "Ctrl+N"), "The shortcut editor omitted new actions or their defaults.");
        hotkeysHost.Close();
        var bottomDocument = new WorkspaceDocument
        {
            Profiles = [new() { Name = "Alpha", Host = "alpha.test" }, new() { Name = "Beta", Host = "beta.test", IncludeInBatch = false }],
            ShellPreferences = new ShellPreferences { TabPlacement = SessionTabPlacement.Bottom }
        };
        var main = new MainWindow(new MemoryStore(), bottomDocument, false);
        Check(Grid.GetRow(Named<Grid>(main, "SessionHeader")) == 1 && Grid.GetRow(Named<Grid>(main, "TerminalSurface")) == 0, "Bottom tabs were not placed below the terminal surface.");
        var highlight = typeof(MainWindow).GetMethod("HighlightTreeItem", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var nodes = main.TreeRoots.ToArray();
        highlight.Invoke(main, [nodes[0], false, false]);
        highlight.Invoke(main, [nodes[1], true, false]);
        Check(nodes.All(node => node.IsHighlighted) && !bottomDocument.Profiles[1].IncludeInBatch, "Ctrl selection did not independently highlight servers.");
        highlight.Invoke(main, [nodes[1], true, false]);
        Check(nodes[0].IsHighlighted && !nodes[1].IsHighlighted, "Ctrl deselection retained the clicked server in the action set.");
        highlight.Invoke(main, [nodes[0], false, true]);
        Check(nodes.All(node => node.IsHighlighted), "Shift selection did not extend the visible range.");
        var originalIds = bottomDocument.Profiles.Select(profile => profile.Id).ToHashSet();
        var tree = Named<TreeView>(main, "ServerTree");
        var dragConstructor = typeof(DragEventArgs).GetConstructors(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            .Single(constructor => constructor.GetParameters().Length == 5);
        var drag = (DragEventArgs)dragConstructor.Invoke([
            new DataObject(typeof(NmTputty.App.ViewModels.TreeItemViewModel), nodes[0]),
            DragDropKeyStates.ControlKey, DragDropEffects.Copy | DragDropEffects.Move, tree, new Point(0, 0)
        ]);
        drag.RoutedEvent = DragDrop.DropEvent;
        drag.Source = tree;
        tree.RaiseEvent(drag);
        Check(drag.Handled && drag.Effects == DragDropEffects.Copy && bottomDocument.Profiles.Count == 4 &&
            bottomDocument.Profiles.Select(profile => profile.Id).Distinct().Count() == 4 &&
            originalIds.All(id => bottomDocument.Profiles.Any(profile => profile.Id == id)),
            "A Ctrl drop did not route through the saved-tree copy transaction with independent identities.");
        main.Close();
        main.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        CheckTreeDoubleClick();
        CheckUnifiedSettings();
        ProfileEditorViewScenarios.RunAll();
        CheckModalSaves(source);
        Console.WriteLine("PASS private-desktop WPF picker, credential clearing, modal saves, Ctrl-drop, multi-selection, bottom tabs and command-reference checks");
    }

    private static void CheckTreeDoubleClick()
    {
        var folder = new ConnectionFolder { Name = "Group" };
        var profile = new ConnectionProfile { Name = "Nested server", Host = "nested.test", FolderId = folder.Id };
        var document = new WorkspaceDocument
        {
            Folders = [folder],
            Profiles = [profile],
            ShellPreferences = new ShellPreferences { ConfirmQuitWithOpenSessions = false }
        };
        document.Settings.PuttyPath = Environment.ProcessPath!;
        var descriptor = BuiltInTerminalBackends.Catalog.Default;
        var backend = new Program.RecordingTerminalBackendAdapter(descriptor, "putty.exe")
        {
            LaunchExecutableOverride = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "putty.exe")
        };
        var main = new MainWindow(new MemoryStore(), document, false,
            terminalBackends: new TerminalBackendAdapterCatalog([backend], descriptor.Id));
        main.Show();
        try
        {
            main.UpdateLayout();
            var tree = Named<TreeView>(main, "ServerTree");
            var folderItem = (TreeViewItem)tree.ItemContainerGenerator.ContainerFromIndex(0);
            folderItem.SetCurrentValue(TreeViewItem.IsExpandedProperty, false);
            RaiseLeftClick(folderItem, 2);
            main.UpdateLayout();
            Check(folderItem.IsExpanded && backend.CreateCount == 0, "Double-clicking the folder did not expand it without launching a session.");

            var serverItem = (TreeViewItem)folderItem.ItemContainerGenerator.ContainerFromIndex(0);
            RaiseLeftClick(serverItem, 1);
            Check(serverItem.IsSelected && backend.CreateCount == 0, "A single click did not select the nested server without launching it.");
            main.Dispatcher.Invoke(() => RaiseLeftClick(serverItem, 2));
            Check(backend.CreateCount == 1 && backend.LastProfile?.Id == profile.Id,
                "Double-clicking the nested server did not open exactly the clicked profile.");
        }
        finally
        {
            main.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            main.Dispatcher.Invoke(main.Close);
            main.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }
        Console.WriteLine("PASS double-click expands a folder and opens the clicked nested server");
    }

    private static void RaiseLeftClick(TreeViewItem item, int clickCount)
    {
        var click = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
        {
            RoutedEvent = Mouse.PreviewMouseDownEvent
        };
        typeof(MouseButtonEventArgs).GetProperty(nameof(MouseButtonEventArgs.ClickCount))!.SetValue(click, clickCount);
        ((UIElement)item.Template.FindName("HeaderSurface", item)).RaiseEvent(click);
    }

    private static void CheckModalSaves(ConnectionProfile source)
    {
        var bulk = new BulkCredentialUpdateWindow(["One", "Two"], new WindowsCredentialManagerProvider().Descriptor);
        Named<CheckBox>(bulk, "UpdateCredentialCheck").IsChecked = false;
        Named<CheckBox>(bulk, "UpdateUsernameCheck").IsChecked = true;
        Named<TextBox>(bulk, "UsernameText").Text = "bulk-user";
        AcceptModal(bulk, () => Named<Button>(bulk, "ApplyButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
        Check(bulk.Username == "bulk-user" && bulk.Credential is null, "Username-only bulk acceptance required a credential or lost the username.");
        var clear = new BulkCredentialUpdateWindow(["One", "Two"], new WindowsCredentialManagerProvider().Descriptor);
        Named<CheckBox>(clear, "UpdateCredentialCheck").IsChecked = false;
        Named<CheckBox>(clear, "UpdateUsernameCheck").IsChecked = true;
        AcceptModal(clear, () => Named<Button>(clear, "ApplyButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
        Check(clear.Username == string.Empty && clear.Credential is null, "An explicit empty username did not request clearing the selected usernames.");

        var replace = new ProfileEditorWindow(source, [], new TerminalScriptCompiler(), BuiltInTerminalBackends.Adapters);
        Named<ComboBox>(replace, "CredentialChangeCombo").SelectedIndex = 1;
        Named<PasswordBox>(replace, "CredentialPasswordBox").Password = "DISPOSABLE-MODAL-CANARY";
        AcceptModal(replace, () => AutomationButton(replace, "ProfileSaveButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
        using (replace.Credential)
            Check(replace.Credential is not null && Named<PasswordBox>(replace, "CredentialPasswordBox").Password.Length == 0,
                "Accepting profile credentials did not produce a lease and clear the entry field.");

        var forget = new ProfileEditorWindow(source, [], new TerminalScriptCompiler(), BuiltInTerminalBackends.Adapters);
        Named<ComboBox>(forget, "CredentialChangeCombo").SelectedIndex = 2;
        AcceptModal(forget, () => AutomationButton(forget, "ProfileSaveButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
        Check(forget.CredentialChange == NmTputty.Core.Security.ProfileCredentialChange.Forget && forget.Credential is null,
            "Accepting Forget did not select the credential deletion operation.");

        var putty = TerminalExecutableResolver.Find(new WorkspaceSettings(), BuiltInTerminalBackends.Catalog.Default);
        if (putty is not null)
        {
            var settings = CreateSettings(new WorkspaceSettings { PuttyPath = putty });
            Named<CheckBox>(settings, "RestoreSessionsCheck").IsChecked = true;
            Named<CheckBox>(settings, "SaveProgramLayoutCheck").IsChecked = false;
            Named<CheckBox>(settings, "GlobalReconnectCheck").IsChecked = true;
            Named<TextBox>(settings, "GlobalReconnectIntervalText").Text = 7.5.ToString(System.Globalization.CultureInfo.CurrentCulture);
            AcceptModal(settings, () => AutomationButton(settings, "SettingsSaveButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
            Check(settings.Settings.RestoreOpenSessions && !settings.Settings.SaveProgramLayout && settings.Settings.GlobalAutoReconnect && settings.Settings.GlobalReconnectIntervalSeconds == 7.5,
                "Saving Settings combined independent switches or lost global reconnect controls.");
            Console.WriteLine("PASS private-desktop Settings save preserves independent switches and fixed reconnect interval");
        }
    }

    private static readonly ShellCommandDescriptor[] SettingsToolbarCommands =
    [
        new(ShellCommandIds.ToolsSettings, "Settings", "Tools", "Open application settings."),
        new(ShellCommandIds.ToolsHotkeys, "Hotkeys", "Tools", "Edit application hotkeys."),
        new(ShellCommandIds.ToolsAppearance, "Appearance", "Tools", "Edit application appearance."),
    ];

    private static SettingsWindow CreateSettings(
        WorkspaceSettings settings,
        ShellPreferences? preferences = null,
        SettingsCategory? category = null) =>
        new(settings, preferences ?? new ShellPreferences(), new WindowsCredentialManagerProvider().Descriptor,
            SettingsToolbarCommands, category);

    private static void CheckUnifiedSettings()
    {
        // Every category loads in one window, with exactly one page shown at a time.
        var window = CreateSettings(new WorkspaceSettings(), category: SettingsCategory.General);
        window.Show();
        try
        {
            var categoryList = Named<ListBox>(window, "CategoryList");
            var categories = Enum.GetValues<SettingsCategory>();
            Check(categoryList.Items.Count == categories.Length, "The Settings category list does not match the categories.");
            foreach (var category in categories)
            {
                window.SelectCategory(category);
                window.UpdateLayout();
                var page = window.GetCategoryPage(category);
                Check(window.SelectedCategory == category && page.IsVisible && page.ActualHeight > 0 &&
                    categoryList.SelectedItem is ListBoxItem { Tag: SettingsCategory selected } && selected == category &&
                    categories.Where(other => other != category).All(other => !window.GetCategoryPage(other).IsVisible),
                    $"The {category} Settings category did not load as the only visible page.");
            }
            Check(Named<HotkeysEditor>(window, "HotkeysEditorControl").Rows.Count == Enum.GetValues<HotkeyAction>().Length,
                "The Hotkeys category did not host the hotkey editor.");
            Check(Named<ListBox>(Named<ToolbarActionsEditor>(window, "ToolbarActionsEditorControl"), "ConfiguredToolbarCommandList").Items.Count == ToolbarCommandDefaults.Create().Count,
                "The Toolbar category did not host the toolbar actions editor.");

            // Theme appears exactly once across every category.
            var themeSelectors = Descendants(window).OfType<System.Windows.Controls.Primitives.Selector>()
                .Where(selector => selector.Items.Cast<object>().Any(item =>
                    (item as ListBoxItem)?.Tag as string == "Dark" || item as string == "Dark"))
                .ToArray();
            var themeNamed = Descendants(window).OfType<FrameworkElement>()
                .Count(element => System.Windows.Automation.AutomationProperties.GetName(element) == "Application theme");
            Check(themeSelectors.Length == 1 && themeNamed == 1 &&
                System.Windows.Automation.AutomationProperties.GetAutomationId(themeSelectors[0]) == "AppearanceThemeListBox" &&
                ReferenceEquals(FindAncestorPage(window, themeSelectors[0]), window.GetCategoryPage(SettingsCategory.Appearance)),
                "Theme must appear exactly once, in the Appearance category.");
        }
        finally
        {
            window.Close();
        }
        Console.WriteLine("PASS unified Settings loads every category and shows Theme exactly once");

        // The last selected category is remembered for the session.
        var first = CreateSettings(new WorkspaceSettings(), category: SettingsCategory.Sessions);
        first.SelectCategory(SettingsCategory.Toolbar);
        first.Close();
        var reopened = CreateSettings(new WorkspaceSettings());
        Check(reopened.SelectedCategory == SettingsCategory.Toolbar && SettingsWindow.LastSelectedCategory == SettingsCategory.Toolbar,
            "Settings did not reopen on the last selected category.");
        reopened.Close();
        Console.WriteLine("PASS Settings remembers the last selected category");

        // One Save commits every category; inputs are never mutated before Save.
        var directory = Path.Combine(Path.GetTempPath(), "NmtUnifiedSettings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var puttyPath = Path.Combine(directory, "putty.exe");
            File.WriteAllBytes(puttyPath, []);
            var sourceSettings = new WorkspaceSettings { PuttyPath = puttyPath, Theme = "Light", ConfirmBeforeClosingSessions = true };
            var sourcePreferences = new ShellPreferences
            {
                ConfirmQuitWithOpenSessions = true,
                ShowTabCloseButtons = true,
                ToolbarCommandIds = [ShellCommandIds.ToolsSettings],
            };
            var cancelled = CreateSettings(sourceSettings, sourcePreferences, SettingsCategory.Appearance);
            Named<CheckBox>(cancelled, "ShowTabCloseButtonsCheckBox").IsChecked = false;
            Named<CheckBox>(cancelled, "ConfirmCloseCheck").IsChecked = false;
            cancelled.Close();
            Check(sourceSettings.ConfirmBeforeClosingSessions && sourcePreferences.ShowTabCloseButtons,
                "Cancelling Settings changed the source settings.");

            var settings = CreateSettings(sourceSettings, sourcePreferences, SettingsCategory.General);
            var themes = Named<ListBox>(settings, "ThemeListBox");
            themes.SelectedItem = themes.Items.OfType<ListBoxItem>().Single(item => (string)item.Tag == "Dark");
            Named<CheckBox>(settings, "ConfirmCloseCheck").IsChecked = false;
            Named<CheckBox>(settings, "ConfirmQuitCheckBox").IsChecked = false;
            Named<CheckBox>(settings, "ShowTabCloseButtonsCheckBox").IsChecked = false;
            var hotkeys = Named<HotkeysEditor>(settings, "HotkeysEditorControl");
            hotkeys.Rows.Single(row => row.Action == HotkeyAction.NextSession).Gesture = "Ctrl+Alt+F11";
            AutomationButton(settings, "ToolbarActionsRestoreDefaultsButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            AcceptModal(settings, () => AutomationButton(settings, "SettingsSaveButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
            Check(settings.Settings.Theme == "Dark" && !settings.Settings.ConfirmBeforeClosingSessions &&
                !settings.ShellPreferences.ConfirmQuitWithOpenSessions && !settings.ShellPreferences.ShowTabCloseButtons &&
                settings.Settings.Hotkeys[HotkeyAction.NextSession].Contains("F11", StringComparison.Ordinal) &&
                settings.ShellPreferences.ToolbarCommandIds.SequenceEqual(ToolbarCommandDefaults.Create()) &&
                settings.Settings.ShowServerTree == settings.ShellPreferences.ShowSidebar,
                "One Save did not commit every Settings category.");
            Check(sourceSettings.Theme == "Light" && sourceSettings.ConfirmBeforeClosingSessions &&
                sourcePreferences.ConfirmQuitWithOpenSessions && sourcePreferences.ToolbarCommandIds.Count == 1,
                "Saving Settings mutated the caller's settings before the workspace transaction.");
        }
        finally
        {
            Directory.Delete(directory, true);
        }
        Console.WriteLine("PASS one Settings Save commits every category without mutating the source");

        // Each existing entry point opens the unified window on its category.
        var document = new WorkspaceDocument { ShellPreferences = new ShellPreferences { ConfirmQuitWithOpenSessions = false } };
        var main = new MainWindow(new MemoryStore(), document, false);
        main.Show();
        try
        {
            foreach (var (handler, expected) in new[]
            {
                ("ShellSettings_Click", SettingsCategory.Appearance),
                ("Hotkeys_Click", SettingsCategory.Hotkeys),
                ("ToolbarActions_Click", SettingsCategory.Toolbar),
                ("Settings_Click", SettingsCategory.Toolbar),
            })
            {
                SettingsCategory? opened = null;
                main.Dispatcher.BeginInvoke(() =>
                {
                    var open = Application.Current.Windows.OfType<SettingsWindow>().SingleOrDefault();
                    opened = open?.SelectedCategory;
                    open?.Close();
                }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                typeof(MainWindow).GetMethod(handler, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .Invoke(main, [main, new RoutedEventArgs()]);
                Check(opened == expected, $"{handler} opened Settings on {opened?.ToString() ?? "nothing"} instead of {expected}.");
            }
        }
        finally
        {
            main.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            main.Close();
            main.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }
        Console.WriteLine("PASS Appearance, Hotkeys, Toolbar and Settings entry points open the unified window on their category");
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var descendant in Descendants(child))
                yield return descendant;
    }

    private static FrameworkElement? FindAncestorPage(SettingsWindow window, DependencyObject element)
    {
        var pages = Enum.GetValues<SettingsCategory>().Select(window.GetCategoryPage).ToArray();
        for (var current = element; current is not null; current = LogicalTreeHelper.GetParent(current))
            if (current is FrameworkElement page && pages.Contains(page)) return page;
        return null;
    }

    private static void AcceptModal(Window window, Action accept)
    {
        Exception? failure = null;
        window.Loaded += (_, _) =>
        {
            try { accept(); }
            catch (Exception exception) { failure = exception; window.Close(); }
        };
        var result = window.ShowDialog();
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        Check(result == true, "The private-desktop dialog did not accept its valid input.");
    }

    private static Button AutomationButton(DependencyObject root, string id)
    {
        if (root is Button button && System.Windows.Automation.AutomationProperties.GetAutomationId(button) == id) return button;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            try { return AutomationButton(child, id); }
            catch (KeyNotFoundException) { }
        }
        throw new KeyNotFoundException(id);
    }

    private static T Named<T>(FrameworkElement view, string name) where T : class => view.FindName(name) as T ?? throw new InvalidOperationException($"Missing {name}.");
    private static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private sealed class MemoryStore : IWorkspaceStore
    {
        public string FilePath => "memory";
        public Task<WorkspaceDocument> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(new WorkspaceDocument());
        public Task SaveAsync(WorkspaceDocument document, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateDesktop(string name, string? device, IntPtr deviceMode, uint flags, uint access, IntPtr security);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenDesktop(string name, uint flags, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint access);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetThreadDesktop(IntPtr desktop);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseDesktop(IntPtr desktop);
}
