using System.Globalization;
using System.Windows;
using NmTputty.App.Services;
using NmTputty.Core.Security;

namespace NmTputty.App;

public sealed record CredentialEntryResult(
    CredentialLease Credential,
    bool StoreCredential,
    TimeSpan PreSendDelay,
    bool SendEnter)
    : IDisposable
{
    public void Dispose()
    {
        Credential.Dispose();
    }

    public override string ToString()
    {
        return $"CredentialEntryResult(Store={StoreCredential}, " +
            $"Delay={PreSendDelay}, SendEnter={SendEnter})";
    }
}

public partial class CredentialEntryWindow : Window
{
    public CredentialEntryWindow(
        string? profileName,
        CredentialProviderDescriptor credentialProvider,
        bool allowCredentialStorage = true)
    {
        ArgumentNullException.ThrowIfNull(credentialProvider);
        InitializeComponent();

        CredentialPasswordBox.MaxLength =
            CredentialVaultLimits.MaximumSecretCharacters;
        ProfileNameRun.Text = string.IsNullOrWhiteSpace(profileName)
            ? "this profile"
            : profileName.Trim();
        StoreCredentialCheckBox.IsEnabled = allowCredentialStorage;
        StoreCredentialCheckBox.Content =
            CredentialProviderPresentation.CreateStoreOption(
                credentialProvider,
                allowCredentialStorage);

        Closed += (_, _) => CredentialPasswordBox.Clear();
        Loaded += (_, _) => CredentialPasswordBox.Focus();
    }

    public CredentialEntryResult? Result { get; private set; }

    private void Continue_Click(object sender, RoutedEventArgs e)
    {
        if (!double.TryParse(
                DelaySecondsTextBox.Text,
                NumberStyles.Float,
                CultureInfo.CurrentCulture,
                out var delaySeconds) ||
            !double.IsFinite(delaySeconds) ||
            delaySeconds is < 0 or > 300)
        {
            ShowValidation(
                "Enter a delay from 0 to 300 seconds.",
                DelaySecondsTextBox);
            return;
        }

        using var secureCredential = CredentialPasswordBox.SecurePassword;
        if (secureCredential.Length == 0)
        {
            ShowValidation(
                "Enter a password or token.",
                CredentialPasswordBox);
            return;
        }

        try
        {
            Result = new CredentialEntryResult(
                SecurePasswordLeaseFactory.Create(secureCredential),
                StoreCredentialCheckBox.IsChecked == true,
                TimeSpan.FromSeconds(delaySeconds),
                SendEnterCheckBox.IsChecked == true);
        }
        finally
        {
            CredentialPasswordBox.Clear();
        }

        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        CredentialPasswordBox.Clear();
        DialogResult = false;
    }

    private void ShowValidation(string message, IInputElement focusTarget)
    {
        AppMessageBox.Show(
            this,
            message,
            "Enter credential",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
        focusTarget.Focus();
    }
}
