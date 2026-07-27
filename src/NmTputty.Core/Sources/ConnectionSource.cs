using NmTputty.Core.Models;
using NmTputty.Core.Services;
using NmTputty.Core.Terminal;

namespace NmTputty.Core.Sources;

public static class BuiltInConnectionSourceIds
{
    public const string PuttyRegistry = "putty.registry";
    public const string KittyRegistry = "kitty.registry";
}

public enum ConnectionSourceItemIdComparison
{
    Ordinal,
    OrdinalIgnoreCase,
}

public enum ConnectionSourceDiagnosticSeverity
{
    Information,
    Warning,
}

public sealed class ConnectionSourceDescriptor
{
    public const int MaximumIdentifierLength = 64;
    public const int MaximumDisplayNameLength = 96;

    public ConnectionSourceDescriptor(
        string id,
        string displayName,
        string targetFolderName,
        ConnectionSourceItemIdComparison itemIdComparison =
            ConnectionSourceItemIdComparison.Ordinal)
    {
        Id = NormalizeRequired(
            id,
            nameof(id),
            MaximumIdentifierLength);
        if (!IsStableIdentifier(Id))
        {
            throw new ArgumentException(
                "Connection-source identifiers must use lowercase letters, " +
                "digits, periods, and hyphens.",
                nameof(id));
        }

        DisplayName = NormalizeRequired(
            displayName,
            nameof(displayName),
            MaximumDisplayNameLength);
        TargetFolderName = NormalizeRequired(
            targetFolderName,
            nameof(targetFolderName),
            JsonWorkspaceStore.MaximumNameCharacters);
        if (!Enum.IsDefined(itemIdComparison))
        {
            throw new ArgumentOutOfRangeException(
                nameof(itemIdComparison));
        }

        ItemIdComparison = itemIdComparison;
    }

    public string Id { get; }

    public string DisplayName { get; }

    public string TargetFolderName { get; }

    public ConnectionSourceItemIdComparison ItemIdComparison { get; }

    public StringComparer ItemIdComparer =>
        ItemIdComparison == ConnectionSourceItemIdComparison.OrdinalIgnoreCase
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;

    public static bool IsStableIdentifier(string? value)
    {
        return value is { Length: > 0 and <= MaximumIdentifierLength } &&
            value.All(character =>
                character is >= 'a' and <= 'z' or
                >= '0' and <= '9' or
                '.' or
                '-');
    }

    private static string NormalizeRequired(
        string value,
        string parameterName,
        int maximumLength)
    {
        ArgumentNullException.ThrowIfNull(value, parameterName);
        var normalized = value.Trim();
        if (normalized.Length == 0 ||
            normalized.Length > maximumLength ||
            normalized.Any(char.IsControl))
        {
            throw new ArgumentException(
                $"Value must contain 1 to {maximumLength} " +
                "non-control characters.",
                parameterName);
        }

        return normalized;
    }
}

public sealed class ConnectionSourceItem
{
    public const int MaximumItemIdLength = 512;

    public ConnectionSourceItem(
        string itemId,
        string displayName,
        string? terminalBackendId,
        string? savedSessionName,
        string? host,
        string? username,
        ConnectionProtocol protocol,
        int? port)
    {
        ItemId = NormalizeRequired(
            itemId,
            nameof(itemId),
            MaximumItemIdLength);
        DisplayName = NormalizeRequired(
            displayName,
            nameof(displayName),
            JsonWorkspaceStore.MaximumNameCharacters);
        TerminalBackendId = NormalizeOptional(
            terminalBackendId,
            nameof(terminalBackendId),
            TerminalBackendDescriptor.MaximumIdentifierInputLength,
            nullWhenEmpty: true);
        SavedSessionName = NormalizeOptional(
            savedSessionName,
            nameof(savedSessionName),
            JsonWorkspaceStore.MaximumConnectionFieldCharacters) ??
            string.Empty;
        Host = NormalizeOptional(
            host,
            nameof(host),
            JsonWorkspaceStore.MaximumConnectionFieldCharacters) ??
            string.Empty;
        Username = NormalizeOptional(
            username,
            nameof(username),
            JsonWorkspaceStore.MaximumConnectionFieldCharacters) ??
            string.Empty;
        if (!Enum.IsDefined(protocol))
        {
            throw new ArgumentOutOfRangeException(nameof(protocol));
        }

        if (port is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(port));
        }

