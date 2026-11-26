using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NmTputty.App.Services;
using NmTputty.Core.Automation;
using NmTputty.Core.Models;
using NmTputty.Core.Security;
using NmTputty.Core.Sources;
using NmTputty.Core.Services;

namespace NmTputty.App.Views;

public partial class ProfileEditorWindow : Window
{
    private readonly TerminalScriptCompiler _scriptCompiler;
    private readonly TerminalBackendAdapterCatalog _terminalBackends;
    private readonly CancellationTokenSource _loadCancellation = new();
    private IReadOnlyList<ConnectionSourceItem> _savedSessions = [];
    private bool _updatingSessionChoices;
    private ConnectionProtocol? _appliedProtocol;
    private readonly FrameworkElement[] _sectionPanels;
    private readonly Dictionary<char, (ProfileEditorSection Section, Control Owner)> _sectionAccessKeys = [];

    public ProfileEditorWindow(
        ConnectionProfile source,
        IReadOnlyCollection<ConnectionFolder> folders,
        TerminalScriptCompiler scriptCompiler,
        TerminalBackendAdapterCatalog terminalBackends,
        Func<CancellationToken, Task<IReadOnlyList<ConnectionSourceItem>>>? readSavedSessions = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(folders);
        _scriptCompiler = scriptCompiler ??
            throw new ArgumentNullException(nameof(scriptCompiler));
        _terminalBackends = terminalBackends ??
            throw new ArgumentNullException(nameof(terminalBackends));
        InitializeComponent();
        _sectionPanels = [ConnectionPanel, AuthenticationPanel, AutomationPanel, AdvancedPanel];
        BackendLabel.Target = BackendPicker.BackendComboBox;
        IndexSectionAccessKeys();
        PuttySessionText.AddHandler(TextBox.TextChangedEvent, new TextChangedEventHandler(Field_Changed));
        Profile = source.Copy();
        ProtocolCombo.ItemsSource = ConnectionProtocolOption.All;
        FolderCombo.ItemsSource = new[] { new FolderOption(null, "(No folder)") }
            .Concat(
                folders
                    .OrderBy(folder => folder.Name, StringComparer.CurrentCultureIgnoreCase)
                    .Select(folder => new FolderOption(folder.Id, folder.Name)))
            .ToArray();

        NameText.Text = Profile.Name;
        BackendPicker.SetCatalog(_terminalBackends.Descriptors);
        BackendPicker.BackendId = Profile.TerminalBackendId;
        PuttySessionText.Text = Profile.PuttySessionName;
        HostText.Text = Profile.Host;
        ProtocolCombo.SelectedItem = ConnectionProtocolOption.For(
            Profile.Protocol);
        PortText.Text = Profile.Port?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        ApplyProtocolLayout();
        UsernameText.Text = Profile.Username;
        ArgumentsText.Text = Profile.ExtraArguments;
        StartupScriptText.Text = Profile.StartupScript;
        StartupScriptDelayText.Text = Profile.StartupScriptDelaySeconds.ToString(CultureInfo.CurrentCulture);
        AutoLoginCheck.IsChecked = Profile.AutoLoginEnabled;
        AutoLoginDelayText.Text = Profile.AutoLoginDelaySeconds.ToString(
            CultureInfo.CurrentCulture);
        UpdateAutoLoginControls();
        AutoReconnectCheck.IsChecked = Profile.AutoReconnect;
        IncludeInBatchCheck.IsChecked = Profile.IncludeInBatch;
        FolderCombo.SelectedItem = ((IEnumerable<FolderOption>)FolderCombo.ItemsSource)
            .First(option => option.Id == Profile.FolderId);
        UpdatePreview();
        CredentialPasswordBox.MaxLength = CredentialVaultLimits.MaximumSecretCharacters;
        Closed += (_, _) =>
        {
            _loadCancellation.Cancel();
            CredentialPasswordBox.Clear();
        };
        if (readSavedSessions is not null)
        {
            Loaded += async (_, _) =>
            {
                try
                {
                    _savedSessions = await readSavedSessions(_loadCancellation.Token);
                    RefreshSavedSessionChoices();
                }
                catch (OperationCanceledException) { }
                catch (Exception)
                {
                    SavedSessionSummary.Text = "Saved configurations could not be listed. You can still type a name.";
                }
            };
        }
    }

