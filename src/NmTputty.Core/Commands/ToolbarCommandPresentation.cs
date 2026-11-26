namespace NmTputty.Core.Commands;

/// <summary>
/// Stable presentation metadata for configured toolbar actions. The legacy
/// six default actions keep the automation identifiers they shipped with;
/// every other command gets an identifier derived from its stable ID.
/// </summary>
public static class ToolbarCommandPresentation
{
    /// <summary>Glyph shown for a known command that declares none.</summary>
    public const string DefaultGlyph = "";

    /// <summary>Glyph shown for a saved ID that is no longer installed.</summary>
    public const string UnknownCommandGlyph = "?";

    public static string AutomationIdFor(string commandId)
    {
        ArgumentNullException.ThrowIfNull(commandId);
        return commandId switch
        {
            ShellCommandIds.ServerConnect => "ConnectSelectedButton",
            ShellCommandIds.ServerAdd => "AddServerButton",
            ShellCommandIds.ServerEdit => "EditTreeItemButton",
            ShellCommandIds.ServerDelete => "DeleteTreeItemButton",
            ShellCommandIds.SessionSendScript => "SendScriptAccessButton",
            ShellCommandIds.SessionAttach => "AttachPuttyWindowAccessButton",
            _ => $"ToolbarCommandButton.{commandId}",
        };
    }

    /// <summary>
    /// Help text for a toolbar button: the description, followed by the
    /// reason when the command is currently unavailable.
    /// </summary>
    public static string HelpTextFor(ShellCommandDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        return descriptor.IsAvailable ||
            string.IsNullOrWhiteSpace(descriptor.UnavailableReason)
            ? descriptor.Description
            : $"{descriptor.Description} {descriptor.UnavailableReason}";
    }

    /// <summary>Tooltip for a toolbar button: the name plus its shortcut.</summary>
    public static string ToolTipFor(ShellCommandDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        return string.IsNullOrWhiteSpace(descriptor.Shortcut)
            ? descriptor.DisplayName
            : $"{descriptor.DisplayName} ({descriptor.Shortcut})";
    }
}
