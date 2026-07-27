using System.IO;

namespace NmTputty.App.Services;

public static class PuttyLocator
{
    public static string? Find(string? configuredPath) =>
        FindExecutable(configuredPath, "PuTTY", "putty.exe");

    public static string? FindKitty(string? configuredPath) =>
        FindExecutable(configuredPath, "KiTTY", "kitty.exe");

    private static string? FindExecutable(
        string? configuredPath,
        string installationDirectory,
        string executableName)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            return TerminalExecutablePathValidator.GetExistingExecutable(
                configuredPath);
        }

        var candidates = new[]
        {
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                installationDirectory,
                executableName),
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                installationDirectory,
                executableName),
            Path.Combine(AppContext.BaseDirectory, executableName)
        };
        var installed = candidates.FirstOrDefault(File.Exists);
        if (installed is not null)
        {
            return installed;
        }

        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        return path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(directory => Path.Combine(directory.Trim(), executableName))
            .FirstOrDefault(File.Exists);
    }
}
