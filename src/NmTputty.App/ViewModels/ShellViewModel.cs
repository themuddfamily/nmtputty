using System.Collections.ObjectModel;
using System.Windows.Threading;
using NmTputty.Core.Models;
using NmTputty.Core.Services;

namespace NmTputty.App.ViewModels;

/// <summary>
/// The main window's DataContext. Owns the shell command registry, the
/// per-area view models, and shell-level presentation state. Native terminal
/// hosting, docking visuals and focus interop remain in the window.
/// </summary>
public sealed class ShellViewModel : ObservableObject
{
    private bool _isStartPageRequested;

    public ShellViewModel(
        WorkspaceDocument document,
        Func<ConnectionProfile, Task<bool>> openSession,
        Dispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(document);
        Commands = new ShellCommandRegistry(
            action => document.Settings.Hotkeys.GetValueOrDefault(action, string.Empty));
        ServerTree = new ServerTreeViewModel(document, new ConnectionTreeOperations());
        SessionStrip = new SessionStripViewModel(
            new OpenSessionOperations(),
            new SessionOrderOperations());
        QuickConnect = new QuickConnectViewModel(openSession, dispatcher);
        Broadcast = new BroadcastViewModel(SessionStrip);
    }

    /// <summary>Every shell command, by stable ID.</summary>
    public ShellCommandRegistry Commands { get; }

    public ServerTreeViewModel ServerTree { get; }

    public SessionStripViewModel SessionStrip { get; }

    public QuickConnectViewModel QuickConnect { get; }

    public BroadcastViewModel Broadcast { get; }

    public ObservableCollection<TreeItemViewModel> TreeRoots => ServerTree.Roots;

    public ObservableCollection<TerminalSessionViewModel> Sessions => SessionStrip.Sessions;

    /// <summary>Whether the Start page is shown in place of the terminals.</summary>
    public bool IsStartPageRequested
    {
        get => _isStartPageRequested;
        set => SetProperty(ref _isStartPageRequested, value);
    }

    /// <summary>Set once the window begins closing; commands become inert.</summary>
    public bool IsClosing { get; set; }
}
