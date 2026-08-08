using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Threading;

namespace NmTputty.App.Services;

internal sealed class WorkspaceInstanceCoordinator : IDisposable
{
    private readonly object _gate = new();
    private readonly Mutex _mutex;
    private readonly EventWaitHandle _activationEvent;
    private readonly CancellationTokenSource _listenerCancellation = new();
    private Task? _listenerTask;
    private bool _acquisitionAttempted;
    private bool _ownsMutex;
    private bool _disposed;

    public WorkspaceInstanceCoordinator(string workspacePath)
    {
        var objectName = CreateObjectName(workspacePath);
        _mutex = new Mutex(false, $@"Local\{objectName}.Mutex");
        _activationEvent = new EventWaitHandle(
            false,
            EventResetMode.AutoReset,
            $@"Local\{objectName}.Activate");
    }

    public bool TryAcquire()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_acquisitionAttempted)
            {
                return _ownsMutex;
            }

            _acquisitionAttempted = true;
            try
            {
                _ownsMutex = _mutex.WaitOne(0);
            }
            catch (AbandonedMutexException)
            {
                _ownsMutex = true;
            }

            return _ownsMutex;
        }
    }

    public void SignalPrimary()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _activationEvent.Set();
        }
    }

    public void StartActivationListener(
        Dispatcher dispatcher,
        Action activate)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(activate);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_ownsMutex)
            {
                throw new InvalidOperationException(
                    "Only the primary workspace instance can listen for activation.");
            }

            if (_listenerTask is not null)
            {
                return;
            }

            var cancellationToken = _listenerCancellation.Token;
            _listenerTask = Task.Run(() =>
            {
                var waitHandles = new WaitHandle[]
                {
                    _activationEvent,
                    cancellationToken.WaitHandle,
                };
                while (WaitHandle.WaitAny(waitHandles) == 0)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        return;
                    }

                    _ = dispatcher.BeginInvoke(
                        activate,
                        DispatcherPriority.Send);
                }
            });
        }
    }

    internal static string CreateObjectName(string workspacePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspacePath);
        var canonicalPath = Path.GetFullPath(workspacePath)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .ToUpperInvariant();
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(canonicalPath));
        return $"NmTputty.Workspace.{Convert.ToHexString(digest)}";
    }

    public void Dispose()
    {
        Task? listenerTask;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _listenerCancellation.Cancel();
            listenerTask = _listenerTask;
        }

        if (listenerTask is not null)
        {
            try
            {
                _ = listenerTask.Wait(TimeSpan.FromSeconds(2));
            }
            catch (AggregateException)
            {
                // Activation is best-effort during application teardown.
            }
        }

        lock (_gate)
        {
            if (_ownsMutex)
            {
                try
                {
                    _mutex.ReleaseMutex();
                }
                catch (ApplicationException)
                {
                    // The process is already tearing down and no longer owns it.
                }

                _ownsMutex = false;
            }

            _activationEvent.Dispose();
            _mutex.Dispose();
            _listenerCancellation.Dispose();
        }
    }
}
