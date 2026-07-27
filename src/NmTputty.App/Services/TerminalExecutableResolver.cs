using System.IO;
using NmTputty.Core.Models;
using NmTputty.Core.Terminal;

namespace NmTputty.App.Services;

public static class TerminalExecutableResolver
{
    public static string? Find(
        WorkspaceSettings settings,
        TerminalBackendDescriptor backend)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(backend);

        settings.TerminalBackendPaths ??= [];
        var configuredPath = settings.TerminalBackendPaths
            .FirstOrDefault(pair => pair.Key.Equals(
                backend.Id,
                StringComparison.OrdinalIgnoreCase))
            .Value;

        if (backend.Id.Equals(
                BuiltInTerminalBackends.PuttyBackendId,
                StringComparison.OrdinalIgnoreCase))
        {
            configuredPath = string.IsNullOrWhiteSpace(configuredPath)
                ? settings.PuttyPath
                : configuredPath;
            return PuttyLocator.Find(configuredPath);
        }

        if (backend.Id.Equals(
                BuiltInTerminalBackends.KittyBackendId,
                StringComparison.OrdinalIgnoreCase))
        {
            return PuttyLocator.FindKitty(configuredPath);
        }

        return TerminalExecutablePathValidator.GetExistingExecutable(
            configuredPath);
    }

    public static void Remember(
        WorkspaceSettings settings,
        TerminalBackendDescriptor backend,
        string executablePath)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(backend);
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);

        var fullPath =
            TerminalExecutablePathValidator.GetExistingExecutable(
                executablePath)
            ?? throw new FileNotFoundException(
                "The terminal backend path must identify an existing .exe file.",
                executablePath);
        settings.TerminalBackendPaths ??= [];
        foreach (var duplicateKey in settings.TerminalBackendPaths.Keys
            .Where(key =>
                !key.Equals(backend.Id, StringComparison.Ordinal)
                && key.Equals(backend.Id, StringComparison.OrdinalIgnoreCase))
            .ToArray())
        {
            settings.TerminalBackendPaths.Remove(duplicateKey);
        }

        settings.TerminalBackendPaths[backend.Id] = fullPath;

        if (backend.Id.Equals(
                BuiltInTerminalBackends.PuttyBackendId,
                StringComparison.OrdinalIgnoreCase))
        {
            settings.PuttyPath = fullPath;
        }
    }

}
