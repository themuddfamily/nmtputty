using System.Windows;
using NmTputty.App.Interop;
using NmTputty.App.Services;
using NmTputty.App.ViewModels;
using NmTputty.Core.Commands;
using NmTputty.Core.Models;

namespace NmTputty.App;

// The shell command registry: one definition per command. The command
// palette, configured toolbar actions, hotkeys, menus and buttons all run
// these definitions by stable ID.
public partial class MainWindow
{
    private void RegisterShellCommands(ShellCommandRegistry registry)
    {
        RegisterServerCommands(registry);
        RegisterSessionCommands(registry);
        RegisterToolsAndViewCommands(registry);
        RegisterTerminalChromeCommands(registry);
        RegisterAuxiliaryCommands(registry);
    }

    private bool HasSelectedTreeItem => Shell.ServerTree.SelectedItem is not null;

    private bool HasSelectedSession =>
        SessionStrip.SelectedItem is TerminalSessionViewModel;

    private SessionCommandAvailability SessionAvailability =>
        Shell.SessionStrip.Availability;

    private void RegisterServerCommands(ShellCommandRegistry registry)
    {
        const string selectTreeItem = "Select a server or folder first.";
        registry.Register(new(ShellCommandIds.ServerAdd, "Add server", "Server", AddServer)
        {
            Description = "Create a saved connection profile.",
            Keywords = "new connection profile host",
            Glyph = "",
            ChangesPersistedState = true,
        });
        registry.Register(new(ShellCommandIds.ServerFolderAdd, "Add folder", "Server", AddFolder)
        {
            Description = "Create a folder in the saved server tree.",
            Keywords = "new group tree",
            Glyph = "",
            ChangesPersistedState = true,
        });
        registry.Register(new(ShellCommandIds.ServerEdit, "Edit selected server or folder", "Server", EditSelectedTreeItem)
        {
            Description = "Edit the selected saved tree item.",
            Keywords = "rename profile connection group",
            Glyph = "",
            IsAvailable = () => HasSelectedTreeItem,
            UnavailableReason = selectTreeItem,
            ChangesPersistedState = true,
        });
        registry.Register(new(ShellCommandIds.ServerConnect, "Connect selected server or folder", "Server", ConnectHighlighted)
        {
            Description = "Open the selected server or enabled servers in its folder.",
            Keywords = "open launch terminal",
            Glyph = "",
            IsAvailable = () => HasSelectedTreeItem,
            UnavailableReason = selectTreeItem,
            ChangesPersistedState = true,
        });
        registry.Register(new(ShellCommandIds.ServerConnectChecked, "Connect checked servers", "Server", ConnectChecked)
        {
            Description = "Open every checked saved server.",
            Keywords = "batch launch terminals",
            Glyph = "",
            Hotkey = HotkeyAction.ConnectChecked,
            IsAvailable = () => Shell.ServerTree.BatchProfileIds.Count > 0 && !_connectingBatch,
            DynamicUnavailableReason = () => _connectingBatch
                ? "A checked-server connection batch is already running."
                : "Check at least one server first.",
            ChangesPersistedState = true,
        });
        registry.Register(new(ShellCommandIds.ServerQuickConnectFocus, "Focus Quick connect", "Server", OpenQuickConnect)
        {
            Description = "Move keyboard focus to the Quick connect host field.",
            Keywords = "host temporary connection",
            Glyph = "",
            Hotkey = HotkeyAction.FocusQuickConnect,
        });
        registry.Register(new(ShellCommandIds.ServerMove, "Move selected server or folder", "Server", MoveSelectedTreeItem)
        {
            Description = "Move the selected tree item into another folder.",
            Keywords = "organize profile group tree",
            Glyph = "",
            IsAvailable = () => Shell.ServerTree.CanMoveSelection,
            UnavailableReason = "Select an item with an available destination folder.",
            ChangesPersistedState = true,
        });
        registry.Register(new(ShellCommandIds.ServerDelete, "Delete selected server or folder", "Server", DeleteSelectedTreeItems)
        {
            Description = "Delete the selected saved tree item after confirmation.",
            Keywords = "remove profile group",
            Glyph = "",
            IsAvailable = () => HasSelectedTreeItem,
            UnavailableReason = selectTreeItem,
            ChangesPersistedState = true,
            RequiresConfirmation = true,
        });
        registry.Register(new(ShellCommandIds.ServerImportPuttySessions, "Import PuTTY saved sessions", "Import", ImportPuttySessions)
        {
            Description = "Read the registered PuTTY connection source and atomically " +
                "add or refresh saved profiles.",
            Keywords = "saved sessions registry connection source inventory",
            ChangesPersistedState = true,
        });
        registry.Register(new(ShellCommandIds.ServerImportKittySessions, "Import KiTTY saved sessions", "Import", ImportKittySessionsCommand)
        {
            Description = "Read the registered KiTTY connection source and atomically " +
                "add or refresh saved profiles.",
            Keywords = "saved sessions registry connection source inventory",
            ChangesPersistedState = true,
        });
    }

