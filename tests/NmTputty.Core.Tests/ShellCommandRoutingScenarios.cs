using System.Reflection;
using NmTputty.Core.Commands;
using NmTputty.Core.Models;
using NmTputty.Core.Services;

namespace NmTputty.Core.Tests;

/// <summary>
/// Platform-neutral rules behind the shell command registry and the logic
/// extracted from the main window: hotkey routing, toolbar presentation,
/// session cycling, unique naming and Quick connect validation.
/// </summary>
internal static class ShellCommandRoutingScenarios
{
    public static void RunAll()
    {
        HotkeysRouteToStableCommands();
        ToolbarPresentationIsStable();
        SessionCyclingWraps();
        UniqueNamesAvoidSiblings();
        QuickConnectValidates();
    }

    private static void HotkeysRouteToStableCommands()
    {
        var listed = ConstantIds(typeof(ShellCommandIds));
        var auxiliary = ConstantIds(typeof(ShellAuxiliaryCommandIds));
        True(listed.Concat(auxiliary).All(ToolbarCommandPreferences.IsStableIdentifier) &&
             listed.Concat(auxiliary).Distinct(StringComparer.Ordinal).Count() == listed.Length + auxiliary.Length,
            "Shell command IDs are not unique stable identifiers.");
        var routes = Enum.GetValues<HotkeyAction>()
            .Select(action => (action, id: HotkeyCommandRouting.CommandIdFor(action)))
            .ToArray();
        True(routes.All(route => listed.Contains(route.id) || auxiliary.Contains(route.id)),
            "A hotkey routes to an unknown command ID.");
        True(routes.Select(route => route.id).Distinct().Count() == routes.Length,
            "Two hotkeys route to the same command.");
        True(HotkeyCommandRouting.CommandIdFor(HotkeyAction.ServerProperties) == ShellCommandIds.ServerEdit &&
             HotkeyCommandRouting.CommandIdFor(HotkeyAction.ConnectSelected) == ShellCommandIds.ServerConnect &&
             HotkeyCommandRouting.CommandIdFor(HotkeyAction.FindSession) == ShellCommandIds.SessionFind,
            "Hotkeys no longer run the same commands as their menu items.");
        True(Throws<ArgumentOutOfRangeException>(() => HotkeyCommandRouting.CommandIdFor((HotkeyAction)999)),
            "An undefined hotkey action was routed.");
    }

    private static void ToolbarPresentationIsStable()
    {
        True(ToolbarCommandPresentation.AutomationIdFor(ShellCommandIds.ServerConnect) == "ConnectSelectedButton" &&
             ToolbarCommandPresentation.AutomationIdFor(ShellCommandIds.ServerAdd) == "AddServerButton" &&
             ToolbarCommandPresentation.AutomationIdFor(ShellCommandIds.ServerEdit) == "EditTreeItemButton" &&
             ToolbarCommandPresentation.AutomationIdFor(ShellCommandIds.ServerDelete) == "DeleteTreeItemButton" &&
             ToolbarCommandPresentation.AutomationIdFor(ShellCommandIds.SessionSendScript) == "SendScriptAccessButton" &&
             ToolbarCommandPresentation.AutomationIdFor(ShellCommandIds.SessionAttach) == "AttachPuttyWindowAccessButton" &&
             ToolbarCommandPresentation.AutomationIdFor(ShellCommandIds.HelpAbout) == "ToolbarCommandButton.help.about",
            "Toolbar automation identifiers changed.");
        var unavailable = new ShellCommandDescriptor("server.edit", "Edit", "Server", "Edit the item.", shortcut: "F2",
            isAvailable: false, unavailableReason: "Select an item first.");
        var available = new ShellCommandDescriptor("server.add", "Add", "Server", "Add an item.");
        True(ToolbarCommandPresentation.HelpTextFor(unavailable) == "Edit the item. Select an item first." &&
             ToolbarCommandPresentation.HelpTextFor(available) == "Add an item." &&
             ToolbarCommandPresentation.ToolTipFor(unavailable) == "Edit (F2)" &&
             ToolbarCommandPresentation.ToolTipFor(available) == "Add",
            "Toolbar help text or tooltips no longer explain availability and shortcuts.");
    }

