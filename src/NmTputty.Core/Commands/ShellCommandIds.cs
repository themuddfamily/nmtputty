namespace NmTputty.Core.Commands;

public static class ShellCommandIds
{
    public const string ServerAdd = "server.add";
    public const string ServerFolderAdd = "server.folder.add";
    public const string ServerEdit = "server.edit";
    public const string ServerConnect = "server.connect";
    public const string ServerConnectChecked = "server.connect-checked";
    public const string ServerQuickConnectFocus = "server.quick-connect.focus";
    public const string ServerMove = "server.move";
    public const string ServerDelete = "server.delete";
    public const string ServerImportPuttySessions =
        "server.import-putty-sessions";
    public const string ServerImportKittySessions =
        "server.import-kitty-sessions";
    public const string SessionAttach = "session.attach";
    public const string SessionNext = "session.next";
    public const string SessionPrevious = "session.previous";
    public const string SessionFocusTerminal = "session.focus-terminal";
    public const string SessionDuplicate = "session.duplicate";
    public const string SessionRename = "session.rename";
    public const string SessionReconnect = "session.reconnect";
    public const string SessionNativeMenu = "session.native-menu";
    public const string SessionTerminalSettings =
        "session.terminal-settings";
    public const string SessionDetach = "session.detach";
    public const string SessionSendScript = "session.send-script";
    public const string SessionClose = "session.close";
    public const string ToolsPuttyConfiguration =
        "tools.putty-configuration";
    public const string ToolsHotkeys = "tools.hotkeys";
    public const string ToolsAppearance = "tools.appearance";
    public const string ToolsToolbarActions = "tools.toolbar-actions";
    public const string ToolsSettings = "tools.settings";
    public const string ViewToggleSidebar = "view.toggle-sidebar";
    public const string ViewLayoutTabbed = "view.layout.tabbed";
    public const string ViewLayoutGrid = "view.layout.grid";
    public const string ViewLayoutColumns = "view.layout.columns";
    public const string ViewLayoutRows = "view.layout.rows";
    public const string ViewLayoutDocked = "view.layout.docked";
    public const string ViewLayoutResetDocked =
        "view.layout.reset-docked";
    public const string HelpAbout = "help.about";

    // Terminal-area chrome: the send bar and start page.
    public const string ViewToggleSendBar = "view.toggle-send-bar";
    public const string ViewStartPage = "view.start-page";
    public const string SessionFind = "session.find";
}

public static class ToolbarCommandDefaults
{
    public static IReadOnlyList<string> Create()
    {
        return
        [
            ShellCommandIds.ServerConnect,
            ShellCommandIds.ServerAdd,
            ShellCommandIds.ServerEdit,
            ShellCommandIds.ServerDelete,
            ShellCommandIds.SessionSendScript,
            ShellCommandIds.SessionAttach,
        ];
    }
}