    private void RegisterSessionCommands(ShellCommandRegistry registry)
    {
        const string twoSessions = "Open at least two sessions first.";
        registry.Register(new(ShellCommandIds.SessionAttach, "Attach standalone terminal window", "Session", AttachTerminalWindow)
        {
            Description = "Choose a standalone PuTTY or KiTTY window to host.",
            Keywords = "orphan external putty kitty",
            Glyph = "",
        });
        registry.Register(new(ShellCommandIds.SessionNext, "Select next session", "Session", () => CycleSession(1))
        {
            Description = "Select the next open terminal tab.",
            Keywords = "tab cycle forward",
            Glyph = "",
            Hotkey = HotkeyAction.NextSession,
            IsAvailable = () => Sessions.Count > 1,
            UnavailableReason = twoSessions,
            ChangesPersistedState = true,
        });
        registry.Register(new(ShellCommandIds.SessionPrevious, "Select previous session", "Session", () => CycleSession(-1))
        {
            Description = "Select the previous open terminal tab.",
            Keywords = "tab cycle backward",
            Glyph = "",
            Hotkey = HotkeyAction.PreviousSession,
            IsAvailable = () => Sessions.Count > 1,
            UnavailableReason = twoSessions,
            ChangesPersistedState = true,
        });
        registry.Register(new(ShellCommandIds.SessionFocusTerminal, "Toggle application / terminal focus", "Session", ToggleTerminalFocus)
        {
            Description = "Switch keyboard focus between the application and selected terminal.",
            Keywords = "console keyboard",
            Glyph = "",
            Hotkey = HotkeyAction.FocusTerminal,
            IsAvailable = () => SessionAvailability.CanFocusTerminal,
            UnavailableReason = "Select a running attached terminal first.",
        });
        registry.Register(new(ShellCommandIds.SessionDuplicate, "Duplicate selected session", "Session", DuplicateSelectedSession)
        {
            Description = "Open another terminal from the selected session profile.",
            Keywords = "copy clone tab",
            Glyph = "",
            Hotkey = HotkeyAction.DuplicateSession,
            IsAvailable = () => SessionAvailability.CanDuplicate,
            UnavailableReason = "Select a session that can be launched again.",
            ChangesPersistedState = true,
        });
        registry.Register(new(ShellCommandIds.SessionRename, "Rename selected tab", "Session", RenameSelectedSession)
        {
            Description = "Change only the selected open tab title.",
            Keywords = "title label",
            Glyph = "",
            IsAvailable = () => SessionAvailability.CanRename,
            UnavailableReason = "Select an open session first.",
            ChangesPersistedState = true,
        });
        registry.Register(new(ShellCommandIds.SessionReconnect, "Reconnect selected session", "Session", ReconnectSelectedSession)
        {
            Description = "Restart the selected terminal connection.",
            Keywords = "retry relaunch",
            Glyph = "",
            Hotkey = HotkeyAction.ReconnectSession,
            IsAvailable = () => SessionAvailability.CanReconnect,
            UnavailableReason = "Select a session that supports reconnecting.",
        });
        registry.Register(new(ShellCommandIds.SessionNativeMenu, "Open terminal system menu", "Session", ShowSelectedSystemMenu)
        {
            Description = "Open the selected terminal's native system menu.",
            Keywords = "putty window menu",
            Glyph = "",
            IsAvailable = () => SessionAvailability.CanShowNativeMenu,
            UnavailableReason = "Select a running terminal with a native menu.",
        });
        registry.Register(new(ShellCommandIds.SessionTerminalSettings, "Change terminal settings", "Session", OpenSelectedTerminalSettings)
        {
            Description = "Open the selected terminal's native settings dialog.",
            Keywords = "putty reconfiguration appearance font colour",
            Glyph = "",
            IsAvailable = () => SessionAvailability.CanChangeNativeSettings,
            UnavailableReason = "Select a running terminal that exposes settings.",
        });
        registry.Register(new(ShellCommandIds.SessionDetach, "Detach selected session", "Session", DetachSelectedSession)
        {
            Description = "Return the selected terminal to a standalone window.",
            Keywords = "unhost external window",
            Glyph = "",
            IsAvailable = () => SessionAvailability.CanDetach,
            UnavailableReason = "Select an attached terminal that can be detached.",
            ChangesPersistedState = true,
        });
        registry.Register(new(ShellCommandIds.SessionSendScript, "Open Send script", "Session", OpenSendScript)
        {
            Description = "Send a bounded script to selected terminal sessions.",
            Keywords = "automation broadcast text",
            Glyph = "",
            Hotkey = HotkeyAction.SendScript,
            IsAvailable = () => Sessions.Count > 0,
            UnavailableReason = "Open at least one session first.",
        });
        registry.Register(new(ShellCommandIds.SessionClose, "Close selected session", "Session", CloseSelectedSession)
        {
            Description = "Close the selected tab and its owned terminal.",
            Keywords = "disconnect remove tab",
            Glyph = "",
            Hotkey = HotkeyAction.CloseSession,
            IsAvailable = () => HasSelectedSession,
            UnavailableReason = "Select an open session first.",
            ChangesPersistedState = true,
            RequiresConfirmation = true,
        });
    }

