using NmTputty.Core.Models;

namespace NmTputty.Core.Services;

public interface IWorkspaceStore
{
    string FilePath { get; }

    Task<WorkspaceDocument> LoadAsync(CancellationToken cancellationToken = default);

    Task SaveAsync(WorkspaceDocument document, CancellationToken cancellationToken = default);
}

