namespace NmTputty.Core.Models;

/// <summary>
/// Describes which connection settings PuTTY honours for each protocol.
/// </summary>
public static class ConnectionProtocolTraits
{
    /// <summary>
    /// The port PuTTY uses when none is given, or null when the protocol has
    /// no conventional port (Raw) or no network port at all (Serial).
    /// </summary>
    public static int? DefaultPort(ConnectionProtocol protocol) =>
        protocol switch
        {
            ConnectionProtocol.Ssh => 22,
            ConnectionProtocol.Telnet => 23,
            ConnectionProtocol.Rlogin => 513,
            ConnectionProtocol.Raw => null,
            ConnectionProtocol.Serial => null,
            _ => throw new ArgumentOutOfRangeException(nameof(protocol), protocol, null),
        };

    /// <summary>Serial lines have no network port; PuTTY ignores <c>-P</c>.</summary>
    public static bool UsesNetworkPort(ConnectionProtocol protocol) =>
        protocol != ConnectionProtocol.Serial;

    /// <summary>
    /// Only SSH, Telnet and Rlogin send a login name; PuTTY ignores <c>-l</c>
    /// for Raw and Serial connections.
    /// </summary>
    public static bool UsesUsername(ConnectionProtocol protocol) =>
        protocol is ConnectionProtocol.Ssh or
            ConnectionProtocol.Telnet or
            ConnectionProtocol.Rlogin;
}
