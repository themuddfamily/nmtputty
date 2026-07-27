namespace NmTputty.Core.Models;

public sealed class ConnectionFolder
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid? ParentId { get; set; }

    public string Name { get; set; } = "New folder";

    public bool IsExpanded { get; set; } = true;
}

