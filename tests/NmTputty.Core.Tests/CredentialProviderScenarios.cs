using NmTputty.Core.Security;

namespace NmTputty.Core.Tests;

internal static class CredentialProviderScenarios
{
    public static IReadOnlyList<(string Name, Action Test)> Cases { get; } =
    [
        ("Credential-provider descriptors are bounded and stable", ValidatesDescriptor),
        ("Credential-provider catalogs select an explicit default", SelectsDefaultProvider),
        ("Credential-provider catalogs reject invalid composition", RejectsInvalidCatalog),
    ];

    public static void RunAll()
    {
        foreach (var (_, test) in Cases)
        {
            test();
        }
    }

    private static void ValidatesDescriptor()
    {
        var descriptor = new CredentialProviderDescriptor(
            "custom.protected-store",
            "  Custom protected store  ");

        Equal("custom.protected-store", descriptor.Id);
        Equal("Custom protected store", descriptor.DisplayName);
        True(CredentialProviderDescriptor.IsStableIdentifier(descriptor.Id));
        True(!CredentialProviderDescriptor.IsStableIdentifier("Custom.Store"));

        Throws<ArgumentException>(() =>
            _ = new CredentialProviderDescriptor(
                "Custom.Store",
                "Custom"));
        Throws<ArgumentException>(() =>
            _ = new CredentialProviderDescriptor(
                "custom.store",
                "Line\rbreak"));
        Throws<ArgumentException>(() =>
            _ = new CredentialProviderDescriptor(
                new string(
                    'a',
                    CredentialProviderDescriptor.MaximumIdentifierLength + 1),
                "Custom"));
        Throws<ArgumentException>(() =>
            _ = new CredentialProviderDescriptor(
                "custom.store",
                new string(
                    'a',
                    CredentialProviderDescriptor.MaximumDisplayNameLength + 1)));
    }

    private static void SelectsDefaultProvider()
    {
        var first = new FakeCredentialProvider(
            new CredentialProviderDescriptor(
                "provider.first",
                "First provider"));
        var second = new FakeCredentialProvider(
            new CredentialProviderDescriptor(
                "provider.second",
                "Second provider"));
        first.ResetDescriptorReadCount();
        second.ResetDescriptorReadCount();
        var catalog = new CredentialProviderCatalog(
            "provider.second",
            [first, second]);

        Equal("provider.second", catalog.DefaultProviderId);
        True(ReferenceEquals(second, catalog.DefaultProvider));
        Equal("Second provider", catalog.DefaultProviderDescriptor.DisplayName);
        True(catalog.Providers.SequenceEqual(
            new ICredentialProvider[] { first, second }));
        True(catalog.TryGet("provider.first", out var resolved));
        True(ReferenceEquals(first, resolved));
        True(!catalog.TryGet("provider.missing", out _));
        True(!catalog.TryGet(null, out _));
        Equal(1, first.DescriptorReadCount);
        Equal(1, second.DescriptorReadCount);
    }

    private static void RejectsInvalidCatalog()
    {
        var first = new FakeCredentialProvider(
            new CredentialProviderDescriptor(
                "provider.first",
                "First provider"));
        var duplicate = new FakeCredentialProvider(
            new CredentialProviderDescriptor(
                "provider.first",
                "Duplicate provider"));

        Throws<ArgumentException>(() =>
            _ = new CredentialProviderCatalog(
                first.Descriptor.Id,
                [first, duplicate]));
        Throws<ArgumentException>(() =>
            _ = new CredentialProviderCatalog(
                "provider.missing",
                [first]));
        Throws<ArgumentException>(() =>
            _ = new CredentialProviderCatalog(
                "Provider.Invalid",
                [first]));
        Throws<ArgumentException>(() =>
            _ = new CredentialProviderCatalog(
                first.Descriptor.Id,
                [first, null!]));
        Throws<ArgumentException>(() =>
            _ = new CredentialProviderCatalog(
                "provider.invalid",
                [new NullDescriptorCredentialProvider()]));
        Throws<ArgumentException>(() =>
            _ = new CredentialProviderCatalog(
                "provider.0",
                Enumerable
                    .Range(
                        0,
                        CredentialProviderCatalog.MaximumProviderCount + 1)
                    .Select(index => new FakeCredentialProvider(
                        new CredentialProviderDescriptor(
                            $"provider.{index}",
                            $"Provider {index}")))));
    }

    private static void Throws<TException>(Action action)
        where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException)
        {
            return;
        }

        throw new InvalidOperationException(
            $"Expected {typeof(TException).Name}.");
    }

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException(
                $"Expected '{expected}', but received '{actual}'.");
        }
    }

    private static void Equal<T>(
        IEnumerable<T> expected,
        IEnumerable<T> actual)
    {
        if (!expected.SequenceEqual(actual))
        {
            throw new InvalidOperationException(
                "Sequences are not equal.");
        }
    }

    private static void True(bool condition)
    {
        if (!condition)
        {
            throw new InvalidOperationException(
                "Expected condition to be true.");
        }
    }

    private sealed class FakeCredentialProvider(
        CredentialProviderDescriptor descriptor)
        : ICredentialProvider
    {
        public int DescriptorReadCount { get; private set; }

        public void ResetDescriptorReadCount()
        {
            DescriptorReadCount = 0;
        }

        public CredentialProviderDescriptor Descriptor
        {
            get
            {
                DescriptorReadCount++;
                return descriptor;
            }
        }

        public ValueTask<bool> ExistsAsync(
            CredentialReference reference,
            CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public ValueTask StoreAsync(
            CredentialReference reference,
            CredentialLease credential,
            CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public ValueTask<CredentialLease?> RetrieveAsync(
            CredentialReference reference,
            CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public ValueTask<bool> DeleteAsync(
            CredentialReference reference,
            CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }
    }

    private sealed class NullDescriptorCredentialProvider
        : ICredentialProvider
    {
        public CredentialProviderDescriptor Descriptor => null!;

        public ValueTask<bool> ExistsAsync(
            CredentialReference reference,
            CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public ValueTask StoreAsync(
            CredentialReference reference,
            CredentialLease credential,
            CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public ValueTask<CredentialLease?> RetrieveAsync(
            CredentialReference reference,
            CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public ValueTask<bool> DeleteAsync(
            CredentialReference reference,
            CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }
    }
}
