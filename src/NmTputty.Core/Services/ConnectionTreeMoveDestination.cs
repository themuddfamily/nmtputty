namespace NmTputty.Core.Services;

public sealed record ConnectionTreeMoveDestination(
    Guid? FolderId,
    string DisplayName);
