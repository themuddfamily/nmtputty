using NmTputty.Core.Security;

namespace NmTputty.App.Services;

internal static class CredentialProviderPresentation
{
    public static string CreateStoreOption(
        CredentialProviderDescriptor provider,
        bool profileIsSaved)
    {
        ArgumentNullException.ThrowIfNull(provider);
        return profileIsSaved
            ? $"Store in {provider.DisplayName} for this profile"
            : $"Store in {provider.DisplayName} (save this profile first)";
    }

    public static string CreateBulkUpdateDescription(
        CredentialProviderDescriptor provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        return $"This replaces each selected profile's " +
            $"{provider.DisplayName} entry. Workspace files and server-tree " +
            "exports are not changed and never contain this credential.";
    }

    public static string CreateSettingsDescription(
        CredentialProviderDescriptor provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        return $"Optional credentials are stored only in " +
            $"{provider.DisplayName} and are never written to workspace or " +
            "portable files. Automatic login stays off until enabled for an " +
            "individual server. Keys, Pageant, or an SSH agent remain " +
            "preferable.";
    }

    public static string CreateForgetPrompt(
        CredentialProviderDescriptor provider,
        string profileName)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(profileName);
        return $"Forget the {provider.DisplayName} entry for " +
            $"'{profileName.Trim()}'?";
    }

    public static string CreateUnavailableMessage(
        CredentialProviderDescriptor provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        return $"{provider.DisplayName} is unavailable.";
    }
}
