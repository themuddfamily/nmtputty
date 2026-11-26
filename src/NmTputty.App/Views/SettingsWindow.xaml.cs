using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using Microsoft.Win32;
using NmTputty.App.Services;
using NmTputty.Core.Models;
using NmTputty.Core.Security;
using NmTputty.Core.Terminal;

namespace NmTputty.App.Views;

public partial class SettingsWindow : Window
{
    private readonly TerminalBackendAdapterCatalog _terminalBackends;
    private readonly IReadOnlyList<TerminalExecutableOption>
        _terminalExecutableOptions;

    public SettingsWindow(
        WorkspaceSettings source,
        CredentialProviderDescriptor credentialProvider,
        string? requiredBackendId = null,
        TerminalBackendAdapterCatalog? terminalBackends = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(credentialProvider);
        InitializeComponent();
        _terminalBackends = terminalBackends ??
            BuiltInTerminalBackends.Adapters;
        Settings = source.Copy();
        var requiredId = string.IsNullOrWhiteSpace(requiredBackendId)
            ? _terminalBackends.Descriptors.Default.Id
            : requiredBackendId.Trim();
        _terminalExecutableOptions = _terminalBackends.All
            .Where(registration =>
                registration.Descriptor.Supports(
                    TerminalBackendCapability.Launch))
            .Select(registration =>
                new TerminalExecutableOption(
                    registration,
                    FindConfiguredPath(
                        Settings,
                        registration.Descriptor),
                    string.Equals(
                        registration.Descriptor.Id,
                        requiredId,
                        StringComparison.OrdinalIgnoreCase)))
            .ToArray();
        TerminalExecutableItems.ItemsSource = _terminalExecutableOptions;
        ThemeCombo.ItemsSource = new[] { "System", "Light", "Dark", "Custom" };
        ThemeCombo.SelectedItem = Settings.Theme;
        ConfirmCloseCheck.IsChecked = Settings.ConfirmBeforeClosingSessions;
        RestoreSessionsCheck.IsChecked = Settings.RestoreOpenSessions;
        SaveProgramLayoutCheck.IsChecked = Settings.SaveProgramLayout;
        GlobalReconnectCheck.IsChecked = Settings.GlobalAutoReconnect;
        GlobalReconnectIntervalText.Text = Settings.GlobalReconnectIntervalSeconds.ToString(CultureInfo.CurrentCulture);
        CloseTabsCheck.IsChecked = Settings.CloseTabsOnNormalExit;
        CloseUnexpectedTabsCheck.IsChecked =
            Settings.CloseTabsOnUnexpectedExit;
        ReconnectAttemptsText.Text = Settings.ReconnectMaxAttempts.ToString(
            CultureInfo.CurrentCulture);
        ReconnectDelayText.Text =
            Settings.ReconnectInitialDelaySeconds.ToString(
                CultureInfo.CurrentCulture);
        CredentialProviderDescriptionText.Text =
            CredentialProviderPresentation.CreateSettingsDescription(
                credentialProvider);
    }

    public WorkspaceSettings Settings { get; }

