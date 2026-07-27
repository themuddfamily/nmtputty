using System.Windows;
using NmTputty.App.Services;
using NmTputty.Core.Security;

namespace NmTputty.App;

public partial class BulkCredentialUpdateWindow : Window
{
    public BulkCredentialUpdateWindow(
        IReadOnlyList<string> targetNames,
        CredentialProviderDescriptor credentialProvider)
    {
        ArgumentNullException.ThrowIfNull(targetNames);
        ArgumentNullException.ThrowIfNull(credentialProvider);
        if (targetNames.Count is < 1 or > CredentialBulkUpdateService.MaximumTargets)
        {
            throw new ArgumentOutOfRangeException(
                nameof(targetNames),
                $"Select between 1 and " +
                $"{CredentialBulkUpdateService.MaximumTargets} servers.");
        }

        InitializeComponent();
        TargetList.ItemsSource = targetNames.ToArray();
        TargetCountRun.Text = targetNames.Count == 1
            ? "1 server"
            : $"{targetNames.Count} servers";
        ApplyButton.Content = targetNames.Count == 1
            ? "Store for 1 server"
            : $"Store for {targetNames.Count} servers";
        CredentialProviderDescriptionText.Text =
            CredentialProviderPresentation.CreateBulkUpdateDescription(
                credentialProvider);
        CredentialPasswordBox.MaxLength =
            CredentialVaultLimits.MaximumSecretCharacters;

        Closed += (_, _) => CredentialPasswordBox.Clear();
        Loaded += (_, _) => CredentialPasswordBox.Focus();
    }

    public CredentialLease? Credential { get; private set; }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        using var secureCredential = CredentialPasswordBox.SecurePassword;
        if (secureCredential.Length == 0)
        {
            AppMessageBox.Show(
                this,
                "Enter a password or token.",
                "Set stored credentials",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            CredentialPasswordBox.Focus();
            return;
        }

        try
        {
            Credential = SecurePasswordLeaseFactory.Create(secureCredential);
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
}
