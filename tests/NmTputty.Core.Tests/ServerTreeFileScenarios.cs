using NmTputty.Core.Models;
using NmTputty.Core.Services;

namespace NmTputty.Core.Tests;

internal static class ServerTreeFileScenarios
{
    public static IReadOnlyList<(string Name, Action Test)> Cases { get; } =
    [
        ("Server tree file round-trips atomically", RoundTripsAtomically),
        ("Server tree file cancellation preserves destination", CancellationPreservesDestination),
        ("Server tree file rejects invalid UTF8", RejectsInvalidUtf8),
        ("Server tree file rejects oversized input before parsing", RejectsOversizedInput),
    ];

    public static void RunAll()
    {
        foreach (var (_, test) in Cases)
        {
            test();
        }
    }

    private static void RoundTripsAtomically()
    {
        WithTemporaryDirectory(directory =>
        {
            var path = Path.Combine(
                directory,
                $"servers{ServerTreeFileService.DefaultExtension}");
            File.WriteAllText(path, "old incomplete data");
            var service = new ServerTreeFileService();

            service
                .ExportAsync(path, new WorkspaceDocument())
                .GetAwaiter()
                .GetResult();
            var imported = service
                .ImportAsync(path)
                .GetAwaiter()
                .GetResult();

            Equal(0, imported.OpenSessions.Count);
            Equal(0, imported.OpenProfileIds.Count);
            True(
                Directory
                    .EnumerateFiles(directory, "*.tmp")
                    .Any() == false);
        });
    }

    private static void CancellationPreservesDestination()
    {
        WithTemporaryDirectory(directory =>
        {
            var path = Path.Combine(
                directory,
                $"servers{ServerTreeFileService.DefaultExtension}");
            const string original = "original destination";
            File.WriteAllText(path, original);
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();

            True(Throws<OperationCanceledException>(
                () => new ServerTreeFileService()
                    .ExportAsync(
                        path,
                        new WorkspaceDocument(),
                        cancellation.Token)
                    .GetAwaiter()
                    .GetResult()));
            Equal(original, File.ReadAllText(path));
            True(
                Directory
                    .EnumerateFiles(directory, "*.tmp")
                    .Any() == false);
        });
    }

    private static void RejectsInvalidUtf8()
    {
        WithTemporaryDirectory(directory =>
        {
            var path = Path.Combine(directory, "invalid.nmtptree.json");
            File.WriteAllBytes(path, [0xC3, 0x28]);

            True(Throws<InvalidDataException>(
                () => new ServerTreeFileService()
                    .ImportAsync(path)
                    .GetAwaiter()
                    .GetResult()));
        });
    }

    private static void RejectsOversizedInput()
    {
        WithTemporaryDirectory(directory =>
        {
            var path = Path.Combine(directory, "oversized.nmtptree.json");
            using (var stream = new FileStream(
                       path,
                       FileMode.CreateNew,
                       FileAccess.Write,
                       FileShare.None))
            {
                stream.SetLength(
                    ServerTreeTransferService.MaximumEncodedBytes + 1L);
            }

            True(Throws<InvalidDataException>(
                () => new ServerTreeFileService()
                    .ImportAsync(path)
                    .GetAwaiter()
                    .GetResult()));
        });
    }

    private static void WithTemporaryDirectory(Action<string> action)
    {
        var root = Path.Combine(
            Path.GetTempPath(),
            "NmTputty.Core.Tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            action(root);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    private static bool Throws<TException>(Action action)
        where TException : Exception
    {
        try
        {
            action();
            return false;
        }
        catch (TException)
        {
            return true;
        }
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
