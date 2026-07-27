using System.ComponentModel;
using System.Runtime.InteropServices;
using NmTputty.Core.Security;

namespace NmTputty.App.Services;

internal sealed class WindowsCredentialManagerProvider : ICredentialProvider
{
    private const uint CredentialTypeGeneric = 1;
    private const uint CredentialPersistLocalMachine = 2;
    private const int ErrorNotFound = 1168;
    private const int MaximumCredentialBlobBytes =
        CredentialVaultLimits.MaximumSecretCharacters * sizeof(char);
    private static readonly CredentialProviderDescriptor ProviderDescriptor =
        new(
            BuiltInCredentialProviderIds.WindowsCredentialManager,
            "Windows Credential Manager");

    public CredentialProviderDescriptor Descriptor => ProviderDescriptor;

    public ValueTask<bool> ExistsAsync(
        CredentialReference reference,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var targetName = reference.Validate().TargetName;
        var credentialPointer = IntPtr.Zero;

        try
        {
            if (!CredRead(targetName, CredentialTypeGeneric, 0, out credentialPointer))
            {
                var error = Marshal.GetLastWin32Error();
                if (error == ErrorNotFound)
                {
                    return ValueTask.FromResult(false);
                }

                throw CreateNativeException("read", error);
            }

            return ValueTask.FromResult(true);
        }
        catch (DllNotFoundException exception)
        {
            throw CreateUnavailableException(exception);
        }
        catch (EntryPointNotFoundException exception)
        {
            throw CreateUnavailableException(exception);
        }
        finally
        {
            if (credentialPointer != IntPtr.Zero)
            {
                CredFree(credentialPointer);
            }
        }
    }

    public ValueTask StoreAsync(
        CredentialReference reference,
        CredentialLease credential,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(credential);
        cancellationToken.ThrowIfCancellationRequested();

        var targetName = reference.Validate().TargetName;
        var secretCharacters = credential.Secret.ToArray();
        var byteCount = checked(secretCharacters.Length * sizeof(char));

        if (byteCount > MaximumCredentialBlobBytes)
        {
            Array.Clear(secretCharacters, 0, secretCharacters.Length);
            throw new ArgumentOutOfRangeException(
                nameof(credential),
                $"The encoded credential exceeds {MaximumCredentialBlobBytes} bytes.");
        }

        var secretPointer = IntPtr.Zero;
        try
        {
            secretPointer = Marshal.AllocHGlobal(byteCount);
            Marshal.Copy(secretCharacters, 0, secretPointer, secretCharacters.Length);

            var nativeCredential = new NativeCredential
            {
                Type = CredentialTypeGeneric,
                TargetName = targetName,
                CredentialBlobSize = (uint)byteCount,
                CredentialBlob = secretPointer,
                Persist = CredentialPersistLocalMachine,
                UserName = string.Empty,
            };

            if (!CredWrite(ref nativeCredential, 0))
            {
                throw CreateNativeException("write", Marshal.GetLastWin32Error());
            }

            return ValueTask.CompletedTask;
        }
        catch (DllNotFoundException exception)
        {
            throw CreateUnavailableException(exception);
        }
        catch (EntryPointNotFoundException exception)
        {
            throw CreateUnavailableException(exception);
        }
        finally
        {
            Array.Clear(secretCharacters, 0, secretCharacters.Length);
            if (secretPointer != IntPtr.Zero)
            {
                ClearUnmanagedBuffer(secretPointer, byteCount);
                Marshal.FreeHGlobal(secretPointer);
            }
        }
    }

