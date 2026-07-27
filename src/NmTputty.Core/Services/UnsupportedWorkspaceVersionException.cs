namespace NmTputty.Core.Services;

public sealed class UnsupportedWorkspaceVersionException : IOException
{
    public UnsupportedWorkspaceVersionException(int schemaVersion, int supportedVersion)
        : base(
            $"Workspace schema {schemaVersion} is newer than supported schema " +
            $"{supportedVersion}.")
    {
        SchemaVersion = schemaVersion;
        SupportedVersion = supportedVersion;
    }

    public int SchemaVersion { get; }

    public int SupportedVersion { get; }
}
