using System.Windows;
using NmTputty.Core.Automation;
using NmTputty.Core.Lifecycle;

namespace NmTputty.App.Interop;

public readonly record struct NativeMenuAnchor(int ScreenX, int ScreenY);
public sealed record TerminalMenuCommand(string Label, bool IsEnabled, Action Execute, string? NativeLabel = null);

public interface ITerminalHost : IDisposable
{
    event Action<ITerminalHost, string>? StatusChanged;

    event Action<ITerminalHost>? Attached;

    event Action<ITerminalHost>? ProcessExited;

    event Action<ITerminalHost, string>? TerminalTitleChanged;

    FrameworkElement View { get; }

    bool IsAttached { get; }

    bool IsDetached { get; }

    bool OwnsProcess { get; }

    int? ProcessId { get; }

    TerminalExitKind? LastExitKind { get; }

    bool FocusTerminal();

    void SetTerminalVisible(bool visible);

    void SetTitleTracking(bool enabled);

    void SendText(string text);

    void SendText(
        ReadOnlySpan<char> text,
        CancellationToken cancellationToken = default);

    void SendKey(
        TerminalAutomationKey key,
        CancellationToken cancellationToken = default);

    void ShowSystemMenu(NativeMenuAnchor? anchor = null);

    void ShowIntegratedMenu(IReadOnlyList<TerminalMenuCommand> commands, NativeMenuAnchor? anchor = null) => ShowSystemMenu(anchor);

    void OpenSettings();

    void Detach();

    void CloseProcess();
}

public interface ILifecycleTerminalHost :
    ITerminalHost,
    ITerminalLifecycleAdapter;
