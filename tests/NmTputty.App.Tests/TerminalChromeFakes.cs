using System.Windows;
using NmTputty.App.Interop;
using NmTputty.App.ViewModels;
using NmTputty.Core.Automation;
using NmTputty.Core.Lifecycle;
using NmTputty.Core.Models;

// In-memory sessions for MainWindow chrome checks. They never start a
// process or touch a native window.
internal static class TerminalChromeFakes
{
    public static TerminalSessionViewModel Session(string title, out FakeTerminalHost host)
    {
        host = new FakeTerminalHost();
        return new TerminalSessionViewModel(
            new ConnectionProfile { Name = title, Host = title.ToLowerInvariant() + ".example.test" },
            title,
            host,
            new TerminalLifecycleCoordinator(new NoOpLifecycleAdapter()));
    }

    internal sealed class FakeTerminalHost : ITerminalHost
    {
        public event Action<ITerminalHost, string>? StatusChanged { add { } remove { } }
        public event Action<ITerminalHost>? Attached { add { } remove { } }
        public event Action<ITerminalHost>? ProcessExited { add { } remove { } }
        public event Action<ITerminalHost, string>? TerminalTitleChanged { add { } remove { } }

        public FrameworkElement View { get; } = new System.Windows.Controls.Border();
        public bool IsAttached => true;
        public bool IsDetached => false;
        public bool OwnsProcess => true;
        public int? ProcessId => null;
        public TerminalExitKind? LastExitKind => null;
        public int OpenSettingsCount { get; private set; }
        public int SystemMenuCount { get; private set; }

        public bool FocusTerminal() => true;
        public void SetTerminalVisible(bool visible) { }
        public void SetTitleTracking(bool enabled) { }
        public void SendText(string text) { }
        public void SendText(ReadOnlySpan<char> text, CancellationToken cancellationToken = default) { }
        public void SendKey(TerminalAutomationKey key, CancellationToken cancellationToken = default) { }
        public void ShowSystemMenu(NativeMenuAnchor? anchor = null) => SystemMenuCount++;
        public void OpenSettings() => OpenSettingsCount++;
        public void Detach() { }
        public void CloseProcess() { }
        public void Dispose() { }
    }

    private sealed class NoOpLifecycleAdapter : ITerminalLifecycleAdapter
    {
        public ValueTask StartProcessAsync(long operationGeneration, CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public ValueTask DiscoverWindowAsync(long operationGeneration, CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public ValueTask HostWindowAsync(long operationGeneration, TerminalHostOwnership ownership, CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public ValueTask DetachWindowAsync(long operationGeneration, CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public ValueTask CleanupAttemptAsync(long operationGeneration, TerminalHostOwnership ownership, CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public ValueTask CleanupSessionAsync(TerminalHostOwnership? ownership, CancellationToken cancellationToken) => ValueTask.CompletedTask;
    }
}
