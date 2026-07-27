using System.IO;
using Microsoft.Win32;
using System.Security;
using NmTputty.Core.Services;
using NmTputty.Core.Sources;

namespace NmTputty.App.Services;

public sealed class RegistrySessionReadException(
    string message,
    Exception innerException)
    : ConnectionSourceReadException(message, innerException);

public sealed class PuttySessionImporter : IConnectionSource
{
    public const string DefaultSessionsKey =
        @"Software\SimonTatham\PuTTY\Sessions";
    public const string DefaultKittySessionsKey =
        @"Software\9bis.com\KiTTY\Sessions";
    public const string DefaultPuttyFolderName = "PuTTY sessions";
    public const string DefaultKittyFolderName = "KiTTY sessions";
    public const string SkippedEntryDiagnostic =
        "registry.entry-skipped";
    public const string IgnoredDefaultSettingsDiagnostic =
        "registry.default-settings-ignored";
    public const string DefaultedProtocolDiagnostic =
        "registry.protocol-defaulted";
    public const string ClearedInvalidPortDiagnostic =
        "registry.invalid-port-cleared";

    private readonly string _sessionsKey;
    private readonly string? _terminalBackendId;

    public PuttySessionImporter(string? sessionsKey = null)
        : this(
            sessionsKey,
            BuiltInConnectionSourceIds.PuttyRegistry,
            "PuTTY",
            DefaultPuttyFolderName,
            terminalBackendId: null)
    {
    }

    private PuttySessionImporter(
        string? sessionsKey,
        string sourceId,
        string displayName,
        string targetFolderName,
        string? terminalBackendId)
    {
        _sessionsKey = string.IsNullOrWhiteSpace(sessionsKey)
            ? DefaultSessionsKey
            : sessionsKey;
        Descriptor = new ConnectionSourceDescriptor(
            sourceId,
            displayName,
            targetFolderName,
            ConnectionSourceItemIdComparison.OrdinalIgnoreCase);
        _terminalBackendId = terminalBackendId;
    }

    public ConnectionSourceDescriptor Descriptor { get; }

    public string DisplayName => Descriptor.DisplayName;

    public string TargetFolderName => Descriptor.TargetFolderName;

    public static PuttySessionImporter CreateKitty(
        string? sessionsKey = null) =>
        new(
            string.IsNullOrWhiteSpace(sessionsKey)
                ? DefaultKittySessionsKey
                : sessionsKey,
            BuiltInConnectionSourceIds.KittyRegistry,
            "KiTTY",
            DefaultKittyFolderName,
            BuiltInTerminalBackends.KittyBackendId);

    public Task<ConnectionSourceReadResult> ReadAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var imported = ReadProfiles();
        cancellationToken.ThrowIfCancellationRequested();
        var diagnostics = new List<ConnectionSourceDiagnostic>(4);
        AddDiagnostic(
            diagnostics,
            SkippedEntryDiagnostic,
            imported.SkippedEntries,
            ConnectionSourceDiagnosticSeverity.Warning);
        AddDiagnostic(
            diagnostics,
            IgnoredDefaultSettingsDiagnostic,
            imported.IgnoredDefaultSettings,
            ConnectionSourceDiagnosticSeverity.Information);
        AddDiagnostic(
            diagnostics,
            DefaultedProtocolDiagnostic,
            imported.DefaultedProtocols,
            ConnectionSourceDiagnosticSeverity.Warning);
        AddDiagnostic(
            diagnostics,
            ClearedInvalidPortDiagnostic,
            imported.ClearedInvalidPorts,
            ConnectionSourceDiagnosticSeverity.Warning);

        var items = imported.Profiles
            .Select(profile => new ConnectionSourceItem(
                profile.PuttySessionName,
                profile.Name,
                profile.TerminalBackendId,
                profile.PuttySessionName,
                profile.Host,
                profile.Username,
                profile.Protocol,
                profile.Port))
            .ToArray();
        return Task.FromResult(
            new ConnectionSourceReadResult(items, diagnostics));
    }

    public PuttySessionImportResult ReadProfiles()
    {
        RegistryKey? sessions;
        try
        {
            sessions = Registry.CurrentUser.OpenSubKey(_sessionsKey);
        }
        catch (Exception exception)
            when (exception is IOException or
                  SecurityException or
                  UnauthorizedAccessException)
        {
            throw new RegistrySessionReadException(
                $"The current user's {DisplayName} sessions could not be read.",
                exception);
        }

        if (sessions is null)
        {
            return new PuttySessionImportResult([], 0, 0, 0, 0);
        }

        using (sessions)
        {
            string[] encodedNames;
            try
            {
                encodedNames = sessions.GetSubKeyNames();
            }
            catch (Exception exception)
                when (exception is IOException or
                      SecurityException or
                      UnauthorizedAccessException)
            {
                throw new RegistrySessionReadException(
                    $"The current user's {DisplayName} session list could not be read.",
                    exception);
            }

            var skippedRegistryEntries = Math.Max(
                0,
                encodedNames.Length - JsonWorkspaceStore.MaximumProfiles);
            var snapshots = new List<PuttySessionSnapshot>(
                Math.Min(
                    encodedNames.Length,
                    JsonWorkspaceStore.MaximumProfiles));
            foreach (var encodedName in encodedNames.Take(
                         JsonWorkspaceStore.MaximumProfiles))
            {
                try
                {
                    using var session = sessions.OpenSubKey(encodedName);
                    if (session is null)
                    {
                        skippedRegistryEntries++;
                        continue;
                    }

                    snapshots.Add(new PuttySessionSnapshot(
                        encodedName,
                        ReadString(session, "HostName"),
                        ReadString(session, "UserName"),
                        ReadString(session, "Protocol"),
                        session.GetValue(
                            "PortNumber",
                            null,
                            RegistryValueOptions.DoNotExpandEnvironmentNames)
                            is int port
                                ? port
                                : null));
                }
                catch (Exception exception)
                    when (exception is IOException or
                          SecurityException or
                          UnauthorizedAccessException)
                {
                    skippedRegistryEntries++;
                }
            }

            var mapped = new PuttySessionImportMapper().Map(
                snapshots,
                _terminalBackendId);
            return mapped with
            {
                SkippedEntries =
                    mapped.SkippedEntries + skippedRegistryEntries,
            };
        }
    }

    private static string? ReadString(RegistryKey session, string name)
    {
        return session.GetValue(
            name,
            null,
            RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
    }

    private static void AddDiagnostic(
        ICollection<ConnectionSourceDiagnostic> diagnostics,
        string code,
        int count,
        ConnectionSourceDiagnosticSeverity severity)
    {
        if (count > 0)
        {
            diagnostics.Add(
                new ConnectionSourceDiagnostic(code, count, severity));
        }
    }
}
