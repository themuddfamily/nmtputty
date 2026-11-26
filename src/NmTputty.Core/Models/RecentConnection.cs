namespace NmTputty.Core.Models;

public sealed record RecentConnection
{
    public Guid? ProfileId { get; init; }
    public string Name { get; init; } = string.Empty;
    public string Host { get; init; } = string.Empty;
    public int? Port { get; init; }
    public ConnectionProtocol Protocol { get; init; }
    public string PuttySessionName { get; init; } = string.Empty;
    public string? TerminalBackendId { get; init; }
    public DateTimeOffset ConnectedAt { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public string Endpoint => string.IsNullOrEmpty(Host) ? PuttySessionName : Port is int port ? $"{Host}:{port}" : Host;

    public ConnectionProfile CreateProfile() => new()
    {
        Name = Name,
        Host = Host,
        Port = Port,
        Protocol = Protocol,
        PuttySessionName = PuttySessionName,
        TerminalBackendId = TerminalBackendId
    };
}
