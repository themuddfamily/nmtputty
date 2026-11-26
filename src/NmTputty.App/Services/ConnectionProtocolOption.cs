using NmTputty.Core.Models;

namespace NmTputty.App.Services;

public sealed record ConnectionProtocolOption(
    ConnectionProtocol Value,
    string DisplayName)
{
    public static IReadOnlyList<ConnectionProtocolOption> All { get; } =
        Enum.GetValues<ConnectionProtocol>()
            .Select(protocol => new ConnectionProtocolOption(
                protocol,
                GetDisplayName(protocol)))
            .ToArray();

    public static ConnectionProtocolOption For(ConnectionProtocol value) =>
        All.Single(option => option.Value == value);

    public override string ToString() => DisplayName;

    private static string GetDisplayName(ConnectionProtocol value) =>
        value switch
        {
            ConnectionProtocol.Ssh => "SSH",
            ConnectionProtocol.Telnet => "Telnet",
            ConnectionProtocol.Rlogin => "Rlogin",
            ConnectionProtocol.Raw => "Raw",
            ConnectionProtocol.Serial => "Serial",
            _ => throw new ArgumentOutOfRangeException(nameof(value)),
        };
}
