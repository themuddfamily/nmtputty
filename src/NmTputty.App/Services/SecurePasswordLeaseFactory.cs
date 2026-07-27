using System.Runtime.InteropServices;
using System.Security;
using NmTputty.Core.Security;

namespace NmTputty.App.Services;

internal static class SecurePasswordLeaseFactory
{
    public static CredentialLease Create(SecureString securePassword)
    {
        ArgumentNullException.ThrowIfNull(securePassword);
        if (securePassword.Length == 0)
        {
            throw new ArgumentException(
                "A credential cannot be empty.",
                nameof(securePassword));
        }

        var secretPointer = IntPtr.Zero;
        var secretCharacters = new char[securePassword.Length];
        try
        {
            secretPointer = Marshal.SecureStringToGlobalAllocUnicode(
                securePassword);
            Marshal.Copy(
                secretPointer,
                secretCharacters,
                0,
                secretCharacters.Length);
            return new CredentialLease(secretCharacters);
        }
        finally
        {
            Array.Clear(secretCharacters, 0, secretCharacters.Length);
            if (secretPointer != IntPtr.Zero)
            {
                Marshal.ZeroFreeGlobalAllocUnicode(secretPointer);
            }
        }
    }
}
