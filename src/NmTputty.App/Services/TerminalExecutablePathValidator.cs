using System.IO;
using NmTputty.Core.Services;

namespace NmTputty.App.Services;

internal static class TerminalExecutablePathValidator
{
    public static string? GetExistingExecutable(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) ||
            path.Length > JsonWorkspaceStore.MaximumPathCharacters)
        {
            return null;
        }

        try
        {
            var fullPath = Path.GetFullPath(path);
            if (!string.Equals(
                    Path.GetExtension(fullPath),
                    ".exe",
                    StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            return File.Exists(fullPath) ? fullPath : null;
        }
        catch (Exception exception) when (
            exception is ArgumentException
                or NotSupportedException
                or PathTooLongException)
        {
            return null;
        }
    }
}