    private void RegisterToolsAndViewCommands(ShellCommandRegistry registry)
    {
        registry.Register(new(ShellCommandIds.ToolsPuttyConfiguration, "Open PuTTY configuration", "Tools", OpenPuttyConfiguration)
        {
            Description = "Open the configured PuTTY client without connecting.",
            Keywords = "settings native client",
            Glyph = "",
        });
        registry.Register(new(ShellCommandIds.ToolsHotkeys, "Configure application hotkeys", "Tools", OpenHotkeySettings)
        {
            Description = "Edit foreground-scoped application shortcuts.",
            Keywords = "keyboard shortcuts keys",
            Glyph = "",
            ChangesPersistedState = true,
        });
        registry.Register(new(ShellCommandIds.ToolsAppearance, "Open appearance settings", "Tools", OpenAppearanceSettings)
        {
            Description = "Choose the shell theme and visible interface surfaces.",
            Keywords = "theme light dark system custom sidebar toolbar menu",
            Glyph = "",
            Gesture = "Ctrl+Shift+,",
            ChangesPersistedState = true,
        });
        registry.Register(new(ShellCommandIds.ToolsToolbarActions, "Configure toolbar actions", "Tools", OpenToolbarSettings)
        {
            Description = "Choose and arrange commands shown on the toolbar.",
            Keywords = "customize buttons order actions",
            Glyph = "",
            ChangesPersistedState = true,
        });
        registry.Register(new(ShellCommandIds.ToolsSettings, "Open application settings", "Tools", OpenSettings)
        {
            Description = "Configure terminal paths, restore behavior, and limits.",
            Keywords = "preferences options putty kitty",
            Glyph = "",
            ChangesPersistedState = true,
        });
        registry.Register(new(ShellCommandIds.ViewToggleSidebar, "Show or hide server tree", "View", ToggleServerTree)
        {
            Description = "Toggle the saved server-tree sidebar.",
            Keywords = "sidebar navigation",
            Glyph = "",
            Hotkey = HotkeyAction.ToggleServerTree,
            ChangesPersistedState = true,
        });
        RegisterLayout(ShellCommandIds.ViewLayoutTabbed, "Use tabbed terminal layout", "Show one selected terminal at a time.", "single tabs", "", TerminalLayoutMode.Single);
        RegisterLayout(ShellCommandIds.ViewLayoutGrid, "Use grid terminal layout", "Tile open terminals in a balanced grid.", "tile panes", "", TerminalLayoutMode.Grid);
        RegisterLayout(ShellCommandIds.ViewLayoutColumns, "Use column terminal layout", "Tile open terminals in columns.", "vertical tile panes", "", TerminalLayoutMode.Columns);
        RegisterLayout(ShellCommandIds.ViewLayoutRows, "Use row terminal layout", "Tile open terminals in rows.", "horizontal tile panes", "", TerminalLayoutMode.Rows);
        RegisterLayout(ShellCommandIds.ViewLayoutDocked, "Use docked terminal layout", "Arrange terminals in persistent nested docked panes.", "split panes tree", "", TerminalLayoutMode.Docked);
        registry.Register(new(ShellCommandIds.ViewLayoutResetDocked, "Reset docked terminal layout", "View", ResetDockedLayout)
        {
            Description = "Rebuild balanced docked panes from the current tab order.",
            Keywords = "repair panes split",
            Glyph = "",
            IsAvailable = () => Sessions.Count > 0,
            UnavailableReason = "Open at least one session first.",
            ChangesPersistedState = true,
        });
        registry.Register(new(ShellCommandIds.HelpAbout, "About NMT PuTTY", "Help", ShowAbout)
        {
            Description = "Show application version and project information.",
            Keywords = "version license",
            Glyph = "",
        });

        void RegisterLayout(string id, string name, string description, string keywords, string glyph, TerminalLayoutMode layout) =>
            registry.Register(new(id, name, "View", () => SetTerminalLayout(layout))
            {
                Description = description,
                Keywords = keywords,
                Glyph = glyph,
                ChangesPersistedState = true,
            });
    }

