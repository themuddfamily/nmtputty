using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using NmTputty.App.Services;
using NmTputty.Core.Automation;
using NmTputty.Core.Models;
using NmTputty.Core.Services;

namespace NmTputty.App.Views;

public partial class ProfileEditorWindow : Window
{
    private readonly TerminalScriptCompiler _scriptCompiler;
    private readonly TerminalBackendAdapterCatalog _terminalBackends;

    public ProfileEditorWindow(
        ConnectionProfile source,
        IReadOnlyCollection<ConnectionFolder> folders,
        TerminalScriptCompiler scriptCompiler,
        TerminalBackendAdapterCatalog terminalBackends)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(folders);
        _scriptCompiler = scriptCompiler ??
            throw new ArgumentNullException(nameof(scriptCompiler));
        _terminalBackends = terminalBackends ??
            throw new ArgumentNullException(nameof(terminalBackends));
        InitializeComponent();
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
        AutoLoginCheck.IsChecked = Profile.AutoLoginEnabled;
        AutoLoginDelayText.Text = Profile.AutoLoginDelaySeconds.ToString(
            CultureInfo.CurrentCulture);
        UpdateAutoLoginControls();
        AutoReconnectCheck.IsChecked = Profile.AutoReconnect;
        IncludeInBatchCheck.IsChecked = Profile.IncludeInBatch;
        FolderCombo.SelectedItem = ((IEnumerable<FolderOption>)FolderCombo.ItemsSource)
            .First(option => option.Id == Profile.FolderId);
        UpdatePreview();
    }

    public ConnectionProfile Profile { get; }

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

        DialogResult = true;
    }

    private void Field_Changed(object sender, EventArgs e)
    {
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
