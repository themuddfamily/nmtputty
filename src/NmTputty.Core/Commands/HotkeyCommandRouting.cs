using NmTputty.Core.Models;

namespace NmTputty.Core.Commands;

/// <summary>
/// Maps every configurable application hotkey to the shell command it runs,
/// so hotkeys execute through the same command registry as menus, the
/// toolbar and the command palette.
/// </summary>
public static class HotkeyCommandRouting
{
    public static string CommandIdFor(HotkeyAction action)
    {
        return action switch
        {
            HotkeyAction.CommandPalette => ShellAuxiliaryCommandIds.CommandPalette,
            HotkeyAction.NextSession => ShellCommandIds.SessionNext,
            HotkeyAction.PreviousSession => ShellCommandIds.SessionPrevious,
            HotkeyAction.FocusQuickConnect => ShellCommandIds.ServerQuickConnectFocus,
            HotkeyAction.FocusServerTree => ShellAuxiliaryCommandIds.ViewFocusServerTree,
            HotkeyAction.FocusTerminal => ShellCommandIds.SessionFocusTerminal,
            HotkeyAction.CloseSession => ShellCommandIds.SessionClose,
            HotkeyAction.ReconnectSession => ShellCommandIds.SessionReconnect,
            HotkeyAction.ToggleServerTree => ShellCommandIds.ViewToggleSidebar,
            HotkeyAction.SendScript => ShellCommandIds.SessionSendScript,
            HotkeyAction.DuplicateSession => ShellCommandIds.SessionDuplicate,
            HotkeyAction.ConnectChecked => ShellCommandIds.ServerConnectChecked,
            HotkeyAction.NewServer => ShellCommandIds.ServerAdd,
            HotkeyAction.NewFolder => ShellCommandIds.ServerFolderAdd,
            HotkeyAction.ServerProperties => ShellCommandIds.ServerEdit,
            HotkeyAction.DuplicateServer => ShellAuxiliaryCommandIds.ServerDuplicate,
            HotkeyAction.RenameSession => ShellCommandIds.SessionRename,
            HotkeyAction.AttachWindows => ShellCommandIds.SessionAttach,
            HotkeyAction.DetachSession => ShellCommandIds.SessionDetach,
            HotkeyAction.TerminalSettings => ShellCommandIds.SessionTerminalSettings,
            HotkeyAction.TerminalMenu => ShellAuxiliaryCommandIds.SessionTerminalMenu,
            HotkeyAction.FindSession => ShellCommandIds.SessionFind,
            HotkeyAction.FocusQuickSend => ShellAuxiliaryCommandIds.SessionFocusQuickSend,
            HotkeyAction.ToggleToolbar => ShellAuxiliaryCommandIds.ViewToggleToolbar,
            HotkeyAction.StartPage => ShellCommandIds.ViewStartPage,
            HotkeyAction.Settings => ShellCommandIds.ToolsSettings,
            HotkeyAction.Help => ShellAuxiliaryCommandIds.HelpGettingStarted,
            HotkeyAction.ConnectSelected => ShellCommandIds.ServerConnect,
            HotkeyAction.DeleteServers => ShellCommandIds.ServerDelete,
            HotkeyAction.ImportTree => ShellAuxiliaryCommandIds.ServerImportTree,
            HotkeyAction.ExportTree => ShellAuxiliaryCommandIds.ServerExportTree,
            HotkeyAction.UpdateCheckedServers => ShellAuxiliaryCommandIds.ServerUpdateChecked,
            HotkeyAction.ToggleSessionsPane => ShellAuxiliaryCommandIds.ViewToggleSessionsPane,
            _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
        };
    }
}
