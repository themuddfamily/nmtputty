using System.Globalization;
using NmTputty.Core.Models;

namespace NmTputty.App.Views;

/// <summary>
/// How the server editor presents the endpoint fields for a protocol.
/// </summary>
internal sealed record ProfileProtocolLayout(
    string HostLabel,
    string HostToolTip,
    string ProtocolLabel,
    string MissingEndpointMessage,
    bool ShowsPort,
    bool ShowsUsername,
    bool ShowsSerialHint)
{
    public static ProfileProtocolLayout For(ConnectionProtocol protocol) =>
        protocol == ConnectionProtocol.Serial
            ? new(
                "S_erial line",
                "Serial line, for example COM1",
                "P_rotocol",
                "Enter a serial line or a saved PuTTY session.",
                ShowsPort: false,
                ShowsUsername: false,
                ShowsSerialHint: true)
            : new(
                "_Host",
                "Hostname or IP address",
                "P_rotocol and port",
                "Enter a host or a saved PuTTY session.",
                ShowsPort: true,
                ShowsUsername: ConnectionProtocolTraits.UsesUsername(protocol),
                ShowsSerialHint: false);

    /// <summary>
    /// Returns the port text to show after a protocol change. A blank port or
    /// the previous protocol's default counts as untouched and follows the new
    /// protocol's default; any other value was chosen by the user and is kept.
    /// </summary>
    public static string NextPortText(
        ConnectionProtocol previous,
        ConnectionProtocol next,
        string currentText)
    {
        var trimmed = currentText.Trim();
        var untouched = trimmed.Length == 0 ||
            trimmed == FormatPort(ConnectionProtocolTraits.DefaultPort(previous));
        return untouched
            ? FormatPort(ConnectionProtocolTraits.DefaultPort(next))
            : currentText;
    }

    private static string FormatPort(int? port) =>
        port?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
}
