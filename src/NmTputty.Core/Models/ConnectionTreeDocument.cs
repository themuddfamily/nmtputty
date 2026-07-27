namespace NmTputty.Core.Models;

public sealed class ConnectionTreeDocument
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public List<ConnectionFolder> Folders { get; set; } = [];

    public List<ConnectionProfile> Profiles { get; set; } = [];
}

public sealed record ConnectionTreeImport(
    IReadOnlyList<ConnectionFolder> Folders,
    IReadOnlyList<ConnectionProfile> Profiles);