    private void BrowseBackend_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement
            {
                Tag: TerminalExecutableOption option
            })
        {
            return;
        }

        var registration = option.Registration;
        var dialog = new OpenFileDialog
        {
            Title = $"Choose {registration.Descriptor.DisplayName}",
            Filter =
                $"{registration.Descriptor.DisplayName} executable " +
                $"({registration.SuggestedExecutableFileName})|" +
                $"{registration.SuggestedExecutableFileName}|" +
                "Executables (*.exe)|*.exe",
            CheckFileExists = true,
            FileName = option.ExecutablePath,
        };
        if (dialog.ShowDialog(this) == true)
        {
            option.ExecutablePath = dialog.FileName;
        }
    }

    private void CustomizeTheme_Click(object sender, RoutedEventArgs e)
    {
        var editor = new ThemeEditorWindow(Settings.CustomTheme)
        {
            Owner = this
        };
        if (editor.ShowDialog() == true)
        {
            Settings.CustomTheme = editor.Palette;
            ThemeCombo.SelectedItem = "Custom";
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(
                ReconnectAttemptsText.Text,
                NumberStyles.Integer,
                CultureInfo.CurrentCulture,
                out var reconnectAttempts) ||
            reconnectAttempts is < 1 or > 20)
        {
            AppMessageBox.Show(
                this,
                "Reconnect attempts must be between 1 and 20.",
                "Settings",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            ReconnectAttemptsText.Focus();
            return;
        }

        if (!double.TryParse(
                ReconnectDelayText.Text,
                NumberStyles.Float,
                CultureInfo.CurrentCulture,
                out var reconnectDelay) ||
            !double.IsFinite(reconnectDelay) ||
            reconnectDelay is < 0.25 or > 60)
        {
            AppMessageBox.Show(
                this,
                "The initial reconnect delay must be between 0.25 and 60 seconds.",
                "Settings",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            ReconnectDelayText.Focus();
            return;
        }

        var validatedPaths =
            new Dictionary<TerminalExecutableOption, string?>();
        if (!double.TryParse(GlobalReconnectIntervalText.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var fixedInterval) ||
            !double.IsFinite(fixedInterval) || fixedInterval is < 0.25 or > 3600)
        {
            AppMessageBox.Show(this, "The fixed reconnect interval must be between 0.25 and 3600 seconds.", "Settings");
            GlobalReconnectIntervalText.Focus();
            return;
        }
        foreach (var option in _terminalExecutableOptions)
        {
            var path = option.ExecutablePath.Trim();
            var validPath =
                TerminalExecutablePathValidator.GetExistingExecutable(path);
            if ((option.IsRequired && path.Length == 0) ||
                (path.Length > 0 && validPath is null))
            {
                AppMessageBox.Show(
                    this,
                    option.IsRequired
                        ? $"Choose an existing " +
                            $"{option.Registration.SuggestedExecutableFileName}."
                        : $"Choose an existing " +
                            $"{option.Registration.SuggestedExecutableFileName} " +
                            "or leave the path empty.",
                    "Settings",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            validatedPaths.Add(option, validPath);
        }

        foreach (var pair in validatedPaths)
        {
            var backend = pair.Key.Registration.Descriptor;
            if (pair.Value is null)
            {
                RemoveBackendPath(Settings, backend.Id);
                if (backend.Id.Equals(
                        BuiltInTerminalBackends.PuttyBackendId,
                        StringComparison.OrdinalIgnoreCase))
                {
                    Settings.PuttyPath = string.Empty;
                }

                continue;
            }

            TerminalExecutableResolver.Remember(
                Settings,
                backend,
                pair.Value);
        }

        Settings.Theme = ThemeCombo.SelectedItem as string ?? "System";
        Settings.ConfirmBeforeClosingSessions = ConfirmCloseCheck.IsChecked == true;
        Settings.RestoreOpenSessions = RestoreSessionsCheck.IsChecked == true;
        Settings.SaveProgramLayout = SaveProgramLayoutCheck.IsChecked == true;
        Settings.CloseTabsOnNormalExit = CloseTabsCheck.IsChecked == true;
        Settings.CloseTabsOnUnexpectedExit =
            CloseUnexpectedTabsCheck.IsChecked == true;
        Settings.ReconnectMaxAttempts = reconnectAttempts;
        Settings.ReconnectInitialDelaySeconds = reconnectDelay;
        Settings.GlobalAutoReconnect = GlobalReconnectCheck.IsChecked == true;
        Settings.GlobalReconnectIntervalSeconds = fixedInterval;
        DialogResult = true;
    }

    private static string FindConfiguredPath(
        WorkspaceSettings settings,
        TerminalBackendDescriptor backend)
    {
        var configured = settings.TerminalBackendPaths
            .FirstOrDefault(pair => pair.Key.Equals(
                backend.Id,
                StringComparison.OrdinalIgnoreCase))
            .Value;
        if (backend.Id.Equals(
                BuiltInTerminalBackends.PuttyBackendId,
                StringComparison.OrdinalIgnoreCase) &&
            string.IsNullOrWhiteSpace(configured))
        {
            configured = settings.PuttyPath;
        }

        return configured ?? string.Empty;
    }

    private static void RemoveBackendPath(
        WorkspaceSettings settings,
        string backendId)
    {
        foreach (var key in settings.TerminalBackendPaths.Keys
            .Where(key => key.Equals(
                backendId,
                StringComparison.OrdinalIgnoreCase))
            .ToArray())
        {
            settings.TerminalBackendPaths.Remove(key);
        }
    }

    private sealed class TerminalExecutableOption(
        TerminalBackendAdapterRegistration registration,
        string executablePath,
        bool isRequired)
        : INotifyPropertyChanged
    {
        private string _executablePath = executablePath;

        public TerminalBackendAdapterRegistration Registration { get; } =
            registration;

        public bool IsRequired { get; } = isRequired;

        public string Label =>
            $"{Registration.Descriptor.DisplayName} executable" +
            (IsRequired ? string.Empty : " (optional)");

        public string PathAutomationId =>
            Registration.Descriptor.Id.Equals(
                BuiltInTerminalBackends.PuttyBackendId,
                StringComparison.OrdinalIgnoreCase)
                ? "SettingsPuttyPathTextBox"
                : $"SettingsTerminalPath-{Registration.Descriptor.Id}";

        public string BrowseAutomationId =>
            Registration.Descriptor.Id.Equals(
                BuiltInTerminalBackends.PuttyBackendId,
                StringComparison.OrdinalIgnoreCase)
                ? "SettingsBrowsePuttyButton"
                : $"SettingsBrowseTerminal-{Registration.Descriptor.Id}";

        public string ExecutablePath
        {
            get => _executablePath;
            set
            {
                if (string.Equals(
                        _executablePath,
                        value,
                        StringComparison.Ordinal))
                {
                    return;
                }

                _executablePath = value;
                OnPropertyChanged();
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void OnPropertyChanged(
            [CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(
                this,
                new PropertyChangedEventArgs(propertyName));
        }
    }
}