    public ConnectionProfile Profile { get; }
    public ProfileCredentialChange CredentialChange { get; private set; }
    public CredentialLease? Credential { get; private set; }

    /// <summary>The section whose fields are currently shown.</summary>
    internal ProfileEditorSection SelectedSection
    {
        get => SectionList.SelectedIndex < 0
            ? ProfileEditorSection.Connection
            : (ProfileEditorSection)SectionList.SelectedIndex;
        set => SectionList.SelectedIndex = (int)value;
    }

    /// <summary>Returns the section that hosts a field of this editor.</summary>
    internal ProfileEditorSection SectionOf(DependencyObject field)
    {
        for (DependencyObject? current = field; current is not null;
             current = LogicalTreeHelper.GetParent(current) ??
                 (current is System.Windows.Media.Visual
                     ? System.Windows.Media.VisualTreeHelper.GetParent(current)
                     : null))
        {
            var index = Array.IndexOf(_sectionPanels, current);
            if (index >= 0)
            {
                return (ProfileEditorSection)index;
            }
        }

        throw new ArgumentException("The field is not part of a profile section.", nameof(field));
    }

    /// <summary>
    /// Shows the section containing a field and moves keyboard focus to it.
    /// </summary>
    internal void RevealField(Control field)
    {
        SelectedSection = SectionOf(field);
        UpdateLayout();
        field.Focus();
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(NameText.Text))
        {
            ShowValidation("Enter a display name.", NameText);
            return;
        }

        if (string.IsNullOrWhiteSpace(HostText.Text) &&
            string.IsNullOrWhiteSpace(PuttySessionText.Text))
        {
            ShowValidation(ProfileProtocolLayout.For(SelectedProtocol).MissingEndpointMessage, HostText);
            return;
        }

        // A hidden port (Serial) is kept when valid but never blocks saving.
        int? port = null;
        if (!ConnectionProtocolTraits.UsesNetworkPort(SelectedProtocol))
        {
            port = TryParsePort(PortText.Text);
        }
        else if (!string.IsNullOrWhiteSpace(PortText.Text))
        {
            if (!int.TryParse(PortText.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ||
                value is < 1 or > 65535)
            {
                ShowValidation("Port must be between 1 and 65535.", PortText);
                return;
            }

            port = value;
        }

        if (!double.TryParse(
                AutoLoginDelayText.Text,
                NumberStyles.Float,
                CultureInfo.CurrentCulture,
                out var autoLoginDelaySeconds) ||
            !double.IsFinite(autoLoginDelaySeconds) ||
            autoLoginDelaySeconds < 0 ||
            autoLoginDelaySeconds >
                ConnectionProfile.MaximumAutoLoginDelaySeconds)
        {
            ShowValidation(
                $"Login delay must be between 0 and " +
                $"{ConnectionProfile.MaximumAutoLoginDelaySeconds} seconds.",
                AutoLoginDelayText);
            return;
        }

        if (!double.TryParse(StartupScriptDelayText.Text, NumberStyles.Float,
                CultureInfo.CurrentCulture, out var scriptDelay) ||
            !double.IsFinite(scriptDelay) || scriptDelay is < 0 or > 300)
        {
            ShowValidation("Startup script delay must be between 0 and 300 seconds.", StartupScriptDelayText);
            return;
        }

        Profile.StartupScriptDelaySeconds = scriptDelay;
        Profile.Name = NameText.Text.Trim();
        Profile.TerminalBackendId = BackendPicker.BackendId;
        Profile.FolderId = (FolderCombo.SelectedItem as FolderOption)?.Id;
        Profile.PuttySessionName = PuttySessionText.Text.Trim();
        Profile.Host = HostText.Text.Trim();
        Profile.Protocol = SelectedProtocol;
        Profile.Port = port;
        Profile.Username = UsernameText.Text.Trim();
        Profile.ExtraArguments = ArgumentsText.Text.Trim();
        Profile.StartupScript = StartupScriptText.Text;
        Profile.AutoLoginEnabled = AutoLoginCheck.IsChecked == true;
        Profile.AutoLoginDelaySeconds = autoLoginDelaySeconds;
        Profile.AutoReconnect = AutoReconnectCheck.IsChecked == true;
        Profile.IncludeInBatch = IncludeInBatchCheck.IsChecked == true;

        if (_terminalBackends.TryGet(
                Profile.TerminalBackendId,
                out var registration) &&
            registration.Descriptor.Supports(
                NmTputty.Core.Terminal.TerminalBackendCapability.Launch))
        {
            try
            {
                registration.BuildLaunchPreview(Profile);
            }
            catch (Exception exception)
            {
                ShowValidation(exception.Message, ArgumentsText);
                return;
            }
        }

        try
        {
            _scriptCompiler.Compile(Profile.StartupScript);
        }
        catch (Exception exception)
            when (exception is ArgumentException or FormatException)
        {
            ShowValidation(exception.Message, StartupScriptText);
            return;
        }

        CredentialChange = CredentialChangeCombo.SelectedItem is ComboBoxItem { Tag: string change }
            ? Enum.Parse<ProfileCredentialChange>(change) : ProfileCredentialChange.Retain;
        if (CredentialChange == ProfileCredentialChange.Replace)
        {
            using var secure = CredentialPasswordBox.SecurePassword;
            if (secure.Length == 0)
            {
                ShowValidation("Enter the replacement password or token.", CredentialPasswordBox);
                return;
            }

            Credential = SecurePasswordLeaseFactory.Create(secure);
            CredentialPasswordBox.Clear();
        }

        DialogResult = true;
    }

