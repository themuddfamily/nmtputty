using System.Text;
using NmTputty.Core.Models;

namespace NmTputty.Core.Services;

public sealed class PuttyCommandBuilder
{
    public IReadOnlyList<string> BuildArguments(ConnectionProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        Validate(profile);

        if (string.IsNullOrWhiteSpace(profile.Host) &&
            string.IsNullOrWhiteSpace(profile.PuttySessionName))
        {
            throw new ArgumentException(
                "A connection requires either a host or a saved PuTTY session.",
                nameof(profile));
        }

        var arguments = new List<string>();
        if (!string.IsNullOrWhiteSpace(profile.PuttySessionName))
        {
            arguments.Add("-load");
            arguments.Add(profile.PuttySessionName.Trim());
        }

        if (!string.IsNullOrWhiteSpace(profile.Host))
        {
            arguments.Add(ProtocolSwitch(profile.Protocol));
            arguments.Add(profile.Host.Trim());
        }

        if (profile.Port is > 0 && ConnectionProtocolTraits.UsesNetworkPort(profile.Protocol))
        {
            arguments.Add("-P");
            arguments.Add(profile.Port.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        if (!string.IsNullOrWhiteSpace(profile.Username) &&
            ConnectionProtocolTraits.UsesUsername(profile.Protocol))
        {
            arguments.Add("-l");
            arguments.Add(profile.Username.Trim());
        }

        arguments.AddRange(CommandLineTokenizer.Tokenize(profile.ExtraArguments));
        return arguments;
    }

    public string BuildPreview(ConnectionProfile profile)
    {
        return string.Join(" ", BuildArguments(profile).Select(QuoteForPreview));
    }

    private static string ProtocolSwitch(ConnectionProtocol protocol)
    {
        return protocol switch
        {
            ConnectionProtocol.Ssh => "-ssh",
            ConnectionProtocol.Telnet => "-telnet",
            ConnectionProtocol.Rlogin => "-rlogin",
            ConnectionProtocol.Raw => "-raw",
            ConnectionProtocol.Serial => "-serial",
            _ => throw new ArgumentOutOfRangeException(nameof(protocol), protocol, null)
        };
    }

    private static void Validate(ConnectionProfile profile)
    {
        EnsureSingleLine(
            profile.Host,
            JsonWorkspaceStore.MaximumConnectionFieldCharacters,
            "host");
        EnsureSingleLine(
            profile.Username,
            JsonWorkspaceStore.MaximumConnectionFieldCharacters,
            "username");
        EnsureSingleLine(
            profile.PuttySessionName,
            JsonWorkspaceStore.MaximumConnectionFieldCharacters,
            "saved-session name");
        EnsureSingleLine(
            profile.ExtraArguments,
            JsonWorkspaceStore.MaximumExtraArgumentCharacters,
            "extra arguments");

        var host = profile.Host?.Trim();
        if (!string.IsNullOrEmpty(host) && host[0] == '-')
        {
            throw new ArgumentException(
                "A host or serial line cannot begin with '-'.",
                nameof(profile));
        }

        if (profile.Port is int port && port is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(
                nameof(profile),
                "A network port must be between 1 and 65535.");
        }
    }

    private static void EnsureSingleLine(
        string? value,
        int maximumCharacters,
        string description)
    {
        if (value is null)
        {
            return;
        }

        if (value.Length > maximumCharacters)
        {
            throw new ArgumentOutOfRangeException(
                nameof(value),
                $"The {description} cannot exceed " +
                $"{maximumCharacters} characters.");
        }

        if (value.Any(char.IsControl))
        {
            throw new ArgumentException(
                $"The {description} cannot contain control characters.",
                nameof(value));
        }
    }

    private static string QuoteForPreview(string value)
    {
        if (value.Length > 0 && value.All(character => !char.IsWhiteSpace(character) && character != '"'))
        {
            return value;
        }

        var builder = new StringBuilder("\"");
        var backslashes = 0;
        foreach (var character in value)
        {
            if (character == '\\')
            {
                backslashes++;
                continue;
            }

            if (character == '"')
            {
                builder.Append('\\', (backslashes * 2) + 1);
                builder.Append(character);
                backslashes = 0;
                continue;
            }

            builder.Append('\\', backslashes);
            builder.Append(character);
            backslashes = 0;
        }

        builder.Append('\\', backslashes * 2);
        builder.Append('"');
        return builder.ToString();
    }
}
