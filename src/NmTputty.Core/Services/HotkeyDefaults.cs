using NmTputty.Core.Models;

namespace NmTputty.Core.Services;

public static class HotkeyDefaults
{
    public static Dictionary<HotkeyAction, string> Create()
    {
        return new Dictionary<HotkeyAction, string>
        {
            [HotkeyAction.CommandPalette] = "Ctrl+Shift+P",
            [HotkeyAction.NextSession] = "Ctrl+Tab",
            [HotkeyAction.PreviousSession] = "Ctrl+Shift+Tab",
            [HotkeyAction.FocusQuickConnect] = "Ctrl+T",
            [HotkeyAction.FocusServerTree] = "Ctrl+Shift+E",
            [HotkeyAction.FocusTerminal] = "Ctrl+OemTilde",
            [HotkeyAction.CloseSession] = "Ctrl+W",
            [HotkeyAction.ReconnectSession] = "F5",
            [HotkeyAction.ToggleServerTree] = "Ctrl+B",
            [HotkeyAction.SendScript] = "Ctrl+Shift+S",
            [HotkeyAction.DuplicateSession] = "Ctrl+Shift+D",
            [HotkeyAction.ConnectChecked] = "Ctrl+Enter"
        };
    }
}
