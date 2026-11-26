namespace NmTputty.Core.Models;

public sealed class WorkspaceDocument
{
    public const int CurrentSchemaVersion = 11;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public WorkspaceSettings Settings { get; set; } = new();

    public List<ConnectionFolder> Folders { get; set; } = [];

    public List<ConnectionProfile> Profiles { get; set; } = [];

    public List<Guid> PendingCredentialDeletionProfileIds { get; set; } = [];

    public List<Guid> OpenProfileIds { get; set; } = [];

    public List<OpenSessionState> OpenSessions { get; set; } = [];

    public List<RecentConnection> RecentConnections { get; set; } = [];

    public Guid? ActiveSessionId { get; set; }

    public TerminalDockLayoutNode? DockLayout { get; set; }

    public ShellPreferences ShellPreferences { get; set; } = new();
}
