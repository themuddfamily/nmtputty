using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using NmTputty.App.Services;
using NmTputty.App.Views;
using NmTputty.Core.Automation;
using NmTputty.Core.Models;

/// <summary>
/// Server-properties editor checks. They run inside the private-desktop view
/// worker, after application resources have been loaded.
/// </summary>
internal static class ProfileEditorViewScenarios
{
    private static readonly string[] PreservedAutomationIds =
    [
        "ProfileNameTextBox",
        "ProfileFolderComboBox",
        "ProfilePuttySessionTextBox",
        "ProfileBackendPicker",
        "ProfileHostTextBox",
        "ProfileProtocolComboBox",
        "ProfilePortTextBox",
        "ProfileUsernameTextBox",
        "ProfileArgumentsTextBox",
        "ProfileCommandPreviewTextBox",
        "ProfileStartupScriptTextBox",
        "ProfileStartupScriptDelayTextBox",
        "ProfileAutoLoginCheckBox",
        "ProfileAutoLoginDelayTextBox",
        "ProfileAutoReconnectCheckBox",
        "ProfileIncludeInBatchCheckBox",
        "ProfileCancelButton",
        "ProfileSaveButton",
    ];

    public static void RunAll()
    {
        CheckSections();
        Console.WriteLine("PASS profile editor groups fields into Connection, Authentication, Automation and Advanced sections");
        CheckKeyboardAndValidation();
        Console.WriteLine("PASS profile editor switches sections by keyboard and reveals hidden validation errors");
        CheckProtocolForm();
        Console.WriteLine("PASS profile editor shows only the endpoint fields the selected protocol uses");
        CheckSerialSave();
        Console.WriteLine("PASS profile editor saves serial lines without validating the hidden port");
    }

    private static void CheckProtocolForm()
    {
        Check(ProfileProtocolLayout.NextPortText(ConnectionProtocol.Ssh, ConnectionProtocol.Telnet, "22") == "23" &&
            ProfileProtocolLayout.NextPortText(ConnectionProtocol.Ssh, ConnectionProtocol.Rlogin, " ") == "513" &&
            ProfileProtocolLayout.NextPortText(ConnectionProtocol.Telnet, ConnectionProtocol.Raw, "23") == "" &&
            ProfileProtocolLayout.NextPortText(ConnectionProtocol.Raw, ConnectionProtocol.Ssh, "") == "22" &&
            ProfileProtocolLayout.NextPortText(ConnectionProtocol.Ssh, ConnectionProtocol.Telnet, "2222") == "2222",
            "Default ports did not follow an untouched port, or replaced a chosen one.");

        var editor = CreateEditor(new ConnectionProfile
        {
            Name = "Protocols",
            Host = "protocols.example.test",
            Protocol = ConnectionProtocol.Ssh,
            Port = 22,
            Username = "operator",
        });
        try
        {
            var protocol = Named<ComboBox>(editor, "ProtocolCombo");
            var port = Named<TextBox>(editor, "PortText");
            var username = Named<TextBox>(editor, "UsernameText");
            var usernameLabel = Named<Label>(editor, "UsernameLabel");
            var hostLabel = Named<Label>(editor, "HostLabel");
            var serialHint = Named<TextBlock>(editor, "SerialHint");
            var preview = Named<TextBox>(editor, "PreviewText");
            void Select(ConnectionProtocol value) => protocol.SelectedItem = ConnectionProtocolOption.For(value);

            Check((string)hostLabel.Content == "_Host" && port.Visibility == Visibility.Visible &&
                username.Visibility == Visibility.Visible && serialHint.Visibility == Visibility.Collapsed,
                "SSH did not show host, port and username.");
            Select(ConnectionProtocol.Telnet);
            Check(port.Text == "23" && preview.Text.Contains("-telnet protocols.example.test -P 23 -l operator", StringComparison.Ordinal),
                "Telnet did not adopt its default port in the form and preview.");
            Select(ConnectionProtocol.Rlogin);
            Check(port.Text == "513" && username.Visibility == Visibility.Visible, "Rlogin did not adopt its default port.");
            Select(ConnectionProtocol.Raw);
            Check(port.Text == "" && port.Visibility == Visibility.Visible &&
                username.Visibility == Visibility.Collapsed && usernameLabel.Visibility == Visibility.Collapsed &&
                !preview.Text.Contains("-l", StringComparison.Ordinal),
                "Raw did not hide the username PuTTY ignores.");
            port.Text = "9000";
            Select(ConnectionProtocol.Serial);
            Check((string)hostLabel.Content == "S_erial line" && (string)Named<Label>(editor, "ProtocolLabel").Content == "P_rotocol" &&
                port.Visibility == Visibility.Collapsed && username.Visibility == Visibility.Collapsed &&
                serialHint.Visibility == Visibility.Visible && Grid.GetColumnSpan(protocol) == 3 &&
                AutomationProperties.GetName(Named<TextBox>(editor, "HostText")) == "Host or serial line",
                "Serial did not relabel the endpoint and collapse network-only fields.");
            Named<TextBox>(editor, "HostText").Text = "COM1";
            Check(preview.Text.EndsWith("-serial COM1", StringComparison.Ordinal), "The preview did not follow the serial line.");
            Select(ConnectionProtocol.Ssh);
            Check(port.Text == "9000" && username.Visibility == Visibility.Visible && username.Text == "operator" &&
                (string)hostLabel.Content == "_Host",
                "Returning to SSH lost the chosen port or the hidden username.");
        }
        finally
        {
            editor.Close();
        }
    }

