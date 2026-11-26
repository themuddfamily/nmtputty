namespace NmTputty.Core.Models;

public sealed class ConnectionProfile
{
    public const double DefaultAutoLoginDelaySeconds = 1;

    public const double MaximumAutoLoginDelaySeconds = 300;

    /// <summary>
    /// Selects a registered terminal backend. A null value preserves the
    /// default-backend behavior used by workspaces created before this field.
    /// </summary>
    public string? TerminalBackendId { get; set; }

    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid? FolderId { get; set; }

    public string? ConnectionSourceId { get; set; }

    public string? ConnectionSourceItemId { get; set; }

    public string Name { get; set; } = "New server";

    public string Host { get; set; } = string.Empty;

    public ConnectionProtocol Protocol { get; set; } = ConnectionProtocol.Ssh;

    public int? Port { get; set; } = 22;

    public string Username { get; set; } = string.Empty;

    public string PuttySessionName { get; set; } = string.Empty;

    public string ExtraArguments { get; set; } = string.Empty;

    public string StartupScript { get; set; } = string.Empty;

    public double StartupScriptDelaySeconds { get; set; }

    public bool AutoLoginEnabled { get; set; }

    public double AutoLoginDelaySeconds { get; set; } =
        DefaultAutoLoginDelaySeconds;

    public bool AutoReconnect { get; set; }

    public bool IncludeInBatch { get; set; } = true;

    public static double NormalizeStartupScriptDelaySeconds(double value) =>
        double.IsFinite(value) ? Math.Clamp(value, 0, MaximumAutoLoginDelaySeconds) : 0;

    public static double NormalizeAutoLoginDelaySeconds(double value)
    {
        if (!double.IsFinite(value))
        {
            return DefaultAutoLoginDelaySeconds;
        }

        return Math.Clamp(value, 0, MaximumAutoLoginDelaySeconds);
    }

    public ConnectionProfile Copy()
    {
        var copy = new ConnectionProfile
        {
            Id = Id,
        };
        CopyConfigurationTo(copy);
        return copy;
    }

    public void CopyConfigurationTo(ConnectionProfile target)
    {
        ArgumentNullException.ThrowIfNull(target);
        target.TerminalBackendId = TerminalBackendId;
        target.FolderId = FolderId;
        target.ConnectionSourceId = ConnectionSourceId;
        target.ConnectionSourceItemId = ConnectionSourceItemId;
        target.Name = Name;
        target.Host = Host;
        target.Protocol = Protocol;
        target.Port = Port;
        target.Username = Username;
        target.PuttySessionName = PuttySessionName;
        target.ExtraArguments = ExtraArguments;
        target.StartupScript = StartupScript;
        target.StartupScriptDelaySeconds = StartupScriptDelaySeconds;
        target.AutoLoginEnabled = AutoLoginEnabled;
        target.AutoLoginDelaySeconds = AutoLoginDelaySeconds;
        target.AutoReconnect = AutoReconnect;
        target.IncludeInBatch = IncludeInBatch;
    }
}
