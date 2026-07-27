namespace NmTputty.Core.Security;

public static class CredentialVaultLimits
{
    public const int MaximumSecretCharacters = 1280;
}

public readonly record struct CredentialReference(Guid ProfileId)
{
    public const string TargetPrefix = "NmTputty/Profile/";

    public string TargetName
    {
        get
        {
            Validate();
            return $"{TargetPrefix}{ProfileId:D}";
        }
    }

    public CredentialReference Validate()
    {
        if (ProfileId == Guid.Empty)
        {
            throw new ArgumentException(
                "A credential reference requires a non-empty profile ID.",
                nameof(ProfileId));
        }

        return this;
    }

    public override string ToString()
    {
        return TargetName;
    }
}

public sealed class CredentialLease : IDisposable
{
    private char[]? _buffer;

    public CredentialLease(ReadOnlySpan<char> secret)
    {
        if (secret.IsEmpty)
        {
            throw new ArgumentException("A credential cannot be empty.", nameof(secret));
        }

        if (secret.Length > CredentialVaultLimits.MaximumSecretCharacters)
        {
            throw new ArgumentOutOfRangeException(
                nameof(secret),
                $"A credential cannot exceed " +
                $"{CredentialVaultLimits.MaximumSecretCharacters} characters.");
        }

        _buffer = secret.ToArray();
    }

    ~CredentialLease()
    {
        Clear();
    }

    public bool IsDisposed => Volatile.Read(ref _buffer) is null;

    public int Length => GetBuffer().Length;

    public ReadOnlySpan<char> Secret => GetBuffer();

    public void CopyTo(Span<char> destination)
    {
        var buffer = GetBuffer();
        if (destination.Length < buffer.Length)
        {
            throw new ArgumentException(
                "The destination is smaller than the credential.",
                nameof(destination));
        }

        buffer.AsSpan().CopyTo(destination);
    }

    public void Dispose()
    {
        Clear();
        GC.SuppressFinalize(this);
    }

    private char[] GetBuffer()
    {
        return Volatile.Read(ref _buffer) ??
            throw new ObjectDisposedException(nameof(CredentialLease));
    }

    private void Clear()
    {
        var buffer = Interlocked.Exchange(ref _buffer, null);
        if (buffer is not null)
        {
            Array.Clear(buffer, 0, buffer.Length);
        }
    }
}

public interface ICredentialVault
{
    ValueTask<bool> ExistsAsync(
        CredentialReference reference,
        CancellationToken cancellationToken = default);

    ValueTask StoreAsync(
        CredentialReference reference,
        CredentialLease credential,
        CancellationToken cancellationToken = default);

    ValueTask<CredentialLease?> RetrieveAsync(
        CredentialReference reference,
        CancellationToken cancellationToken = default);

    ValueTask<bool> DeleteAsync(
        CredentialReference reference,
        CancellationToken cancellationToken = default);
}

public sealed class CredentialVaultUnavailableException : InvalidOperationException
{
    public CredentialVaultUnavailableException(string message)
        : base(message)
    {
    }

    public CredentialVaultUnavailableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