    private static void CheckSerialSave()
    {
        var editor = CreateEditor(new ConnectionProfile
        {
            Name = "Console",
            Host = "router.example.test",
            Protocol = ConnectionProtocol.Ssh,
            Port = 22,
            Username = "admin",
        });
        Exception? failure = null;
        editor.Loaded += (_, _) =>
        {
            try
            {
                Named<ComboBox>(editor, "ProtocolCombo").SelectedItem = ConnectionProtocolOption.For(ConnectionProtocol.Serial);
                Named<TextBox>(editor, "HostText").Text = "COM3";
                Named<TextBox>(editor, "PortText").Text = "not-a-port";
                Named<Button>(editor, "SaveButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            catch (Exception exception)
            {
                failure = exception;
                editor.Close();
            }
        };
        var result = editor.ShowDialog();
        if (failure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }

        Check(result == true && editor.Profile.Protocol == ConnectionProtocol.Serial && editor.Profile.Host == "COM3" &&
            editor.Profile.Port is null && editor.Profile.Username == "admin",
            "Saving a serial profile was blocked by, or kept, the hidden port, or dropped the hidden username.");
    }

    private static ProfileEditorWindow CreateEditor(ConnectionProfile? source = null) =>
        new(source ?? new ConnectionProfile { Name = "Sectioned", Host = "sections.example.test" },
            [], new TerminalScriptCompiler(), BuiltInTerminalBackends.Adapters);

    private static void CheckSections()
    {
        var editor = CreateEditor();
        try
        {
            Check(editor.SelectedSection == ProfileEditorSection.Connection, "The editor did not open on the Connection section.");
            Check(Named<FrameworkElement>(editor, "ConnectionPanel").Visibility == Visibility.Visible &&
                new[] { "AuthenticationPanel", "AutomationPanel", "AdvancedPanel" }
                    .All(name => Named<FrameworkElement>(editor, name).Visibility == Visibility.Collapsed),
                "Only the selected section should be shown.");
            foreach (var id in PreservedAutomationIds)
            {
                Check(FindByAutomationId(editor, id) is not null, $"The editor lost automation ID {id}.");
            }

            var expected = new (string Field, ProfileEditorSection Section)[]
            {
                ("NameText", ProfileEditorSection.Connection),
                ("FolderCombo", ProfileEditorSection.Connection),
                ("HostText", ProfileEditorSection.Connection),
                ("ProtocolCombo", ProfileEditorSection.Connection),
                ("PortText", ProfileEditorSection.Connection),
                ("UsernameText", ProfileEditorSection.Connection),
                ("CredentialChangeCombo", ProfileEditorSection.Authentication),
                ("CredentialPasswordBox", ProfileEditorSection.Authentication),
                ("AutoLoginCheck", ProfileEditorSection.Authentication),
                ("AutoLoginDelayText", ProfileEditorSection.Authentication),
                ("StartupScriptText", ProfileEditorSection.Automation),
                ("StartupScriptDelayText", ProfileEditorSection.Automation),
                ("BackendPicker", ProfileEditorSection.Advanced),
                ("PuttySessionText", ProfileEditorSection.Advanced),
                ("ArgumentsText", ProfileEditorSection.Advanced),
                ("PreviewText", ProfileEditorSection.Advanced),
                ("AutoReconnectCheck", ProfileEditorSection.Advanced),
                ("IncludeInBatchCheck", ProfileEditorSection.Advanced),
            };
            foreach (var (field, section) in expected)
            {
                Check(editor.SectionOf(Named<DependencyObject>(editor, field)) == section,
                    $"{field} was not placed in the {section} section.");
            }

            editor.SelectedSection = ProfileEditorSection.Automation;
            Check(Named<FrameworkElement>(editor, "AutomationPanel").Visibility == Visibility.Visible &&
                Named<FrameworkElement>(editor, "ConnectionPanel").Visibility == Visibility.Collapsed,
                "Selecting a section did not swap the visible fields.");
            Check(ProfileEditorWindow.TryGetAccessKey("Re_connect", out var key) && key == 'c' &&
                ProfileEditorWindow.TryGetAccessKey("A__b_C", out key) && key == 'c' &&
                !ProfileEditorWindow.TryGetAccessKey("No key", out _),
                "Access-key captions were parsed incorrectly.");
        }
        finally
        {
            editor.Close();
        }
    }

    private static void CheckKeyboardAndValidation()
    {
        var editor = CreateEditor();
        Exception? failure = null;
        editor.Loaded += (_, _) =>
        {
            try
            {
                Check(editor.HandleSectionKey(Key.Tab, Key.None, ModifierKeys.Control) &&
                    editor.SelectedSection == ProfileEditorSection.Authentication &&
                    Named<ComboBox>(editor, "CredentialChangeCombo").IsKeyboardFocusWithin,
                    "Ctrl+Tab did not move to the next section and focus its first field.");
                Check(editor.HandleSectionKey(Key.Tab, Key.None, ModifierKeys.Control | ModifierKeys.Shift) &&
                    editor.HandleSectionKey(Key.Tab, Key.None, ModifierKeys.Control | ModifierKeys.Shift) &&
                    editor.SelectedSection == ProfileEditorSection.Advanced,
                    "Ctrl+Shift+Tab did not wrap to the previous section.");
                Check(editor.HandleSectionKey(Key.PageDown, Key.None, ModifierKeys.Control) &&
                    editor.SelectedSection == ProfileEditorSection.Connection,
                    "Ctrl+PageDown did not wrap to the first section.");
                Check(editor.HandleSectionKey(Key.System, Key.S, ModifierKeys.Alt) &&
                    editor.SelectedSection == ProfileEditorSection.Automation &&
                    Named<TextBox>(editor, "StartupScriptText").IsKeyboardFocused,
                    "Alt+S did not reveal and focus the startup script.");
                var reconnect = Named<CheckBox>(editor, "AutoReconnectCheck");
                var wasChecked = reconnect.IsChecked == true;
                Check(editor.HandleSectionKey(Key.System, Key.N, ModifierKeys.Alt) &&
                    editor.SelectedSection == ProfileEditorSection.Advanced &&
                    reconnect.IsKeyboardFocused && reconnect.IsChecked == !wasChecked,
                    "Alt+N did not reveal and toggle the reconnect option.");
                Check(!editor.HandleSectionKey(Key.System, Key.X, ModifierKeys.Alt),
                    "An access key in the visible section must use normal WPF handling.");

                // A validation error in a hidden section switches to it and
                // focuses the field once the message is dismissed.
                editor.SelectedSection = ProfileEditorSection.Advanced;
                Named<TextBox>(editor, "NameText").Text = " ";
                DismissNextMessage(editor);
                Named<Button>(editor, "SaveButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(editor.SelectedSection == ProfileEditorSection.Connection &&
                    Named<TextBox>(editor, "NameText").IsKeyboardFocused,
                    "A Connection validation error did not reveal and focus the display name.");

                Named<TextBox>(editor, "NameText").Text = "Sectioned";
                Named<CheckBox>(editor, "AutoLoginCheck").IsChecked = true;
                Named<TextBox>(editor, "AutoLoginDelayText").Text = "-1";
                DismissNextMessage(editor);
                Named<Button>(editor, "SaveButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(editor.SelectedSection == ProfileEditorSection.Authentication &&
                    Named<TextBox>(editor, "AutoLoginDelayText").IsKeyboardFocused,
                    "An Authentication validation error did not reveal its section.");
            }
            catch (Exception exception)
            {
                failure = exception;
            }
            finally
            {
                editor.Close();
            }
        };
        editor.ShowDialog();
        if (failure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    private static void DismissNextMessage(Window owner)
    {
        owner.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            foreach (var window in Application.Current.Windows.OfType<Window>())
            {
                if (window is ThemedMessageBoxWindow && window.Owner == owner)
                {
                    window.Close();
                }
            }
        });
    }

    private static FrameworkElement? FindByAutomationId(DependencyObject root, string id)
    {
        if (root is FrameworkElement element && AutomationProperties.GetAutomationId(element) == id)
        {
            return element;
        }

        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (FindByAutomationId(child, id) is { } found)
            {
                return found;
            }
        }

        return root is UserControl { Content: DependencyObject content } ? FindByAutomationId(content, id) : null;
    }

    private static T Named<T>(FrameworkElement view, string name) where T : class =>
        view.FindName(name) as T ?? throw new InvalidOperationException($"Missing {name}.");

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
