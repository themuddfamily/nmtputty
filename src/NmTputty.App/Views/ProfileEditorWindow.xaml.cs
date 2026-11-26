using System.Globalization;
using System.Windows;
using System.Windows.Controls;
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
            ShowValidation("Enter a host or a saved PuTTY session.", HostText);
            return;
        }

        int? port = null;
        if (!string.IsNullOrWhiteSpace(PortText.Text))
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
        Profile.Protocol = ProtocolCombo.SelectedItem is
                ConnectionProtocolOption protocol
            ? protocol.Value
            : ConnectionProtocol.Ssh;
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
            HostText.Text = string.Empty;
            PortText.Text = string.Empty;
            ProtocolCombo.SelectedItem = ConnectionProtocolOption.For(item.Protocol);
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
            Port = int.TryParse(PortText.Text, out var port) ? port : null,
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

    private void ShowValidation(string message, Control control)
    {
        AppMessageBox.Show(this, message, "Server properties", MessageBoxButton.OK, MessageBoxImage.Information);
        control.Focus();
    }

    private sealed record FolderOption(Guid? Id, string Name)
    {
        public override string ToString() => Name;
    }
}