    private void Field_Changed(object sender, EventArgs e)
    {
        if (sender == BackendPicker && IsInitialized)
        {
            RefreshSavedSessionChoices();
        }

        UpdatePreview();
    }

    private void CredentialChange_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (CredentialPasswordBox is not null)
        {
            CredentialPasswordBox.IsEnabled = CredentialChangeCombo.SelectedIndex == 1;
            if (!CredentialPasswordBox.IsEnabled)
            {
                CredentialPasswordBox.Clear();
            }
        }
    }

    private void RefreshSavedSessionChoices()
    {
        if (_updatingSessionChoices) return;
        _updatingSessionChoices = true;
        try
        {
            var text = PuttySessionText.Text;
            var backendId = BackendPicker.BackendId ?? _terminalBackends.Descriptors.Default.Id;
            PuttySessionText.ItemsSource = _savedSessions.Where(item =>
                (item.TerminalBackendId ?? _terminalBackends.Descriptors.Default.Id)
                    .Equals(backendId, StringComparison.OrdinalIgnoreCase)).ToArray();
            PuttySessionText.Text = text;
        }
        finally
        {
            _updatingSessionChoices = false;
        }
    }

    private void SavedSession_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingSessionChoices || PuttySessionText.SelectedItem is not ConnectionSourceItem item) return;
        if (item.SavedSessionName.Equals("Default Settings", StringComparison.OrdinalIgnoreCase))
        {
            SavedSessionSummary.Text = "Uses this profile's endpoint and the saved configuration's other settings.";
        }
        else
        {
            SavedSessionSummary.Text = $"{item.Host} · {ConnectionProtocolOption.For(item.Protocol).DisplayName}" +
                (item.Port is int port ? $" · port {port}" : string.Empty);
            ProtocolCombo.SelectedItem = ConnectionProtocolOption.For(item.Protocol);
            HostText.Text = string.Empty;
            PortText.Text = string.Empty;
        }
        UpdatePreview();
    }

    private void AutoLoginCheck_Changed(object sender, RoutedEventArgs e)
    {
        UpdateAutoLoginControls();
    }

    private void UpdateAutoLoginControls()
    {
        if (AutoLoginDelayText is not null)
        {
            AutoLoginDelayText.IsEnabled = AutoLoginCheck.IsChecked == true;
        }
    }

    private void UpdatePreview()
    {
        if (!IsInitialized ||
            ProtocolCombo.SelectedItem is not ConnectionProtocolOption protocol)
        {
            return;
        }

        var preview = new ConnectionProfile
        {
            Name = NameText.Text,
            PuttySessionName = PuttySessionText.Text,
            Host = HostText.Text,
            Protocol = protocol.Value,
            Port = TryParsePort(PortText.Text),
            Username = UsernameText.Text,
            ExtraArguments = ArgumentsText.Text
        };
        if (!_terminalBackends.TryGet(
                BackendPicker.BackendId,
                out var registration))
        {
            PreviewText.Text =
                $"Unavailable terminal backend: {BackendPicker.BackendId}";
            return;
        }

        try
        {
            if (!registration.Descriptor.Supports(
                    NmTputty.Core.Terminal.TerminalBackendCapability.Launch))
            {
                PreviewText.Text =
                    $"Terminal backend cannot launch sessions: " +
                    $"{registration.Descriptor.DisplayName}";
                return;
            }

            var arguments = registration.BuildLaunchPreview(preview);
            PreviewText.Text = string.IsNullOrWhiteSpace(arguments)
                ? registration.SuggestedExecutableFileName
                : registration.SuggestedExecutableFileName + " " + arguments;
        }
        catch (Exception exception)
        {
            PreviewText.Text = exception.Message;
        }
    }

    private ConnectionProtocol SelectedProtocol =>
        ProtocolCombo.SelectedItem is ConnectionProtocolOption option
            ? option.Value
            : ConnectionProtocol.Ssh;

    private static int? TryParsePort(string text) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) &&
            value is >= 1 and <= 65535
            ? value
            : null;

    private void ProtocolCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        ApplyProtocolLayout();
        UpdatePreview();
    }

    /// <summary>
    /// Shows only the endpoint fields PuTTY honours for the selected protocol
    /// and follows the protocol's default port while the port is untouched.
    /// </summary>
    private void ApplyProtocolLayout()
    {
        if (_sectionPanels is null || ProtocolCombo.SelectedItem is not ConnectionProtocolOption option)
        {
            return;
        }

        var protocol = option.Value;
        if (_appliedProtocol is { } previous && previous != protocol)
        {
            PortText.Text = ProfileProtocolLayout.NextPortText(previous, protocol, PortText.Text);
        }

        _appliedProtocol = protocol;
        var layout = ProfileProtocolLayout.For(protocol);
        HostLabel.Content = layout.HostLabel;
        HostText.ToolTip = layout.HostToolTip;
        ProtocolLabel.Content = layout.ProtocolLabel;
        SerialHint.Visibility = ToVisibility(layout.ShowsSerialHint);
        PortText.Visibility = ToVisibility(layout.ShowsPort);
        Grid.SetColumnSpan(ProtocolCombo, layout.ShowsPort ? 1 : 3);
        UsernameLabel.Visibility = ToVisibility(layout.ShowsUsername);
        UsernameText.Visibility = ToVisibility(layout.ShowsUsername);
        IndexSectionAccessKeys();
    }

    private static Visibility ToVisibility(bool visible) =>
        visible ? Visibility.Visible : Visibility.Collapsed;

    private void ShowValidation(string message, Control control)
    {
        SelectedSection = SectionOf(control);
        UpdateLayout();
        AppMessageBox.Show(this, message, "Server properties", MessageBoxButton.OK, MessageBoxImage.Information);
        RevealField(control);
    }

    private void SectionList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_sectionPanels is null)
        {
            return;
        }

        if (SectionList.SelectedIndex < 0)
        {
            SectionList.SelectedIndex = e.RemovedItems.Count > 0
                ? SectionList.Items.IndexOf(e.RemovedItems[0])
                : 0;
            return;
        }

        for (var index = 0; index < _sectionPanels.Length; index++)
        {
            _sectionPanels[index].Visibility = index == SectionList.SelectedIndex
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (HandleSectionKey(e.Key, e.SystemKey, Keyboard.Modifiers))
        {
            e.Handled = true;
        }
    }

    /// <summary>
    /// Handles Ctrl+Tab, Ctrl+Shift+Tab, Ctrl+PageDown and Ctrl+PageUp
    /// section switching, and Alt access keys owned by hidden sections.
    /// </summary>
    internal bool HandleSectionKey(Key key, Key systemKey, ModifierKeys modifiers)
    {
        var step = (key, modifiers) switch
        {
            (Key.Tab, ModifierKeys.Control) => 1,
            (Key.Tab, ModifierKeys.Control | ModifierKeys.Shift) => -1,
            (Key.PageDown, ModifierKeys.Control) => 1,
            (Key.PageUp, ModifierKeys.Control) => -1,
            _ => 0,
        };
        if (step != 0)
        {
            var count = _sectionPanels.Length;
            SelectedSection = (ProfileEditorSection)(((int)SelectedSection + step + count) % count);
            UpdateLayout();
            FocusFirstField(_sectionPanels[(int)SelectedSection]);
            return true;
        }

        // Access keys only reach visible elements, so an Alt+key owned by a
        // field in another section first reveals that section.
        if (key != Key.System ||
            modifiers != ModifierKeys.Alt ||
            systemKey is < Key.A or > Key.Z ||
            !_sectionAccessKeys.TryGetValue(
                (char)('a' + (systemKey - Key.A)),
                out var target) ||
            target.Section == SelectedSection)
        {
            return false;
        }

        SelectedSection = target.Section;
        UpdateLayout();
        switch (target.Owner)
        {
            case Label { Target: Control labelled }:
                labelled.Focus();
                break;
            case CheckBox check when check.IsEnabled:
                check.Focus();
                check.IsChecked = check.IsChecked != true;
                break;
        }

        return true;
    }

    private void IndexSectionAccessKeys()
    {
        _sectionAccessKeys.Clear();
        for (var index = 0; index < _sectionPanels.Length; index++)
        {
            foreach (var owner in LogicalDescendants(_sectionPanels[index]).OfType<Control>())
            {
                if (owner is Label or CheckBox &&
                    owner.Visibility == Visibility.Visible &&
                    owner is ContentControl { Content: string text } &&
                    TryGetAccessKey(text, out var key))
                {
                    // Add rejects duplicates: every access key must be unique across
                    // sections so a hidden field can be revealed unambiguously.
                    _sectionAccessKeys.Add(key, ((ProfileEditorSection)index, owner));
                }
            }
        }
    }

    private static void FocusFirstField(DependencyObject panel)
    {
        LogicalDescendants(panel)
            .OfType<Control>()
            .FirstOrDefault(control =>
                control.Focusable && control.IsEnabled && control.IsVisible)
            ?.Focus();
    }

    private static IEnumerable<DependencyObject> LogicalDescendants(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            yield return child;
            foreach (var descendant in LogicalDescendants(child))
            {
                yield return descendant;
            }
        }
    }

    /// <summary>
    /// Reads the WPF access key marked by a single underscore in a caption.
    /// </summary>
    internal static bool TryGetAccessKey(string caption, out char key)
    {
        for (var index = 0; index < caption.Length - 1; index++)
        {
            if (caption[index] != '_')
            {
                continue;
            }

            if (caption[index + 1] == '_')
            {
                index++;
                continue;
            }

            key = char.ToLowerInvariant(caption[index + 1]);
            return true;
        }

        key = default;
        return false;
    }

    private sealed record FolderOption(Guid? Id, string Name)
    {
        public override string ToString() => Name;
    }
}

/// <summary>The sections of the server properties editor, in display order.</summary>
internal enum ProfileEditorSection
{
    Connection,
    Authentication,
    Automation,
    Advanced,
}
