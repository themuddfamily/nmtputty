using System.Text;
using NmTputty.Core.Automation;

namespace NmTputty.Core.Tests;

internal static class TerminalScriptFileScenarios
{
    public static void RunAll()
    {
        var root = Path.Combine(
            Path.GetTempPath(),
            "nmtputty-script-file-tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            RoundTripsStrictUtf8Async(root).GetAwaiter().GetResult();
            RejectsMalformedOrExcessiveInputAsync(root)
                .GetAwaiter()
                .GetResult();
            PreservesDestinationOnRejectedSaveAsync(root)
                .GetAwaiter()
                .GetResult();
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    private static async Task RoundTripsStrictUtf8Async(string root)
    {
        var service = new TerminalScriptFileService();
        var path = Path.Combine(root, "round-trip.script");
        const string script = "first\r\nβeta\nfinal";
        await service.SaveAsync(path, script);

        var bytes = await File.ReadAllBytesAsync(path);
        EqualBytes(
            Encoding.UTF8.GetBytes(script),
            bytes,
            "Saved script bytes changed or gained a BOM.");
        Equal(
            script,
            await service.LoadAsync(path),
            "Strict UTF-8 round trip changed script text or line endings.");

        var bomPath = Path.Combine(root, "utf8-bom.script");
        await File.WriteAllBytesAsync(
            bomPath,
            [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(script)]);
        Equal(
            script,
            await service.LoadAsync(bomPath),
            "A valid UTF-8 BOM was not consumed exactly once.");
    }

    private static async Task RejectsMalformedOrExcessiveInputAsync(
        string root)
    {
        var service = new TerminalScriptFileService();
        var malformedPath = Path.Combine(root, "malformed.script");
        await File.WriteAllBytesAsync(
            malformedPath,
            [0x61, 0xC3, 0x28, 0x62]);
        await ThrowsAsync<InvalidDataException>(
            () => service.LoadAsync(malformedPath));

        var utf16Path = Path.Combine(root, "utf16.script");
        await File.WriteAllBytesAsync(
            utf16Path,
            [0xFF, 0xFE, 0x61, 0x00]);
        await ThrowsAsync<InvalidDataException>(
            () => service.LoadAsync(utf16Path));

        var oversizedPath = Path.Combine(root, "oversized.script");
        await File.WriteAllBytesAsync(
            oversizedPath,
            new byte[TerminalScriptFileService.MaximumBytes + 1]);
        await ThrowsAsync<InvalidDataException>(
            () => service.LoadAsync(oversizedPath));
    }

    private static async Task PreservesDestinationOnRejectedSaveAsync(
        string root)
    {
        var service = new TerminalScriptFileService();
        var path = Path.Combine(root, "preserved.script");
        const string original = "existing\r\ncontent";
        await service.SaveAsync(path, original);

        Throws<InvalidDataException>(
            () => service.ValidateForSave(
                new string(
                    'a',
                    TerminalScriptFileService.MaximumCharacters + 1)));
        Equal(
            original,
            await service.LoadAsync(path),
            "A rejected character bound changed the existing script.");

        Throws<InvalidDataException>(
            () => service.ValidateForSave(
                new string(
                    '€',
                    TerminalScriptFileService.MaximumBytes / 3 + 1)));
        Throws<InvalidDataException>(
            () => service.ValidateForSave("\uD800"));
        Equal(
            original,
            await service.LoadAsync(path),
            "A rejected UTF-8 encoding changed the existing script.");

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await ThrowsAsync<OperationCanceledException>(
            () => service.SaveAsync(
                path,
                "replacement",
                cancellation.Token));
        Equal(
            original,
            await service.LoadAsync(path),
            "A cancelled save changed the existing script.");

        var directoryDestination = Path.Combine(
            root,
            "directory-destination");
        Directory.CreateDirectory(directoryDestination);
        await ThrowsFileCommitAsync(
            () => service.SaveAsync(
                directoryDestination,
                "must not replace a directory"));
        Equal(
            true,
            Directory.Exists(directoryDestination),
            "A failed atomic commit replaced its destination directory.");

        Equal(
            0,
            Directory.GetFiles(root, ".*.tmp").Length,
            "A rejected or cancelled save left a staging file.");
    }

    private static void Equal<T>(
        T expected,
        T actual,
        string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException(message);
        }
    }

    private static void EqualBytes(
        IReadOnlyList<byte> expected,
        IReadOnlyList<byte> actual,
        string message)
    {
        if (!expected.SequenceEqual(actual))
        {
            throw new InvalidOperationException(message);
        }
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

    private static async Task ThrowsAsync<TException>(
        Func<Task> action)
        where TException : Exception
    {
        try
        {
            await action();
        }
        catch (TException)
        {
            return;
        }

        throw new InvalidOperationException(
            $"Expected {typeof(TException).Name}.");
    }

    private static async Task ThrowsFileCommitAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            return;
        }

        throw new InvalidOperationException(
            "Expected a file commit failure.");
    }
}
