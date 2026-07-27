using System.Security.Cryptography;
using System.Text;

namespace NmTputty.Core.Automation;

public sealed class TerminalScriptFileService
{
    public const int MaximumBytes = 1024 * 1024;
    public const int MaximumCharacters = 1024 * 1024;

    private const int BufferSize = 16_384;

    private static readonly UTF8Encoding StrictUtf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);

    public async Task<string> LoadAsync(
        string filePath,
        CancellationToken cancellationToken = default)
    {
        var fullPath = NormalizeFilePath(filePath);
        var bytes = new byte[MaximumBytes + 1];
        try
        {
            await using var stream = new FileStream(
                fullPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                BufferSize,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (stream.Length > MaximumBytes)
            {
                throw new InvalidDataException(
                    "The script is larger than the 1 MiB limit.");
            }

            var totalBytes = 0;
            while (totalBytes < bytes.Length)
            {
                var read = await stream.ReadAsync(
                    bytes.AsMemory(totalBytes, bytes.Length - totalBytes),
                    cancellationToken);
                if (read == 0)
                {
                    break;
                }

                totalBytes += read;
            }

            if (totalBytes > MaximumBytes)
            {
                throw new InvalidDataException(
                    "The script is larger than the 1 MiB limit.");
            }

            var offset = totalBytes >= 3 &&
                bytes[0] == 0xEF &&
                bytes[1] == 0xBB &&
                bytes[2] == 0xBF
                    ? 3
                    : 0;
            string script;
            try
            {
                script = StrictUtf8.GetString(
                    bytes,
                    offset,
                    totalBytes - offset);
            }
            catch (DecoderFallbackException exception)
            {
                throw new InvalidDataException(
                    "The script is not valid UTF-8.",
                    exception);
            }

            if (script.Length > MaximumCharacters)
            {
                throw new InvalidDataException(
                    $"The script contains more than " +
                    $"{MaximumCharacters} characters.");
            }

            return script;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    public void ValidateForSave(string script)
    {
        ArgumentNullException.ThrowIfNull(script);
        if (script.Length > MaximumCharacters)
        {
            throw new InvalidDataException(
                $"The script contains more than " +
                $"{MaximumCharacters} characters.");
        }

        int byteCount;
        try
        {
            byteCount = StrictUtf8.GetByteCount(script);
        }
        catch (EncoderFallbackException exception)
        {
            throw new InvalidDataException(
                "The script cannot be encoded as valid UTF-8.",
                exception);
        }

        if (byteCount > MaximumBytes)
        {
            throw new InvalidDataException(
                "The UTF-8 script is larger than the 1 MiB limit.");
        }
    }

    public async Task SaveAsync(
        string filePath,
        string script,
        CancellationToken cancellationToken = default)
    {
        var fullPath = NormalizeFilePath(filePath);
        ValidateForSave(script);
        cancellationToken.ThrowIfCancellationRequested();

        byte[] bytes;
        try
        {
            bytes = StrictUtf8.GetBytes(script);
        }
        catch (EncoderFallbackException exception)
        {
            throw new InvalidDataException(
                "The script cannot be encoded as valid UTF-8.",
                exception);
        }

        var directory = Path.GetDirectoryName(fullPath) ??
            throw new ArgumentException(
                "The script file path has no parent directory.",
                nameof(filePath));
        var temporaryPath = Path.Combine(
            directory,
            $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var stream = new FileStream(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                BufferSize,
                FileOptions.Asynchronous |
                FileOptions.SequentialScan |
                FileOptions.WriteThrough))
            {
                await stream.WriteAsync(bytes, cancellationToken);
                await stream.FlushAsync(cancellationToken);
                stream.Flush(flushToDisk: true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, fullPath, overwrite: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
            try
            {
                File.Delete(temporaryPath);
            }
            catch (IOException)
            {
                // The primary exception remains authoritative. A uniquely
                // named same-directory staging file can be removed manually.
            }
            catch (UnauthorizedAccessException)
            {
                // See the IOException note above.
            }
        }
    }

    private static string NormalizeFilePath(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        if (filePath.Length > 32_768)
        {
            throw new ArgumentOutOfRangeException(
                nameof(filePath),
                "Script file paths cannot exceed 32,768 characters.");
        }

        return Path.GetFullPath(filePath);
    }
}