    private void RegisterTerminalChromeCommands(ShellCommandRegistry registry)
    {
        registry.Register(new(ShellCommandIds.ViewToggleSendBar, "Show send bar", "View", ToggleSendBar)
        {
            DynamicDisplayName = () => _document.ShellPreferences.ShowSendBar
                ? "Hide send bar"
                : "Show send bar",
            Description = "Show or hide the Quick Send bar below the terminals.",
            Keywords = "quick send keys broadcast text command bar",
            Glyph = "",
            Hotkey = HotkeyAction.FocusQuickSend,
            ChangesPersistedState = true,
        });
        registry.Register(new(ShellCommandIds.ViewStartPage, "Open Start page", "View", ShowStartPage)
        {
            Description = "Show the Start page with recent connections.",
            Keywords = "home welcome recent history getting started",
            Hotkey = HotkeyAction.StartPage,
        });
        registry.Register(new(ShellCommandIds.SessionFind, "Find open session", "Session", FindOpenSession)
        {
            Description = "Search the open terminal sessions and switch to one.",
            Keywords = "search switch filter tabs pane",
            Hotkey = HotkeyAction.FindSession,
            ChangesPersistedState = true,
        });
    }

    // Commands reached from menus, buttons and hotkeys that the palette and
    // toolbar have never listed.
    private void RegisterAuxiliaryCommands(ShellCommandRegistry registry)
    {
        Auxiliary(ShellAuxiliaryCommandIds.CommandPalette, "Open command palette", "Tools", ShowCommandPalette);
        Auxiliary(ShellAuxiliaryCommandIds.Exit, "Exit", "Server", ExitApplication);
        Auxiliary(ShellAuxiliaryCommandIds.ServerDuplicate, "Duplicate selected server or folder", "Server", DuplicateSelectedTreeItem);
        Auxiliary(ShellAuxiliaryCommandIds.ServerProperties, "Server properties", "Server", ShowServerProperties);
        Auxiliary(ShellAuxiliaryCommandIds.ServerCopy, "Copy selected tree items", "Server", CopyTreeItem);
        Auxiliary(ShellAuxiliaryCommandIds.ServerPaste, "Paste tree items", "Server", PasteTreeItem);
        Auxiliary(ShellAuxiliaryCommandIds.ServerUpdateChecked, "Update checked servers", "Server", UpdateCheckedServers,
            () => Shell.ServerTree.CanUpdateCheckedServers);
        Auxiliary(ShellAuxiliaryCommandIds.ServerImportTree, "Import NMT PuTTY server tree", "Import", ImportTree);
        Auxiliary(ShellAuxiliaryCommandIds.ServerExportTree, "Export server tree", "Import", ExportTree);
        Auxiliary(ShellAuxiliaryCommandIds.ViewToggleSessionsPane, "Show or hide open sessions", "View", ToggleSessionsPane);
        Auxiliary(ShellAuxiliaryCommandIds.ViewFocusServerTree, "Focus server tree", "View", FocusServerTree);
        Auxiliary(ShellAuxiliaryCommandIds.ViewToggleToolbar, "Show or hide toolbar", "View", ToggleToolbar);
        Auxiliary(ShellAuxiliaryCommandIds.ViewHideSendBar, "Hide send bar", "View", HideSendBar);
        Auxiliary(ShellAuxiliaryCommandIds.SessionMoveEarlier, "Move tab left", "Session", MoveSelectedSessionEarlier,
            () => SessionAvailability.CanMoveEarlier);
        Auxiliary(ShellAuxiliaryCommandIds.SessionMoveLater, "Move tab right", "Session", MoveSelectedSessionLater,
            () => SessionAvailability.CanMoveLater);
        Auxiliary(ShellAuxiliaryCommandIds.SessionTerminalMenu, "Open terminal menu at the terminal", "Session", ShowFocusedTerminalMenu);
        Auxiliary(ShellAuxiliaryCommandIds.SessionFocusQuickSend, "Focus Quick Send", "Session", FocusQuickSend);
        Auxiliary(ShellAuxiliaryCommandIds.SessionSendCredential, "Send credential", "Session", SendCredential,
            () => SessionAvailability.CanSendCredential);
        Auxiliary(ShellAuxiliaryCommandIds.SessionSendStoredCredential, "Send stored credential", "Session", SendStoredCredential,
            () => SessionAvailability.CanSendCredential);
        Auxiliary(ShellAuxiliaryCommandIds.SessionForgetStoredCredential, "Forget stored credential", "Session", ForgetStoredCredential,
            () => SessionAvailability.CanForgetCredential);
        Auxiliary(ShellAuxiliaryCommandIds.StartResumeSessions, "Return to terminals", "View", ResumeSessions);
        Auxiliary(ShellAuxiliaryCommandIds.StartClearRecent, "Clear recent connections", "View", ClearRecentConnections);
        Auxiliary(ShellAuxiliaryCommandIds.HelpGettingStarted, "Getting started", "Help", ShowGettingStarted);
        Auxiliary(ShellAuxiliaryCommandIds.HelpFrequentlyAskedQuestions, "Frequently asked questions", "Help", ShowFrequentlyAskedQuestions);
        Auxiliary(ShellAuxiliaryCommandIds.HelpScriptReference, "Script commands and keys", "Help", ShowScriptReference);
        Auxiliary(ShellAuxiliaryCommandIds.HelpCheckUpdates, "Check for updates", "Help", CheckForUpdates);

        void Auxiliary(string id, string name, string category, Action execute, Func<bool>? isAvailable = null) =>
            registry.Register(new(id, name, category, execute)
            {
                IsListed = false,
                IsAvailable = isAvailable,
            });
    }

    private void ToggleSendBar() =>
        BackgroundTaskObserver.Observe(ToggleSendBarAsync(), Dispatcher, "Toggle the Send bar");

    private void HideSendBar() =>
        BackgroundTaskObserver.Observe(SetSendBarVisibleAsync(false), Dispatcher, "Hide the Send bar");

    private void ShowFocusedTerminalMenu()
    {
        if (SessionStrip.SelectedItem is TerminalSessionViewModel selected && IsTerminalFocused())
        {
            var point = selected.Host.View.PointToScreen(new Point(24, 24));
            ShowPuttySystemMenu(selected, new NativeMenuAnchor((int)point.X, (int)point.Y));
        }
    }
}
