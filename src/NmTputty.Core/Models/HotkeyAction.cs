namespace NmTputty.Core.Models;

public enum HotkeyAction
{
    CommandPalette,
    NextSession,
    PreviousSession,
    FocusQuickConnect,
    FocusServerTree,
    FocusTerminal,
    CloseSession,
    ReconnectSession,
    ToggleServerTree,
    SendScript,
    DuplicateSession,
    ConnectChecked,
    NewServer,
    NewFolder,
    ServerProperties,
    DuplicateServer,
    RenameSession,
    AttachWindows,
    DetachSession,
    TerminalSettings,
    TerminalMenu,
    FindSession,
    FocusQuickSend,
    ToggleToolbar,
    StartPage,
    Settings,
    Help,
    ConnectSelected,
    DeleteServers,
    ImportTree,
    ExportTree,
    UpdateCheckedServers,
    ToggleSessionsPane
}

[Flags]
public enum HotkeyModifiers
{
    None = 0,
    Control = 1,
    Alt = 2,
    Shift = 4,
    Windows = 8
}

public readonly record struct HotkeyGesture(HotkeyModifiers Modifiers, string Key)
{
    public override string ToString()
    {
        var parts = new List<string>(5);
        if (Modifiers.HasFlag(HotkeyModifiers.Control))
        {
            parts.Add("Ctrl");
        }

        if (Modifiers.HasFlag(HotkeyModifiers.Alt))
        {
            parts.Add("Alt");
        }

        if (Modifiers.HasFlag(HotkeyModifiers.Shift))
        {
            parts.Add("Shift");
        }

        if (Modifiers.HasFlag(HotkeyModifiers.Windows))
        {
            parts.Add("Win");
        }

        parts.Add(Key);
        return string.Join("+", parts);
    }
}