    public ValueTask<CredentialLease?> RetrieveAsync(
        CredentialReference reference,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var targetName = reference.Validate().TargetName;
        var credentialPointer = IntPtr.Zero;

        try
        {
            if (!CredRead(targetName, CredentialTypeGeneric, 0, out credentialPointer))
            {
                var error = Marshal.GetLastWin32Error();
                if (error == ErrorNotFound)
                {
                    return ValueTask.FromResult<CredentialLease?>(null);
                }

                throw CreateNativeException("read", error);
            }

            var nativeCredential = Marshal.PtrToStructure<NativeCredential>(credentialPointer);
            ValidateCredentialBlob(nativeCredential);

            var characterCount = checked((int)nativeCredential.CredentialBlobSize / sizeof(char));
            var secretCharacters = new char[characterCount];
            try
            {
                Marshal.Copy(
                    nativeCredential.CredentialBlob,
                    secretCharacters,
                    0,
                    characterCount);
                return ValueTask.FromResult<CredentialLease?>(
                    new CredentialLease(secretCharacters));
            }
            finally
            {
                Array.Clear(secretCharacters, 0, secretCharacters.Length);
            }
        }
        catch (DllNotFoundException exception)
        {
            throw CreateUnavailableException(exception);
        }
        catch (EntryPointNotFoundException exception)
        {
            throw CreateUnavailableException(exception);
        }
        finally
        {
            if (credentialPointer != IntPtr.Zero)
            {
                CredFree(credentialPointer);
            }
        }
    }

    public ValueTask<bool> DeleteAsync(
        CredentialReference reference,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var targetName = reference.Validate().TargetName;

        try
        {
            if (CredDelete(targetName, CredentialTypeGeneric, 0))
            {
                return ValueTask.FromResult(true);
            }

            var error = Marshal.GetLastWin32Error();
            if (error == ErrorNotFound)
            {
                return ValueTask.FromResult(false);
            }

            throw CreateNativeException("delete", error);
        }
        catch (DllNotFoundException exception)
        {
            throw CreateUnavailableException(exception);
        }
        catch (EntryPointNotFoundException exception)
        {
            throw CreateUnavailableException(exception);
        }
    }

    private static void ValidateCredentialBlob(NativeCredential credential)
    {
        if (credential.Type != CredentialTypeGeneric)
        {
            throw new CredentialVaultUnavailableException(
                "The stored credential has an unsupported type.");
        }

        if (credential.CredentialBlob == IntPtr.Zero ||
            credential.CredentialBlobSize == 0 ||
            credential.CredentialBlobSize > MaximumCredentialBlobBytes ||
            credential.CredentialBlobSize % sizeof(char) != 0)
        {
            throw new CredentialVaultUnavailableException(
                "The stored credential payload is invalid.");
        }
    }

    private static void ClearUnmanagedBuffer(IntPtr buffer, int byteCount)
    {
        const int ZeroChunkSize = 256;
        var zeroes = new byte[Math.Min(ZeroChunkSize, byteCount)];
        var offset = 0;

        while (offset < byteCount)
        {
            var count = Math.Min(zeroes.Length, byteCount - offset);
            Marshal.Copy(zeroes, 0, IntPtr.Add(buffer, offset), count);
            offset += count;
        }
    }

    private static Win32Exception CreateNativeException(string operation, int error)
    {
        return new Win32Exception(
            error,
            $"Windows Credential Manager could not {operation} the credential.");
    }

    private static CredentialVaultUnavailableException CreateUnavailableException(
        Exception innerException)
    {
        return new CredentialVaultUnavailableException(
            "Windows Credential Manager is unavailable.",
            innerException);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NativeCredential
    {
        public uint Flags;
        public uint Type;

        [MarshalAs(UnmanagedType.LPWStr)]
        public string? TargetName;

        [MarshalAs(UnmanagedType.LPWStr)]
        public string? Comment;

        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public IntPtr Attributes;

        [MarshalAs(UnmanagedType.LPWStr)]
        public string? TargetAlias;

        [MarshalAs(UnmanagedType.LPWStr)]
        public string? UserName;
    }

    [DllImport(
        "advapi32.dll",
        EntryPoint = "CredReadW",
        CharSet = CharSet.Unicode,
        SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredRead(
        string target,
        uint type,
        uint flags,
        out IntPtr credential);

    [DllImport(
        "advapi32.dll",
        EntryPoint = "CredWriteW",
        CharSet = CharSet.Unicode,
        SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredWrite(
        ref NativeCredential credential,
        uint flags);

    [DllImport(
        "advapi32.dll",
        EntryPoint = "CredDeleteW",
        CharSet = CharSet.Unicode,
        SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredDelete(
        string target,
        uint type,
        uint flags);

    [DllImport("advapi32.dll", EntryPoint = "CredFree")]
    private static extern void CredFree(IntPtr credential);
}
