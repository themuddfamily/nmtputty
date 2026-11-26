using NmTputty.Core.Models;
using NmTputty.Core.Services;

namespace NmTputty.Core.Security;

public enum ProfileBulkUpdateOutcome
{
    Completed,
    SaveFailed,
    CredentialFailed,
    RollbackFailed,
}

public sealed record ProfileBulkUpdateResult(
    ProfileBulkUpdateOutcome Outcome,
    int UsernameCount,
    CredentialBulkUpdateResult? Credentials = null);

public sealed class ProfileBulkUpdateService(ICredentialVault vault)
{
    public async Task<ProfileBulkUpdateResult> ApplyAsync(
        IReadOnlyList<ConnectionProfile> profiles,
        string? username,
        CredentialLease? credential,
        Func<Task<bool>> saveWorkspace,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        ArgumentNullException.ThrowIfNull(saveWorkspace);
        if (profiles.Count is < 1 or > CredentialBulkUpdateService.MaximumTargets ||
            profiles.Any(profile => profile is null || profile.Id == Guid.Empty) ||
            profiles.Select(profile => profile.Id).Distinct().Count() != profiles.Count)
        {
            throw new ArgumentException("Select unique saved servers within the bulk update limit.", nameof(profiles));
        }

        if (username is null && credential is null ||
            username is not null && (username.Length > JsonWorkspaceStore.MaximumConnectionFieldCharacters || username.Any(char.IsControl)))
        {
            throw new ArgumentException("Choose a username or credential update with a valid username.", nameof(username));
        }

        var previous = profiles.ToDictionary(profile => profile.Id, profile => profile.Username);
        if (username is not null)
        {
            foreach (var profile in profiles) profile.Username = username.Trim();
            var saved = false;
            try { saved = await saveWorkspace(); }
            catch (Exception) { }
            if (!saved)
            {
                foreach (var profile in profiles) profile.Username = previous[profile.Id];
                return new(ProfileBulkUpdateOutcome.SaveFailed, 0);
            }
        }

        if (credential is null)
        {
            return new(ProfileBulkUpdateOutcome.Completed, profiles.Count);
        }

        var result = await new CredentialBulkUpdateService(vault)
            .ReplaceAsync(profiles.Select(profile => profile.Id), credential, cancellationToken);
        if (result.Kind == CredentialBulkUpdateOutcomeKind.Completed)
        {
            return new(ProfileBulkUpdateOutcome.Completed, username is null ? 0 : profiles.Count, result);
        }

        var rollbackSaved = true;
        if (username is not null)
        {
            foreach (var profile in profiles) profile.Username = previous[profile.Id];
            try { rollbackSaved = await saveWorkspace(); }
            catch (Exception) { rollbackSaved = false; }
        }

        return new(!rollbackSaved || result.Kind == CredentialBulkUpdateOutcomeKind.RollbackFailed
            ? ProfileBulkUpdateOutcome.RollbackFailed : ProfileBulkUpdateOutcome.CredentialFailed, 0, result);
    }
}
