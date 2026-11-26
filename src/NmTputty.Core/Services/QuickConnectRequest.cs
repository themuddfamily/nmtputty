using System.Globalization;
using NmTputty.Core.Models;

namespace NmTputty.Core.Services;

public enum QuickConnectValidation
{
    Valid,
    MissingHost,
    InvalidPort,
}

/// <summary>
/// Validates the Quick connect fields and turns them into an unsaved
/// connection profile.
/// </summary>
public static class QuickConnectRequest
{
    public const string InvalidPortMessage = "Port must be between 1 and 65535.";

    /// <summary>
    /// The port shown when a protocol is chosen, or <see langword="null"/>
    /// to keep whatever the user typed.
    /// </summary>
    public static string? DefaultPortText(ConnectionProtocol protocol) =>
        protocol switch
        {
            ConnectionProtocol.Ssh => "22",
            ConnectionProtocol.Telnet => "23",
            ConnectionProtocol.Rlogin => "513",
            ConnectionProtocol.Raw => string.Empty,
            ConnectionProtocol.Serial => string.Empty,
            _ => null,
        };

    public static QuickConnectValidation TryCreate(
        string? host,
        string? portText,
        string? username,
        ConnectionProtocol protocol,
        out ConnectionProfile? profile)
    {
        profile = null;
        if (string.IsNullOrWhiteSpace(host))
        {
            return QuickConnectValidation.MissingHost;
        }

        int? port = null;
        if (!string.IsNullOrWhiteSpace(portText))
        {
            if (!int.TryParse(
                    portText,
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var parsedPort) ||
                parsedPort is < 1 or > 65535)
            {
                return QuickConnectValidation.InvalidPort;
            }

            port = parsedPort;
        }

        profile = new ConnectionProfile
        {
            Name = host.Trim(),
            Host = host.Trim(),
            Protocol = protocol,
            Port = port,
            Username = (username ?? string.Empty).Trim(),
        };
        return QuickConnectValidation.Valid;
    }
}
