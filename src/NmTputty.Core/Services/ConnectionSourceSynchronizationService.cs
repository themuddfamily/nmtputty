using NmTputty.Core.Models;
using NmTputty.Core.Sources;

namespace NmTputty.Core.Services;

public sealed record ConnectionSourceSynchronizationResult(
    ConnectionSourceImport SourceImport,
    ConnectionSourceRefreshResult? WorkspaceRefresh);

public sealed class ConnectionSourceSynchronizationService
{
    private readonly WorkspaceTreeCommitService _treeCommit;
    private readonly ConnectionSourceReader _reader;

    public ConnectionSourceSynchronizationService(
        WorkspaceTreeCommitService treeCommit,
        ConnectionSourceReader? reader = null)
    {
        _treeCommit = treeCommit ??
            throw new ArgumentNullException(nameof(treeCommit));
        _reader = reader ?? new ConnectionSourceReader();
    }

    public async Task<ConnectionSourceSynchronizationResult>
        SynchronizeAsync(
            WorkspaceDocument target,
            IConnectionSource source,
            CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();

        var sourceImport = await _reader
            .ReadAsync(source, cancellationToken)
            .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (sourceImport.Profiles.Count == 0)
        {
            return new ConnectionSourceSynchronizationResult(
                sourceImport,
                WorkspaceRefresh: null);
        }

        var workspaceRefresh = await _treeCommit
            .RefreshConnectionSourceAsync(
                target,
                sourceImport.Descriptor,
                sourceImport.Profiles,
                cancellationToken)
            .ConfigureAwait(false);
        return new ConnectionSourceSynchronizationResult(
            sourceImport,
            workspaceRefresh);
    }
}
