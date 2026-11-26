using System.Collections.ObjectModel;
using NmTputty.Core.Lifecycle;
using NmTputty.Core.Models;
using NmTputty.Core.Services;
using NmTputty.Core.Terminal;

namespace NmTputty.App.ViewModels;

/// <summary>
/// What the selected-session commands may do right now. Captured whenever
/// the selection or a session's lifecycle changes; menus, buttons, the
/// toolbar and the command palette all read the same snapshot.
/// </summary>
public sealed record SessionCommandAvailability(
    bool HasSelection,
    bool CanDuplicate,
    bool CanMoveEarlier,
    bool CanMoveLater,
    bool CanDock,
    bool CanReconnect,
    bool CanFocusTerminal,
    bool CanRename,
    bool CanShowNativeMenu,
    bool CanChangeNativeSettings,
    bool CanDetach,
    bool CanSendKey,
    bool CanSendCredential,
    bool CanForgetCredential)
{
    /// <summary>
    /// Before the first evaluation every session command keeps its declared
    /// (enabled) state; only the tab overflow button starts disabled.
    /// </summary>
    public static SessionCommandAvailability Initial { get; } = new(
        HasSelection: false,
        CanDuplicate: true,
        CanMoveEarlier: true,
        CanMoveLater: true,
        CanDock: true,
        CanReconnect: true,
        CanFocusTerminal: true,
        CanRename: true,
        CanShowNativeMenu: true,
        CanChangeNativeSettings: true,
        CanDetach: true,
        CanSendKey: true,
        CanSendCredential: true,
        CanForgetCredential: true);
}

/// <summary>
/// The open-session strip: tab order, selected-session command availability,
/// cycling, reordering plans, unique tab titles and folder colour tags. The
/// ListBox owns the selection itself; hosting and focus stay in the window.
/// </summary>
public sealed class SessionStripViewModel
{
    private readonly OpenSessionOperations _openSessionOperations;
    private readonly SessionOrderOperations _orderOperations;

    public SessionStripViewModel(
        OpenSessionOperations openSessionOperations,
        SessionOrderOperations orderOperations)
    {
        _openSessionOperations = openSessionOperations ??
            throw new ArgumentNullException(nameof(openSessionOperations));
        _orderOperations = orderOperations ??
            throw new ArgumentNullException(nameof(orderOperations));
    }

    public ObservableCollection<TerminalSessionViewModel> Sessions { get; } = [];

    public SessionCommandAvailability Availability { get; private set; } =
        SessionCommandAvailability.Initial;

    /// <summary>
    /// Re-evaluates <see cref="Availability"/> for the selected session using
    /// the backend capability policy supplied by the shell.
    /// </summary>
    public SessionCommandAvailability RefreshAvailability(
        TerminalSessionViewModel? selected,
        Func<TerminalSessionViewModel, TerminalBackendAction, bool> supports)
    {
        ArgumentNullException.ThrowIfNull(supports);
        var attached = selected is { Host.IsAttached: true };
        var running = selected?.LifecycleSnapshot.Phase ==
            TerminalLifecyclePhase.Running;
        bool Supports(TerminalBackendAction action) =>
            selected is not null && supports(selected, action);

        var selectedIndex = selected is null ? -1 : Sessions.IndexOf(selected);
        Availability = new SessionCommandAvailability(
            HasSelection: selected is not null,
            CanDuplicate: selected is { CanRelaunch: true } &&
                Supports(TerminalBackendAction.Launch),
            CanMoveEarlier: selectedIndex > 0 &&
                _orderOperations.CanMove(
                    Sessions.Count,
                    selectedIndex,
                    SessionMoveDirection.Earlier),
            CanMoveLater: selectedIndex >= 0 &&
                selectedIndex < Sessions.Count - 1 &&
                _orderOperations.CanMove(
                    Sessions.Count,
                    selectedIndex,
                    SessionMoveDirection.Later),
            CanDock: selected is not null && Sessions.Count >= 2,
            CanReconnect: selected is { CanRelaunch: true } &&
                Supports(TerminalBackendAction.Reconnect),
            CanFocusTerminal: running && attached,
            CanRename: selected is not null,
            CanShowNativeMenu: attached &&
                Supports(TerminalBackendAction.ShowNativeMenu),
            CanChangeNativeSettings: attached &&
                Supports(TerminalBackendAction.ChangeNativeSettings),
            CanDetach: attached && Supports(TerminalBackendAction.Detach),
            CanSendKey: running && attached &&
                Supports(TerminalBackendAction.SendSpecialKey),
            CanSendCredential: attached &&
                Supports(TerminalBackendAction.SendText),
            CanForgetCredential: selected is not null);
        return Availability;
    }

    /// <summary>The tab index reached by cycling, or null with no tabs.</summary>
    public int? CycleIndex(int selectedIndex, int offset) =>
        SessionNavigation.Cycle(Sessions.Count, selectedIndex, offset);

    /// <summary>A plan moving the session one tab earlier or later, if it is open.</summary>
    public SessionMovePlan? PlanAdjacentMove(
        TerminalSessionViewModel session,
        SessionMoveDirection direction)
    {
        var sourceIndex = Sessions.IndexOf(session);
        return sourceIndex < 0
            ? null
            : _orderOperations.PlanAdjacent(Sessions.Count, sourceIndex, direction);
    }

    /// <summary>A plan moving the session to a drop boundary in the strip.</summary>
    public SessionMovePlan? PlanDrop(TerminalSessionViewModel session, int insertionIndex)
    {
        var sourceIndex = Sessions.IndexOf(session);
        return sourceIndex < 0
            ? null
            : _orderOperations.PlanDrop(Sessions.Count, sourceIndex, insertionIndex);
    }

    /// <summary>A tab title not used by any other open session.</summary>
    public string MakeUniqueTitle(
        string candidate,
        TerminalSessionViewModel? sessionToIgnore = null)
    {
        return _openSessionOperations.CreateUniqueTitle(
            candidate,
            Sessions
                .Where(session => !ReferenceEquals(session, sessionToIgnore))
                .SelectMany(session => new[]
                {
                    session.PreferredTitle,
                    session.Title,
                }));
    }

    /// <summary>
    /// Gives each open tab the colour tag inherited from its saved server's
    /// folder. Temporary sessions stay untagged.
    /// </summary>
    public void RefreshColorTags(WorkspaceDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var foldersById = new Dictionary<Guid, ConnectionFolder>();
        foreach (var folder in document.Folders)
        {
            foldersById.TryAdd(folder.Id, folder);
        }

        var savedFolderIds = new Dictionary<Guid, Guid?>();
        foreach (var profile in document.Profiles)
        {
            savedFolderIds.TryAdd(profile.Id, profile.FolderId);
        }

        foreach (var session in Sessions)
        {
            session.ColorTag = savedFolderIds.TryGetValue(session.Profile.Id, out var folderId)
                ? FolderColorTags.Resolve(folderId, foldersById)
                : FolderColorTag.None;
        }
    }
}
