namespace NmTputty.Core.Security;

public enum ProfileCredentialChange
{
    Retain,
    Replace,
    Forget,
}

public enum ProfileCredentialCommitOutcome
{
    Completed,
    SaveFailed,
    CredentialFailed,
    RollbackFailed,
}

public sealed class ProfileCredentialCommitService(ICredentialVault vault)
{
    public async Task<ProfileCredentialCommitOutcome> CommitAsync(
        Guid profileId,
        ProfileCredentialChange change,
        CredentialLease? replacement,
        Func<Task<bool>> saveProfile,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(saveProfile);
        if (!Enum.IsDefined(change) || change == ProfileCredentialChange.Replace && replacement is null)
        {
            throw new ArgumentException("Select a valid credential change.", nameof(change));
        }

        if (change == ProfileCredentialChange.Retain)
        {
            return await saveProfile() ? ProfileCredentialCommitOutcome.Completed : ProfileCredentialCommitOutcome.SaveFailed;
        }

        var reference = new CredentialReference(profileId);
        CredentialLease? previous;
        try
        {
            previous = await vault.RetrieveAsync(reference, cancellationToken);
        }
        catch (Exception)
        {
            return ProfileCredentialCommitOutcome.CredentialFailed;
        }

        using (previous)
        {
            var failure = ProfileCredentialCommitOutcome.CredentialFailed;
            try
            {
                if (change == ProfileCredentialChange.Replace)
                {
                    await vault.StoreAsync(reference, replacement!, cancellationToken);
                }
                else
                {
                    await vault.DeleteAsync(reference, cancellationToken);
                }

                failure = ProfileCredentialCommitOutcome.SaveFailed;
                if (await saveProfile())
                {
                    return ProfileCredentialCommitOutcome.Completed;
                }
            }
            catch (Exception)
            {
                // Vault writes can fail after changing state. Restore even
                // when the foreground write or profile save threw.
            }

            try
            {
                if (previous is null)
                {
                    await vault.DeleteAsync(reference, CancellationToken.None);
                }
                else
                {
                    await vault.StoreAsync(reference, previous, CancellationToken.None);
                }
            }
            catch (Exception)
            {
                return ProfileCredentialCommitOutcome.RollbackFailed;
            }

            return failure;
        }
    }
}
