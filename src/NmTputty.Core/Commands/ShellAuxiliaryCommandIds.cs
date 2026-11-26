namespace NmTputty.Core.Commands;

/// <summary>
/// Stable identifiers for shell commands that route through the same command
/// registry as <see cref="ShellCommandIds"/> (menus, hotkeys, keyboard
/// shortcuts and buttons) but are deliberately not listed in the command
/// palette or offered as configurable toolbar actions.
/// </summary>
public static class ShellAuxiliaryCommandIds
{
    public const string CommandPalette = "shell.command-palette";
    public const string Exit = "shell.exit";
    public const string ServerDuplicate = "server.duplicate";
    public const string ServerProperties = "server.properties";
    public const string ServerCopy = "server.copy";
    public const string ServerPaste = "server.paste";
    public const string ServerUpdateChecked = "server.update-checked";
    public const string ServerImportTree = "server.import-tree";
    public const string ServerExportTree = "server.export-tree";
    public const string ViewToggleSessionsPane = "view.toggle-sessions-pane";
    public const string ViewFocusServerTree = "view.focus-server-tree";
    public const string ViewToggleToolbar = "view.toggle-toolbar";
    public const string ViewHideSendBar = "view.hide-send-bar";
    public const string SessionMoveEarlier = "session.move-earlier";
    public const string SessionMoveLater = "session.move-later";
    public const string SessionTerminalMenu = "session.terminal-menu";
    public const string SessionFocusQuickSend = "session.focus-quick-send";
    public const string SessionSendCredential = "session.send-credential";
    public const string SessionSendStoredCredential =
        "session.send-stored-credential";
    public const string SessionForgetStoredCredential =
        "session.forget-stored-credential";
    public const string StartResumeSessions = "start.resume-sessions";
    public const string StartClearRecent = "start.clear-recent";
    public const string HelpGettingStarted = "help.getting-started";
    public const string HelpFrequentlyAskedQuestions = "help.faq";
    public const string HelpScriptReference = "help.script-reference";
    public const string HelpCheckUpdates = "help.check-updates";
}
