namespace NmTputty.Core.Services;

/// <summary>
/// Serializes mutation, persistence, and rollback for one live workspace.
/// The JSON store's own lock only protects file replacement; callers must hold
/// this gate before changing the shared document that is being serialized.
/// </summary>
public sealed class WorkspaceTransactionGate
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async ValueTask<IDisposable> EnterAsync(
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        return new Lease(_gate);
    }

    private sealed class Lease(SemaphoreSlim gate) : IDisposable
    {
        private SemaphoreSlim? _gate = gate;

        public void Dispose()
        {
            Interlocked.Exchange(ref _gate, null)?.Release();
        }
    }
}
