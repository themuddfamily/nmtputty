namespace NmTputty.Core.Security;

public static class BuiltInCredentialProviderIds
{
    public const string WindowsCredentialManager =
        "windows.credential-manager";
}

public sealed class CredentialProviderDescriptor
{
    public const int MaximumIdentifierLength = 64;
    public const int MaximumDisplayNameLength = 96;

    public CredentialProviderDescriptor(
        string id,
        string displayName)
    {
        Id = NormalizeRequired(
            id,
            nameof(id),
            MaximumIdentifierLength);
        if (!IsStableIdentifier(Id))
        {
            throw new ArgumentException(
                "Credential-provider identifiers must use lowercase letters, " +
                "digits, periods, and hyphens.",
                nameof(id));
        }

        DisplayName = NormalizeRequired(
            displayName,
            nameof(displayName),
            MaximumDisplayNameLength);
    }

    public string Id { get; }

    public string DisplayName { get; }

    public static bool IsStableIdentifier(string? value)
    {
        return value is { Length: > 0 and <= MaximumIdentifierLength } &&
            value.All(character =>
                character is >= 'a' and <= 'z' or
                >= '0' and <= '9' or
                '.' or
                '-');
    }

    private static string NormalizeRequired(
        string value,
        string parameterName,
        int maximumLength)
    {
        ArgumentNullException.ThrowIfNull(value, parameterName);
        var normalized = value.Trim();
        if (normalized.Length == 0 ||
            normalized.Length > maximumLength ||
            normalized.Any(char.IsControl))
        {
            throw new ArgumentException(
                $"Value must contain 1 to {maximumLength} " +
                "non-control characters.",
                parameterName);
        }

        return normalized;
    }
}

public interface ICredentialProvider : ICredentialVault
{
    CredentialProviderDescriptor Descriptor { get; }
}

public sealed class CredentialProviderCatalog
{
    public const int MaximumProviderCount = 16;
    private readonly IReadOnlyDictionary<string, ICredentialProvider> _byId;

    public CredentialProviderCatalog(
        string defaultProviderId,
        IEnumerable<ICredentialProvider> providers)
    {
        ArgumentNullException.ThrowIfNull(defaultProviderId);
        ArgumentNullException.ThrowIfNull(providers);

        DefaultProviderId = defaultProviderId.Trim();
        if (!CredentialProviderDescriptor.IsStableIdentifier(
                DefaultProviderId))
        {
            throw new ArgumentException(
                "The default credential-provider ID is invalid.",
                nameof(defaultProviderId));
        }

        var bounded = providers
            .Take(MaximumProviderCount + 1)
            .ToArray();
        if (bounded.Length > MaximumProviderCount)
        {
            throw new ArgumentException(
                $"A credential-provider catalog cannot exceed " +
                $"{MaximumProviderCount} entries.",
                nameof(providers));
        }

        if (bounded.Any(provider => provider is null))
        {
            throw new ArgumentException(
                "A credential-provider catalog contains a null entry.",
                nameof(providers));
        }

        var registrations = bounded
            .Select(provider => (
                Provider: provider,
                Descriptor: provider.Descriptor ??
                    throw new ArgumentException(
                        "A credential provider has no descriptor.",
                        nameof(providers))))
            .ToArray();
        var duplicate = registrations
            .GroupBy(
                registration => registration.Descriptor.Id,
                StringComparer.Ordinal)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicate is not null)
        {
            throw new ArgumentException(
                $"Credential provider '{duplicate.Key}' is registered more " +
                "than once.",
                nameof(providers));
        }

        Providers = registrations
            .Select(registration => registration.Provider)
            .ToArray();
        _byId = registrations.ToDictionary(
            registration => registration.Descriptor.Id,
            registration => registration.Provider,
            StringComparer.Ordinal);
        var defaultRegistration = registrations.FirstOrDefault(registration =>
            string.Equals(
                registration.Descriptor.Id,
                DefaultProviderId,
                StringComparison.Ordinal));
        if (defaultRegistration.Provider is null)
        {
            throw new ArgumentException(
                $"Default credential provider '{DefaultProviderId}' is not " +
                "registered.",
                nameof(defaultProviderId));
        }

        DefaultProvider = defaultRegistration.Provider;
        DefaultProviderDescriptor = defaultRegistration.Descriptor;
    }

    public string DefaultProviderId { get; }

    public ICredentialProvider DefaultProvider { get; }

    public CredentialProviderDescriptor DefaultProviderDescriptor { get; }

    public IReadOnlyList<ICredentialProvider> Providers { get; }

    public bool TryGet(
        string? providerId,
        out ICredentialProvider provider)
    {
        if (providerId is null)
        {
            provider = null!;
            return false;
        }

        return _byId.TryGetValue(providerId, out provider!);
    }
}
