using System.Reflection;
using NmTputty.Core.Security;

namespace NmTputty.Core.Tests;

internal static class CredentialVaultScenarios
{
    public static IReadOnlyList<(string Name, Action Test)> Cases { get; } =
    [
        ("Credential references are stable and non-secret", CreatesStableReference),
        ("Credential leases copy and clear their buffer", ClearsCredentialLease),
        ("Credential leases reject use after disposal", RejectsDisposedLease),
        ("Credential leases enforce the vault size limit", EnforcesCredentialLimit),
    ];

    public static void RunAll()
    {
        foreach (var (_, test) in Cases)
        {
            test();
        }
    }

    private static void CreatesStableReference()
    {
        var profileId = Guid.Parse("1811e080-5bad-4ed0-8c39-2d25117410bd");
        var reference = new CredentialReference(profileId);

        Equal(
            "NmTputty/Profile/1811e080-5bad-4ed0-8c39-2d25117410bd",
            reference.TargetName);
        Equal(reference.TargetName, reference.ToString());

        var thrown = false;
        try
        {
            _ = default(CredentialReference).TargetName;
        }
        catch (ArgumentException)
        {
            thrown = true;
        }

        True(thrown);
    }

    private static void ClearsCredentialLease()
    {
        using var lease = new CredentialLease("not-a-real-secret".AsSpan());
        Equal("not-a-real-secret".Length, lease.Length);

        Span<char> copy = stackalloc char[lease.Length];
        lease.CopyTo(copy);
        True(copy.SequenceEqual("not-a-real-secret".AsSpan()));
        copy.Clear();

        var bufferField = typeof(CredentialLease).GetField(
            "_buffer",
            BindingFlags.Instance | BindingFlags.NonPublic);
        True(bufferField is not null);

        var ownedBuffer = (char[]?)bufferField!.GetValue(lease);
        True(ownedBuffer is not null);
        True(ownedBuffer!.Any(character => character != '\0'));

        lease.Dispose();

        True(lease.IsDisposed);
        True(ownedBuffer!.All(character => character == '\0'));
    }

    private static void RejectsDisposedLease()
    {
        var lease = new CredentialLease("temporary".AsSpan());
        lease.Dispose();

        var lengthThrew = false;
        try
        {
            _ = lease.Length;
        }
        catch (ObjectDisposedException)
        {
            lengthThrew = true;
        }

        True(lengthThrew);

        var copyThrew = false;
        try
        {
            Span<char> destination = stackalloc char[16];
            lease.CopyTo(destination);
        }
        catch (ObjectDisposedException)
        {
            copyThrew = true;
        }

        True(copyThrew);
    }

    private static void EnforcesCredentialLimit()
    {
        var thrown = false;
        try
        {
            using var _ = new CredentialLease(
                new string(
                    'x',
                    CredentialVaultLimits.MaximumSecretCharacters + 1)
                .AsSpan());
        }
        catch (ArgumentOutOfRangeException)
        {
            thrown = true;
        }

        True(thrown);
    }

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException(
                $"Expected '{expected}', but received '{actual}'.");
        }
    }

    private static void True(bool condition)
    {
        if (!condition)
        {
            throw new InvalidOperationException("Expected condition to be true.");
        }
    }
}
