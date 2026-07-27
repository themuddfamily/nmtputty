namespace NmTputty.Core.Models;

public sealed class OpenSessionState
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid ProfileId { get; set; }

    public string Title { get; set; } = string.Empty;

    public bool IncludeInBroadcast { get; set; } = true;
}