        Protocol = protocol;
        Port = port;
    }

    public string ItemId { get; }

    public string DisplayName { get; }

    public string? TerminalBackendId { get; }

    public string SavedSessionName { get; }

    public string Host { get; }

    public string Username { get; }

    public ConnectionProtocol Protocol { get; }

    public int? Port { get; }

    internal ConnectionProfile ToProfile(ConnectionSourceDescriptor source)
    {
        return new ConnectionProfile
        {
            ConnectionSourceId = source.Id,
            ConnectionSourceItemId = ItemId,
            Name = DisplayName,
            TerminalBackendId = TerminalBackendId,
            PuttySessionName = SavedSessionName,
            Host = Host,
            Username = Username,
            Protocol = Protocol,
            Port = Port,
            ExtraArguments = string.Empty,
            StartupScript = string.Empty,
            AutoLoginEnabled = false,
            AutoReconnect = false,
            IncludeInBatch = true,
        };
    }

    private static string NormalizeRequired(
        string value,
        string parameterName,
        int maximumLength)
    {
        var normalized = NormalizeOptional(
            value,
            parameterName,
            maximumLength) ?? string.Empty;
        if (normalized.Length == 0)
        {
            throw new ArgumentException(
                "Value cannot be empty.",
                parameterName);
        }

        return normalized;
    }

    private static string? NormalizeOptional(
        string? value,
        string parameterName,
        int maximumLength,
        bool nullWhenEmpty = false)
    {
        var normalized = value?.Trim() ?? string.Empty;
        if (normalized.Length > maximumLength ||
            normalized.Any(char.IsControl))
        {
            throw new ArgumentException(
                $"Value cannot exceed {maximumLength} characters or " +
                "contain control characters.",
                parameterName);
        }

        return nullWhenEmpty && normalized.Length == 0
            ? null
            : normalized;
    }
}

public sealed class ConnectionSourceDiagnostic
{
    public const int MaximumDiagnosticCount = 64;

    public ConnectionSourceDiagnostic(
        string code,
        int count,
        ConnectionSourceDiagnosticSeverity severity)
    {
        Code = code?.Trim() ??
            throw new ArgumentNullException(nameof(code));
        if (!ConnectionSourceDescriptor.IsStableIdentifier(Code))
        {
            throw new ArgumentException(
                "Diagnostic codes must be stable identifiers.",
                nameof(code));
        }

        if (count is < 1 or > JsonWorkspaceStore.MaximumProfiles)
        {
            throw new ArgumentOutOfRangeException(nameof(count));
        }

        if (!Enum.IsDefined(severity))
        {
            throw new ArgumentOutOfRangeException(nameof(severity));
        }

        Count = count;
        Severity = severity;
    }

    public string Code { get; }

    public int Count { get; }

    public ConnectionSourceDiagnosticSeverity Severity { get; }
}

