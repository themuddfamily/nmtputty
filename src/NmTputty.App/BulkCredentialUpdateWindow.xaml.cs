using System.Windows;
using NmTputty.App.Services;
using NmTputty.Core.Security;
using NmTputty.Core.Services;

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
            ? "Update 1 server"
            : $"Update {targetNames.Count} servers";
        CredentialProviderDescriptionText.Text =
            CredentialProviderPresentation.CreateBulkUpdateDescription(
                credentialProvider);
        CredentialPasswordBox.MaxLength =
            CredentialVaultLimits.MaximumSecretCharacters;

        Closed += (_, _) => CredentialPasswordBox.Clear();
        Loaded += (_, _) => CredentialPasswordBox.Focus();
    }

    public CredentialLease? Credential { get; private set; }
    public string? Username { get; private set; }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        using var secureCredential = CredentialPasswordBox.SecurePassword;
        if (UpdateUsernameCheck.IsChecked != true && UpdateCredentialCheck.IsChecked != true)
        {
            AppMessageBox.Show(this, "Choose a username or password update.", "Update checked servers");
            return;
        }

        if (UpdateCredentialCheck.IsChecked == true && secureCredential.Length == 0)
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

        var replacementUsername = UsernameText.Text.Trim();
        if (UpdateUsernameCheck.IsChecked == true &&
            (replacementUsername.Length > JsonWorkspaceStore.MaximumConnectionFieldCharacters || replacementUsername.Any(char.IsControl)))
        {
            AppMessageBox.Show(this, "The username cannot contain control characters or exceed 4,096 characters.", "Update checked servers");
            UsernameText.Focus();
            return;
        }

        try
        {
            Credential = UpdateCredentialCheck.IsChecked == true
                ? SecurePasswordLeaseFactory.Create(secureCredential) : null;
            Username = UpdateUsernameCheck.IsChecked == true ? replacementUsername : null;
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
