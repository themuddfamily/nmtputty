using NmTputty.Core.Models;
using NmTputty.Core.Terminal;

namespace NmTputty.Core.Services;

public sealed record PuttySessionSnapshot(
    string EncodedName,
    string? Host,
    string? Username,
    string? Protocol,
    int? Port);

public sealed record PuttySessionImportResult(
    IReadOnlyList<ConnectionProfile> Profiles,
    int SkippedEntries,
    int IgnoredDefaultSettings,
    int DefaultedProtocols,
    int ClearedInvalidPorts);

public sealed class PuttySessionImportMapper
{
    public PuttySessionImportResult Map(
        IEnumerable<PuttySessionSnapshot> snapshots,
        string? terminalBackendId = null)
    {
        ArgumentNullException.ThrowIfNull(snapshots);
        terminalBackendId = NormalizeTerminalBackendId(terminalBackendId);

        var profiles = new List<ConnectionProfile>();
        var sessionNames = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase);
        var skippedEntries = 0;
        var ignoredDefaultSettings = 0;
        var defaultedProtocols = 0;
        var clearedInvalidPorts = 0;
        var inspectedEntries = 0;

        foreach (var snapshot in snapshots)
        {
            inspectedEntries++;
            if (inspectedEntries > JsonWorkspaceStore.MaximumProfiles)
            {
                skippedEntries++;
                break;
            }

            if (snapshot is null ||
                !TryDecodeSessionName(snapshot.EncodedName, out var sessionName))
            {
                skippedEntries++;
                continue;
            }

            if (sessionName.Equals(
                    "Default Settings",
                    StringComparison.OrdinalIgnoreCase))
            {
                ignoredDefaultSettings++;
                continue;
            }

            if (!TryNormalizeField(
                    snapshot.Host,
                    JsonWorkspaceStore.MaximumConnectionFieldCharacters,
                    out var host) ||
                !TryNormalizeField(
                    snapshot.Username,
                    JsonWorkspaceStore.MaximumConnectionFieldCharacters,
                    out var username) ||
                !TryNormalizeField(
                    snapshot.Protocol,
                    64,
                    out var protocolText) ||
                !sessionNames.Add(sessionName))
            {
                skippedEntries++;
                continue;
            }

            ConnectionProtocol protocol;
            if (string.IsNullOrWhiteSpace(protocolText) ||
                !Enum.TryParse(
                    protocolText,
                    ignoreCase: true,
                    out protocol) ||
                !Enum.IsDefined(protocol))
            {
                protocol = ConnectionProtocol.Ssh;
                defaultedProtocols++;
            }

            int? port = snapshot.Port;
            if (port is < 1 or > 65535)
            {
                port = null;
                clearedInvalidPorts++;
            }

            profiles.Add(new ConnectionProfile
            {
                Name = sessionName,
                PuttySessionName = sessionName,
                Host = host,
                Username = username,
                Protocol = protocol,
                Port = port,
                TerminalBackendId = terminalBackendId,
                AutoLoginEnabled = false,
            });
        }

        return new PuttySessionImportResult(
            profiles
                .OrderBy(profile => profile.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray(),
            skippedEntries,
            ignoredDefaultSettings,
            defaultedProtocols,
            clearedInvalidPorts);
    }

    private static string? NormalizeTerminalBackendId(string? backendId)
    {
        if (string.IsNullOrWhiteSpace(backendId))
        {
            return null;
        }

        var normalized = backendId.Trim();
        if (normalized.Length >
                TerminalBackendDescriptor.MaximumIdentifierInputLength ||
            normalized.Any(char.IsControl))
        {
            throw new ArgumentException(
                "The terminal backend identifier is invalid.",
                nameof(backendId));
        }

        return normalized;
    }

    private static bool TryDecodeSessionName(
        string? encodedName,
        out string sessionName)
    {
        sessionName = string.Empty;
        if (string.IsNullOrWhiteSpace(encodedName) ||
            encodedName.Length >
                JsonWorkspaceStore.MaximumConnectionFieldCharacters * 3)
        {
            return false;
        }

        try
        {
            sessionName = Uri.UnescapeDataString(encodedName).Trim();
        }
        catch (UriFormatException)
        {
            return false;
        }

        return sessionName.Length is > 0 and
                <= JsonWorkspaceStore.MaximumNameCharacters &&
            !sessionName.Any(char.IsControl);
    }

    private static bool TryNormalizeField(
        string? value,
        int maximumCharacters,
        out string normalized)
    {
        normalized = value?.Trim() ?? string.Empty;
        return normalized.Length <= maximumCharacters &&
            !normalized.Any(char.IsControl);
    }
}
