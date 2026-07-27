using System.Text;
using NmTputty.Core.Models;

namespace NmTputty.Core.Services;

public sealed class ServerTreeFileService
{
    public const string DefaultExtension = ".nmtptree.json";

    private static readonly UTF8Encoding StrictUtf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);

    private readonly ServerTreeTransferService _transfer;

    public ServerTreeFileService(ServerTreeTransferService? transfer = null)
    {
        _transfer = transfer ?? new ServerTreeTransferService();
    }

    public async Task ExportAsync(
        string path,
        WorkspaceDocument document,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        var fullPath = ValidatePath(path);
        var directory = Path.GetDirectoryName(fullPath)!;
        var temporaryPath = Path.Combine(
            directory,
            $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");
        byte[]? encoded = null;

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var json = _transfer.Export(document);
            encoded = StrictUtf8.GetBytes(json);

            await using (var stream = new FileStream(
                             temporaryPath,
                             FileMode.CreateNew,
                             FileAccess.Write,
                             FileShare.None,
                             bufferSize: 64 * 1024,
                             options:
                                 FileOptions.Asynchronous |
                                 FileOptions.SequentialScan))
            {
                await stream
                    .WriteAsync(encoded, cancellationToken)
                    .ConfigureAwait(false);
                await stream
                    .FlushAsync(cancellationToken)
                    .ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, fullPath, overwrite: true);
        }
        finally
        {
            if (encoded is not null)
            {
                Array.Clear(encoded, 0, encoded.Length);
            }

            DeleteTemporaryFileIfPresent(temporaryPath);
        }
    }

    public async Task<WorkspaceDocument> ImportAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        var fullPath = ValidatePath(path);
        var fileInfo = new FileInfo(fullPath);
        if (!fileInfo.Exists)
        {
            throw new FileNotFoundException(
                "The server-tree transfer file does not exist.",
                fullPath);
        }

        if (fileInfo.Length > ServerTreeTransferService.MaximumEncodedBytes)
        {
            throw new InvalidDataException(
                $"A server-tree transfer cannot exceed " +
                $"{ServerTreeTransferService.MaximumEncodedBytes} encoded bytes.");
        }

        var buffer = new byte[ServerTreeTransferService.MaximumEncodedBytes + 1];
        var bytesRead = 0;
        try
        {
            await using var stream = new FileStream(
                fullPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 64 * 1024,
                options:
                    FileOptions.Asynchronous |
                    FileOptions.SequentialScan);

            while (bytesRead < buffer.Length)
            {
                var count = await stream
                    .ReadAsync(
                        buffer.AsMemory(bytesRead, buffer.Length - bytesRead),
                        cancellationToken)
                    .ConfigureAwait(false);
                if (count == 0)
                {
                    break;
                }

                bytesRead += count;
            }

            if (bytesRead > ServerTreeTransferService.MaximumEncodedBytes ||
                stream.ReadByte() != -1)
            {
                throw new InvalidDataException(
                    $"A server-tree transfer cannot exceed " +
                    $"{ServerTreeTransferService.MaximumEncodedBytes} encoded bytes.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            string json;
            try
            {
                json = StrictUtf8.GetString(buffer, 0, bytesRead);
            }
            catch (DecoderFallbackException exception)
            {
                throw new InvalidDataException(
                    "The server-tree transfer file is not valid UTF-8.",
                    exception);
            }

            return _transfer.Import(json);
        }
        finally
        {
            Array.Clear(buffer, 0, buffer.Length);
        }
    }

    private static string ValidatePath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath);

        if (string.IsNullOrWhiteSpace(Path.GetFileName(fullPath)))
        {
            throw new ArgumentException(
                "A server-tree transfer path must include a file name.",
                nameof(path));
        }

        if (string.IsNullOrWhiteSpace(directory) ||
            !Directory.Exists(directory))
        {
            throw new DirectoryNotFoundException(
                "The server-tree transfer directory does not exist.");
        }

        return fullPath;
    }

    private static void DeleteTemporaryFileIfPresent(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }
}
