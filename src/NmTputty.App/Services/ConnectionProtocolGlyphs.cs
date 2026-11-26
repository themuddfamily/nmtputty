using NmTputty.Core.Models;

namespace NmTputty.App.Services;

/// <summary>
/// Segoe Fluent Icons / MDL2 glyphs shared by the server tree and session tabs.
/// </summary>
internal static class ConnectionProtocolGlyphs
{
    internal const string Folder = "";

    internal const string FolderOpen = "";

    internal static string For(ConnectionProtocol protocol) =>
        protocol switch
        {
            ConnectionProtocol.Ssh => "",    // Lock: encrypted shell
            ConnectionProtocol.Telnet => "", // CommandPrompt
            ConnectionProtocol.Rlogin => "", // Contact: remote login
            ConnectionProtocol.Raw => "",    // Ethernet: plain socket
            ConnectionProtocol.Serial => "", // USB / serial line
            _ => throw new ArgumentOutOfRangeException(nameof(protocol), protocol, null),
        };
}
