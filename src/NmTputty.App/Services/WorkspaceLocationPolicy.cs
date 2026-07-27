using System.IO;

namespace NmTputty.App.Services;

public sealed record WorkspaceLocation(
    string FilePath,
    bool IsPortable);

public static class WorkspaceLocationPolicy
{
    public const string PortableFileName = "nmtputty.json";
    public const string InstalledFileName = "workspace.json";
    public const string PortableMarkerFileName = "portable.marker";

    public static WorkspaceLocation Resolve(
        IEnumerable<string> arguments,
        string applicationDirectory,
        string localApplicationDataDirectory,
        bool portableMarkerExists)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(
            localApplicationDataDirectory);

        var portable = portableMarkerExists ||
            arguments.Any(IsPortableArgument);
        var root = portable
            ? Path.GetFullPath(applicationDirectory)
            : Path.Combine(
                Path.GetFullPath(localApplicationDataDirectory),
                "NMT PuTTY");
        return new WorkspaceLocation(
            Path.Combine(
                root,
                portable ? PortableFileName : InstalledFileName),
            portable);
    }

    private static bool IsPortableArgument(string? argument)
    {
        return argument?.Equals(
                   "--portable",
                   StringComparison.OrdinalIgnoreCase) == true ||
            argument?.Equals(
                "/P",
                StringComparison.OrdinalIgnoreCase) == true;
    }
}