    private static void SessionCyclingWraps()
    {
        True(SessionNavigation.Cycle(0, -1, 1) is null &&
             SessionNavigation.Cycle(3, 2, 1) == 0 &&
             SessionNavigation.Cycle(3, 0, -1) == 2 &&
             SessionNavigation.Cycle(3, -1, 1) == 1 &&
             SessionNavigation.Cycle(3, -1, -1) == 2 &&
             SessionNavigation.Cycle(1, 0, 1) == 0,
            "Session cycling did not wrap, or mishandled a missing selection.");
    }

    private static void UniqueNamesAvoidSiblings()
    {
        var parent = Guid.NewGuid();
        var folders = new[]
        {
            new ConnectionFolder { Name = "Group", ParentId = parent },
            new ConnectionFolder { Name = "group 2", ParentId = parent },
            new ConnectionFolder { Name = "Other", ParentId = null },
        };
        var profiles = new[] { new ConnectionProfile { Name = "Web" }, new ConnectionProfile { Name = "WEB 2" } };
        True(WorkspaceNaming.UniqueProfileName(profiles, "web") == "web 3" &&
             WorkspaceNaming.UniqueProfileName(profiles, "Db") == "Db" &&
             WorkspaceNaming.UniqueFolderName(folders, "Group", parent) == "Group 3" &&
             WorkspaceNaming.UniqueFolderName(folders, "Group", null) == "Group" &&
             WorkspaceNaming.UniqueFolderName(folders, "other", null) == "other 2",
            "Unique names collided with siblings or ignored the parent folder.");
    }

    private static void QuickConnectValidates()
    {
        True(QuickConnectRequest.TryCreate("  ", "22", "", ConnectionProtocol.Ssh, out var none) ==
                QuickConnectValidation.MissingHost && none is null,
            "Quick connect accepted an empty host.");
        True(new[] { "0", "65536", "-1", "22a", " 22" }.All(port =>
                QuickConnectRequest.TryCreate("host", port, "", ConnectionProtocol.Ssh, out _) ==
                QuickConnectValidation.InvalidPort),
            "Quick connect accepted an invalid port.");
        True(QuickConnectRequest.TryCreate(" host.test ", "", " user ", ConnectionProtocol.Telnet, out var profile) ==
                QuickConnectValidation.Valid &&
             profile is { Name: "host.test", Host: "host.test", Port: null, Username: "user", Protocol: ConnectionProtocol.Telnet },
            "Quick connect did not build a trimmed unsaved profile.");
        True(QuickConnectRequest.TryCreate("h", "65535", null, ConnectionProtocol.Ssh, out var maxPort) ==
                QuickConnectValidation.Valid && maxPort!.Port == 65535 && maxPort.Username.Length == 0,
            "Quick connect rejected the highest port.");
        True(QuickConnectRequest.DefaultPortText(ConnectionProtocol.Ssh) == "22" &&
             QuickConnectRequest.DefaultPortText(ConnectionProtocol.Telnet) == "23" &&
             QuickConnectRequest.DefaultPortText(ConnectionProtocol.Rlogin) == "513" &&
             QuickConnectRequest.DefaultPortText(ConnectionProtocol.Raw) == string.Empty &&
             QuickConnectRequest.DefaultPortText(ConnectionProtocol.Serial) == string.Empty &&
             QuickConnectRequest.DefaultPortText((ConnectionProtocol)99) is null,
            "Quick connect protocol default ports changed.");
    }

    private static string[] ConstantIds(Type type) => type
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Where(field => field.IsLiteral && field.FieldType == typeof(string))
        .Select(field => (string)field.GetRawConstantValue()!)
        .ToArray();

    private static bool Throws<TException>(Action action)
        where TException : Exception
    {
        try
        {
            action();
            return false;
        }
        catch (TException)
        {
            return true;
        }
    }

    private static void True(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
