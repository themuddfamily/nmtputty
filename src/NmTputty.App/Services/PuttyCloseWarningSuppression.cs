using System.IO;
using System.Security;
using Microsoft.Win32;

namespace NmTputty.App.Services;

public sealed class PuttyCloseWarningSuppression
{
    public const string WarningRegistryValueName = "WarnOnClose";

    internal const string TemporarySessionPrefix =
        "NMT-PuTTY-Temporary-";
    internal const string TemporarySessionMarkerName =
        "NmtPuttyTemporarySession";

    private const string DefaultSessionName = "Default Settings";
    private const int MaximumSessionKeys = 4096;
    private const int MaximumSessionValues = 4096;
    private const int MaximumRegistryValueBytes = 2 * 1024 * 1024;
    private static readonly object CleanupGate = new();
    private static readonly HashSet<string> ActiveTemporarySessionPaths =
        new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> PendingCleanupPaths =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly string _sessionsPath;
    private readonly string _savedSessionName;

    public PuttyCloseWarningSuppression(
        string sessionsPath,
        string? savedSessionName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionsPath);
        _sessionsPath = sessionsPath.Trim();
        _savedSessionName = savedSessionName?.Trim() ?? string.Empty;
    }

    public PuttyCloseWarningSuppressionScope Acquire()
    {
        try
        {
            lock (CleanupGate)
            {
                _ = RetryPendingCleanupLocked();
                using var sessions = Registry.CurrentUser.OpenSubKey(
                    _sessionsPath,
                    writable: true);
                if (sessions is null)
                {
                    return PuttyCloseWarningSuppressionScope.Empty;
                }

                CleanupStaleTemporarySessionsLocked(sessions, _sessionsPath);
                var sourceSubKeyName = FindSessionSubKey(
                    sessions,
                    string.IsNullOrEmpty(_savedSessionName)
                        ? DefaultSessionName
                        : _savedSessionName);
                if (sourceSubKeyName is null &&
                    !string.IsNullOrEmpty(_savedSessionName))
                {
                    sourceSubKeyName = FindSessionSubKey(
                        sessions,
                        DefaultSessionName);
                }

                if (sourceSubKeyName is null)
                {
                    return PuttyCloseWarningSuppressionScope.Empty;
                }

                using var source = sessions.OpenSubKey(
                    sourceSubKeyName,
                    writable: false);
                if (source is null)
                {
                    return PuttyCloseWarningSuppressionScope.Empty;
                }

                var temporarySessionName = CreateTemporarySessionName(sessions);
                var temporarySessionPath =
                    $@"{_sessionsPath}\{temporarySessionName}";
                try
                {
                    using var temporary = sessions.CreateSubKey(
                        temporarySessionName,
                        writable: true)
                        ?? throw new IOException(
                            "The temporary PuTTY session could not be created.");
                    temporary.SetValue(
                        TemporarySessionMarkerName,
                        1,
                        RegistryValueKind.DWord);
                    CopyValues(source, temporary);
                    temporary.SetValue(
                        WarningRegistryValueName,
                        0,
                        RegistryValueKind.DWord);
                    temporary.SetValue(
                        TemporarySessionMarkerName,
                        1,
                        RegistryValueKind.DWord);
                    ActiveTemporarySessionPaths.Add(temporarySessionPath);
                    return new PuttyCloseWarningSuppressionScope(
                        temporarySessionPath,
                        temporarySessionName);
                }
                catch
                {
                    TryDeleteTemporarySessionLocked(temporarySessionPath);
                    throw;
                }
            }
        }
        catch (Exception exception) when (
            exception is IOException or
                ArgumentException or
                OverflowException or
                SecurityException or
                UnauthorizedAccessException)
        {
            // A locked-down or non-registry PuTTY installation can still
            // launch normally. In that case PuTTY retains its own warning.
            return PuttyCloseWarningSuppressionScope.Empty;
        }
    }

    public static int PendingCleanupCount
    {
        get
        {
            lock (CleanupGate)
            {
                return PendingCleanupPaths.Count;
            }
        }
    }

    public static int RetryPendingCleanup()
    {
        lock (CleanupGate)
        {
            _ = RetryPendingCleanupLocked();
            return PendingCleanupPaths.Count;
        }
    }

    private static void CopyValues(RegistryKey source, RegistryKey target)
    {
        var valueNames = source.GetValueNames();
        if (valueNames.Length > MaximumSessionValues)
        {
            throw new IOException(
                "The PuTTY saved session contains too many registry values.");
        }

        long totalValueBytes = 0;
        foreach (var valueName in valueNames)
        {
            var value = source.GetValue(
                valueName,
                null,
                RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (value is null)
            {
                continue;
            }

            if (string.Equals(
                    valueName,
                    TemporarySessionMarkerName,
                    StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            totalValueBytes = checked(
                totalValueBytes + GetRegistryValueSize(value));
            if (totalValueBytes > MaximumRegistryValueBytes)
            {
                throw new IOException(
                    "The PuTTY saved session is too large to clone.");
            }

            target.SetValue(
                valueName,
                value,
                source.GetValueKind(valueName));
        }
    }

    private static long GetRegistryValueSize(object value)
    {
        return value switch
        {
            byte[] bytes => bytes.Length,
            string text => (long)text.Length * sizeof(char),
            string[] strings => strings.Sum(
                text => (long)text.Length * sizeof(char)),
            _ => sizeof(long),
        };
    }

    private static string CreateTemporarySessionName(RegistryKey sessions)
    {
        for (var attempt = 0; attempt < 32; attempt++)
        {
            var candidate = TemporarySessionPrefix + Guid.NewGuid().ToString("N");
            using var existing = sessions.OpenSubKey(candidate, writable: false);
            if (existing is null)
            {
                return candidate;
            }
        }

        throw new IOException(
            "A unique temporary PuTTY session name could not be created.");
    }

    private static string? FindSessionSubKey(
        RegistryKey sessions,
        string requestedSessionName)
    {
        var subKeyNames = sessions.GetSubKeyNames();
        if (subKeyNames.Length > MaximumSessionKeys)
        {
            return null;
        }

        foreach (var subKeyName in subKeyNames)
        {
            string decodedName;
            try
            {
                decodedName = Uri.UnescapeDataString(subKeyName);
            }
            catch (UriFormatException)
            {
                continue;
            }

            if (decodedName.Any(char.IsControl))
            {
                continue;
            }

            if (string.Equals(
                    decodedName,
                    requestedSessionName,
                    StringComparison.OrdinalIgnoreCase))
            {
                return subKeyName;
            }
        }

        return null;
    }

    private static void CleanupStaleTemporarySessionsLocked(
        RegistryKey sessions,
        string sessionsPath)
    {
        var subKeyNames = sessions.GetSubKeyNames();
        if (subKeyNames.Length > MaximumSessionKeys)
        {
            return;
        }

        foreach (var subKeyName in subKeyNames.Where(name =>
                     name.StartsWith(
                         TemporarySessionPrefix,
                         StringComparison.OrdinalIgnoreCase)))
        {
            var path = $@"{sessionsPath}\{subKeyName}";
            if (ActiveTemporarySessionPaths.Contains(path))
            {
                continue;
            }

            if (!TryDeleteTemporarySessionLocked(path))
            {
                PendingCleanupPaths.Add(path);
            }
        }
    }

    private static int RetryPendingCleanupLocked()
    {
        var removed = 0;
        foreach (var path in PendingCleanupPaths.ToArray())
        {
            if (!TryDeleteTemporarySessionLocked(path))
            {
                continue;
            }

            PendingCleanupPaths.Remove(path);
            removed++;
        }

        return removed;
    }

    private static bool TryDeleteTemporarySessionLocked(string sessionPath)
    {
        try
        {
            using (var session = Registry.CurrentUser.OpenSubKey(
                       sessionPath,
                       writable: false))
            {
                if (session is null)
                {
                    return true;
                }

                if (session.GetValue(
                        TemporarySessionMarkerName,
                        null,
                        RegistryValueOptions.DoNotExpandEnvironmentNames)
                    is not int marker || marker != 1)
                {
                    return true;
                }
            }

            Registry.CurrentUser.DeleteSubKeyTree(
                sessionPath,
                throwOnMissingSubKey: false);
            return true;
        }
        catch (Exception exception) when (
            exception is IOException or
                SecurityException or
                UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal static void Release(string temporarySessionPath)
    {
        lock (CleanupGate)
        {
            ActiveTemporarySessionPaths.Remove(temporarySessionPath);
            if (!TryDeleteTemporarySessionLocked(temporarySessionPath))
            {
                PendingCleanupPaths.Add(temporarySessionPath);
            }
        }
    }
}

public sealed class PuttyCloseWarningSuppressionScope : IDisposable
{
    private string? _temporarySessionPath;

    internal PuttyCloseWarningSuppressionScope(
        string temporarySessionPath,
        string temporarySessionName)
    {
        _temporarySessionPath = temporarySessionPath;
        TemporarySessionName = temporarySessionName;
    }

    private PuttyCloseWarningSuppressionScope()
    {
    }

    internal static PuttyCloseWarningSuppressionScope Empty { get; } = new();

    public string? TemporarySessionName { get; }

    public void Dispose()
    {
        var path = Interlocked.Exchange(ref _temporarySessionPath, null);
        if (path is not null)
        {
            PuttyCloseWarningSuppression.Release(path);
        }
    }
}