public sealed class ConnectionSourceReadResult
{
    public ConnectionSourceReadResult(
        IReadOnlyList<ConnectionSourceItem> items,
        IReadOnlyList<ConnectionSourceDiagnostic>? diagnostics = null)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count > JsonWorkspaceStore.MaximumProfiles)
        {
            throw new ArgumentException(
                $"A connection source cannot return more than " +
                $"{JsonWorkspaceStore.MaximumProfiles} items.",
                nameof(items));
        }

        if (items.Any(item => item is null))
        {
            throw new ArgumentException(
                "A connection source returned a null item.",
                nameof(items));
        }

        diagnostics ??= [];
        if (diagnostics.Count >
                ConnectionSourceDiagnostic.MaximumDiagnosticCount ||
            diagnostics.Any(diagnostic => diagnostic is null))
        {
            throw new ArgumentException(
                "Connection-source diagnostics are invalid or excessive.",
                nameof(diagnostics));
        }

        var duplicateDiagnostic = diagnostics
            .GroupBy(diagnostic => diagnostic.Code, StringComparer.Ordinal)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicateDiagnostic is not null)
        {
            throw new ArgumentException(
                $"Connection-source diagnostic " +
                $"'{duplicateDiagnostic.Key}' appears more than once.",
                nameof(diagnostics));
        }

        Items = items.ToArray();
        Diagnostics = diagnostics.ToArray();
    }

    public IReadOnlyList<ConnectionSourceItem> Items { get; }

    public IReadOnlyList<ConnectionSourceDiagnostic> Diagnostics { get; }
}

public sealed record ConnectionSourceImport(
    ConnectionSourceDescriptor Descriptor,
    IReadOnlyList<ConnectionProfile> Profiles,
    IReadOnlyList<ConnectionSourceDiagnostic> Diagnostics);

public interface IConnectionSource
{
    ConnectionSourceDescriptor Descriptor { get; }

    Task<ConnectionSourceReadResult> ReadAsync(
        CancellationToken cancellationToken = default);
}

public sealed class ConnectionSourceCatalog
{
    public const int MaximumSourceCount = 32;
    private readonly IReadOnlyDictionary<string, IConnectionSource> _byId;

    public ConnectionSourceCatalog(IEnumerable<IConnectionSource> sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        var bounded = sources
            .Take(MaximumSourceCount + 1)
            .ToArray();
        if (bounded.Length > MaximumSourceCount)
        {
            throw new ArgumentException(
                $"A connection-source catalog cannot exceed " +
                $"{MaximumSourceCount} entries.",
                nameof(sources));
        }

        if (bounded.Any(source => source is null))
        {
            throw new ArgumentException(
                "A connection-source catalog contains a null entry.",
                nameof(sources));
        }

        var duplicate = bounded
            .GroupBy(
                source => source.Descriptor.Id,
                StringComparer.Ordinal)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicate is not null)
        {
            throw new ArgumentException(
                $"Connection source '{duplicate.Key}' is registered more " +
                "than once.",
                nameof(sources));
        }

        Sources = bounded;
        _byId = bounded.ToDictionary(
            source => source.Descriptor.Id,
            StringComparer.Ordinal);
    }

    public IReadOnlyList<IConnectionSource> Sources { get; }

    public bool TryGet(string id, out IConnectionSource source)
    {
        return _byId.TryGetValue(id, out source!);
    }
}

public class ConnectionSourceReadException : InvalidOperationException
{
    public ConnectionSourceReadException(
        string message,
        Exception innerException)
        : base(message, innerException)
    {
    }
}

public sealed class ConnectionSourceReader
{
    public async Task<ConnectionSourceImport> ReadAsync(
        IConnectionSource source,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        var descriptor = source.Descriptor ??
            throw new InvalidOperationException(
                "A connection source has no descriptor.");
        var result = await source
            .ReadAsync(cancellationToken)
            .ConfigureAwait(false) ??
            throw new InvalidOperationException(
                $"Connection source '{descriptor.Id}' returned no result.");
        cancellationToken.ThrowIfCancellationRequested();

        var itemIds = new HashSet<string>(descriptor.ItemIdComparer);
        foreach (var item in result.Items)
        {
            if (!itemIds.Add(item.ItemId))
            {
                throw new InvalidOperationException(
                    $"Connection source '{descriptor.Id}' returned duplicate " +
                    $"item ID '{item.ItemId}'.");
            }
        }

        return new ConnectionSourceImport(
            descriptor,
            result.Items
                .Select(item => item.ToProfile(descriptor))
                .ToArray(),
            result.Diagnostics);
    }
}
