using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text;
using NmTputty.Core.Automation;
using NmTputty.Core.Commands;
using NmTputty.Core.Models;
using NmTputty.Core.Security;
using NmTputty.Core.Sources;
using NmTputty.Core.Terminal;

namespace NmTputty.Core.Services;

public sealed class JsonWorkspaceStore : IWorkspaceStore
{
    public const int MaximumEncodedBytes = 8 * 1024 * 1024;
    public const int MaximumFolders = 4096;
    public const int MaximumProfiles = 4096;
    public const int MaximumOpenSessions = 4096;
    public const int MaximumNameCharacters = 512;
    public const int MaximumConnectionFieldCharacters = 4096;
    public const int MaximumExtraArgumentCharacters = 16 * 1024;
    public const int MaximumPathCharacters = 32 * 1024;
    public const int MaximumDockNodes = (MaximumOpenSessions * 2) - 1;
    public const int MaximumDockDepth = 64;

    private const int MaximumPaneWeights = 256;
    private const double LegacyDefaultSidebarWidth = 280;
    private readonly SemaphoreSlim _saveLock = new(1, 1);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        MaxDepth = MaximumDockDepth,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    public JsonWorkspaceStore(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        FilePath = Path.GetFullPath(filePath);
    }

    public string FilePath { get; }

    public string BackupFilePath => FilePath + ".bak";

    public async Task<WorkspaceDocument> LoadAsync(CancellationToken cancellationToken = default)
    {
        // Readers keep a consistent file handle while an atomic save replaces
        // the directory entry. Denying delete sharing makes a concurrent reader
        // spuriously fail the writer on Windows.
        FileStream sourceStream;
        try { sourceStream = await OpenSnapshotAsync(cancellationToken).ConfigureAwait(false); }
        catch (FileNotFoundException) { return new WorkspaceDocument(); }
        catch (DirectoryNotFoundException) { return new WorkspaceDocument(); }
        if (sourceStream.Length > MaximumEncodedBytes)
        {
            sourceStream.Dispose();
            throw WorkspaceTooLarge();
        }

        await using var stream = new BoundedReadStream(
            sourceStream,
            MaximumEncodedBytes);
        WorkspaceDocument? document;
        try
        {
            document = await JsonSerializer.DeserializeAsync<WorkspaceDocument>(
                    stream,
                    JsonOptions,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                $"Workspace file '{FilePath}' is not valid JSON.",
                exception);
        }

        return ValidateLoadedDocument(document, FilePath);
    }

    public Task<WorkspaceDocument> LoadBackupAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(BackupFilePath))
        {
            throw new FileNotFoundException(
                "No previous workspace backup is available.",
                BackupFilePath);
        }

        return new JsonWorkspaceStore(BackupFilePath).LoadAsync(cancellationToken);
    }

    private async Task<FileStream> OpenSnapshotAsync(CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try { return new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete); }
            catch (IOException exception) when (attempt < 5 && (exception.HResult & 0xFFFF) is 2 or 32 or 33)
            {
                // ReplaceFile briefly owns its replacement handle exclusively.
                await Task.Delay(TimeSpan.FromMilliseconds(10 << attempt), cancellationToken).ConfigureAwait(false);
            }
        }
    }

    public string QuarantineCorruptFile()
    {
        if (!File.Exists(FilePath))
        {
            throw new FileNotFoundException("The corrupt workspace file no longer exists.", FilePath);
        }

        var timestamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss");
        var candidate = FilePath + $".corrupt-{timestamp}";
        for (var suffix = 2; File.Exists(candidate); suffix++)
        {
            candidate = FilePath + $".corrupt-{timestamp}-{suffix}";
        }

        File.Move(FilePath, candidate);
        return candidate;
    }

    public async Task SaveAsync(
        WorkspaceDocument document,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);

        await _saveLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        var sourceSchemaVersion = document.SchemaVersion;
        var sourcePendingCredentialDeletions =
            document.PendingCredentialDeletionProfileIds;
        var committed = false;
        try
        {
            document.SchemaVersion = WorkspaceDocument.CurrentSchemaVersion;
            document.PendingCredentialDeletionProfileIds =
                CredentialCleanupQueuePolicy.Reconcile(
                        document.PendingCredentialDeletionProfileIds,
                        document.Profiles?.Select(profile => profile.Id))
                    .ToList();
            ValidateBounds(document);
            var directory = Path.GetDirectoryName(FilePath)
                ?? throw new InvalidOperationException("The workspace path has no parent directory.");
            Directory.CreateDirectory(directory);

            var temporaryPath = Path.Combine(
                directory,
                $".{Path.GetFileName(FilePath)}.{Guid.NewGuid():N}.tmp");
            string? backupTemporaryPath = null;
            (byte[] Buffer, int Length)? backupContent = null;
            try
            {
                await using (var stream = new BoundedWriteStream(
                    new FileStream(
                        temporaryPath,
                        FileMode.CreateNew,
                        FileAccess.Write,
                        FileShare.None,
                        4096,
                        FileOptions.Asynchronous | FileOptions.WriteThrough),
                    MaximumEncodedBytes))
                {
                    await JsonSerializer.SerializeAsync(
                            stream,
                            WorkspaceLayoutPersistence.SnapshotForSave(document),
                            JsonOptions,
                            cancellationToken)
                        .ConfigureAwait(false);
                    await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                }

                cancellationToken.ThrowIfCancellationRequested();
                if (File.Exists(FilePath))
                {
                    var content = await ReadValidatedPrimaryForBackupAsync(
                            cancellationToken)
                        .ConfigureAwait(false);
                    backupContent = content;
                    backupTemporaryPath = Path.Combine(
                        directory,
                        $".{Path.GetFileName(BackupFilePath)}.{Guid.NewGuid():N}.tmp");
                    await using (var backupStream = new FileStream(
                        backupTemporaryPath,
                        FileMode.CreateNew,
                        FileAccess.Write,
                        FileShare.None,
                        4096,
                        FileOptions.Asynchronous | FileOptions.WriteThrough))
                    {
                        await backupStream.WriteAsync(
                                content.Buffer.AsMemory(
                                    0,
                                    content.Length),
                                cancellationToken)
                            .ConfigureAwait(false);
                        await backupStream
                            .FlushAsync(cancellationToken)
                            .ConfigureAwait(false);
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                    ReplaceOrCreate(backupTemporaryPath, BackupFilePath);
                    backupTemporaryPath = null;
                }

                cancellationToken.ThrowIfCancellationRequested();
                ReplaceOrCreate(temporaryPath, FilePath);
                committed = true;
            }
            finally
            {
                if (backupContent is { } content)
                {
                    Array.Clear(content.Buffer, 0, content.Buffer.Length);
                }

                if (backupTemporaryPath is not null &&
                    File.Exists(backupTemporaryPath))
                {
                    File.Delete(backupTemporaryPath);
                }

                if (File.Exists(temporaryPath))
                {
                    File.Delete(temporaryPath);
                }
            }
        }
        catch
        {
            if (!committed)
            {
                document.SchemaVersion = sourceSchemaVersion;
                document.PendingCredentialDeletionProfileIds =
                    sourcePendingCredentialDeletions;
            }

            throw;
        }
        finally
        {
            _saveLock.Release();
        }
    }

    private async Task<(byte[] Buffer, int Length)> ReadValidatedPrimaryForBackupAsync(
        CancellationToken cancellationToken)
    {
        var buffer = new byte[MaximumEncodedBytes + 1];
        var bytesRead = 0;
        try
        {
            await using var stream = new FileStream(
                FilePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                64 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (stream.Length > MaximumEncodedBytes)
            {
                throw WorkspaceTooLarge();
            }

            while (bytesRead < buffer.Length)
            {
                var read = await stream.ReadAsync(
                        buffer.AsMemory(bytesRead, buffer.Length - bytesRead),
                        cancellationToken)
                    .ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                bytesRead += read;
            }

            if (bytesRead > MaximumEncodedBytes)
            {
                throw WorkspaceTooLarge();
            }

            WorkspaceDocument? existing;
            try
            {
                existing = JsonSerializer.Deserialize<WorkspaceDocument>(
                    buffer.AsSpan(0, bytesRead),
                    JsonOptions);
            }
            catch (JsonException exception)
            {
                throw new InvalidDataException(
                    $"Workspace file '{FilePath}' is not valid JSON.",
                    exception);
            }

            _ = ValidateLoadedDocument(existing, FilePath);
            return (buffer, bytesRead);
        }
        catch
        {
            Array.Clear(buffer, 0, buffer.Length);
            throw;
        }
    }

    private static void ReplaceOrCreate(string temporaryPath, string destination)
    {
        // ReplaceFile (used by File.Replace on Windows) honors readers that
        // share deletion, unlike MoveFileEx's replacement of an open target.
        if (File.Exists(destination)) File.Replace(temporaryPath, destination, null);
        else File.Move(temporaryPath, destination);
    }

    private static WorkspaceDocument ValidateLoadedDocument(
        WorkspaceDocument? document,
        string filePath)
    {
        if (document is null)
        {
            throw new InvalidDataException(
                $"Workspace file '{filePath}' is empty.");
        }

        if (document.SchemaVersion > WorkspaceDocument.CurrentSchemaVersion)
        {
            throw new UnsupportedWorkspaceVersionException(
                document.SchemaVersion,
                WorkspaceDocument.CurrentSchemaVersion);
        }

        ValidateBounds(document);
        Normalize(document);
        return document;
    }

    internal static void ValidateBounds(WorkspaceDocument document)
    {
        EnsureCollectionCount(
            document.Folders,
            MaximumFolders,
            "folders");
        EnsureCollectionCount(
            document.Profiles,
            MaximumProfiles,
            "profiles");
        EnsureCollectionCount(
            document.PendingCredentialDeletionProfileIds,
            MaximumProfiles,
            "pending credential deletions");
        EnsureCollectionCount(
            document.OpenProfileIds,
            MaximumOpenSessions,
            "legacy open-profile references");
        EnsureCollectionCount(
            document.OpenSessions,
            MaximumOpenSessions,
            "open sessions");
        EnsureCollectionCount(document.RecentConnections, RecentConnectionHistory.MaximumEntries, "recent connections");
        foreach (var recent in document.RecentConnections ?? [])
        {
            if (recent is null) throw new InvalidDataException("The workspace contains a null recent connection.");
            EnsureSingleLine(recent.Name, MaximumNameCharacters, "recent connection name");
            EnsureSingleLine(recent.Host, MaximumConnectionFieldCharacters, "recent host");
            EnsureSingleLine(recent.PuttySessionName, MaximumConnectionFieldCharacters, "recent saved session");
            EnsureSingleLine(recent.TerminalBackendId, TerminalBackendDescriptor.MaximumIdentifierInputLength, "recent backend");
        }

        if (document.Folders is not null)
        {
            foreach (var folder in document.Folders)
            {
                if (folder is null)
                {
                    throw new InvalidDataException(
                        "The workspace contains a null folder.");
                }

                EnsureSingleLine(
                    folder.Name,
                    MaximumNameCharacters,
                    "folder name");
            }
        }

        if (document.Profiles is not null)
        {
            foreach (var profile in document.Profiles)
            {
                if (profile is null)
                {
                    throw new InvalidDataException(
                        "The workspace contains a null profile.");
                }

                EnsureSingleLine(
                    profile.TerminalBackendId,
                    TerminalBackendDescriptor.MaximumIdentifierInputLength,
                    "terminal backend identifier");
                EnsureSingleLine(
                    profile.ConnectionSourceId,
                    ConnectionSourceDescriptor.MaximumIdentifierLength,
                    "connection-source identifier");
                EnsureSingleLine(
                    profile.ConnectionSourceItemId,
                    ConnectionSourceItem.MaximumItemIdLength,
                    "connection-source item identifier");
                EnsureSingleLine(
                    profile.Name,
                    MaximumNameCharacters,
                    "profile name");
                EnsureSingleLine(
                    profile.Host,
                    MaximumConnectionFieldCharacters,
                    "profile host");
                EnsureSingleLine(
                    profile.Username,
                    MaximumConnectionFieldCharacters,
                    "profile username");
                EnsureSingleLine(
                    profile.PuttySessionName,
                    MaximumConnectionFieldCharacters,
                    "PuTTY saved-session name");
                EnsureSingleLine(
                    profile.ExtraArguments,
                    MaximumExtraArgumentCharacters,
                    "extra terminal arguments");
                EnsureEncodedText(
                    profile.StartupScript,
                    TerminalScriptCompiler.MaximumEncodedBytes,
                    "startup script");
            }
        }

        if (document.Folders is not null &&
            document.Profiles is not null)
        {
            ValidateIdentityIds(document.Folders, document.Profiles);
        }

        if (document.OpenSessions is not null)
        {
            foreach (var session in document.OpenSessions)
            {
                if (session is null)
                {
                    throw new InvalidDataException(
                        "The workspace contains a null open session.");
                }

                EnsureSingleLine(
                    session.Title,
                    OpenSessionOperations.MaximumTitleLength,
                    "open-session title");
            }
        }

        ValidateSettingsBounds(document.Settings);
        ValidateShellBounds(document.ShellPreferences);
        ValidateDockBounds(document.DockLayout);
    }

    private static void ValidateSettingsBounds(WorkspaceSettings? settings)
    {
        if (settings is null)
        {
            return;
        }

        EnsureSingleLine(
            settings.PuttyPath,
            MaximumPathCharacters,
            "PuTTY executable path");
        EnsureSingleLine(settings.Theme, 64, "theme identifier");

        if (settings.TerminalBackendPaths is not null)
        {
            EnsureDictionaryCount(
                settings.TerminalBackendPaths,
                TerminalBackendCatalog.MaximumBackends,
                "terminal backend paths");
            foreach (var (backendId, path) in settings.TerminalBackendPaths)
            {
                EnsureSingleLine(
                    backendId,
                    TerminalBackendDescriptor.MaximumIdentifierInputLength,
                    "terminal backend path identifier");
                EnsureSingleLine(
                    path,
                    MaximumPathCharacters,
                    "terminal backend executable path");
            }
        }

        if (settings.Hotkeys is not null)
        {
            EnsureDictionaryCount(
                settings.Hotkeys,
                Enum.GetValues<HotkeyAction>().Length,
                "hotkeys");
            foreach (var chord in settings.Hotkeys.Values)
            {
                EnsureSingleLine(chord, 128, "hotkey chord");
            }
        }

        if (settings.TerminalPaneLayouts is not null)
        {
            EnsureDictionaryCount(
                settings.TerminalPaneLayouts,
                Enum.GetValues<TerminalLayoutMode>().Length,
                "terminal pane layouts");
            foreach (var layout in settings.TerminalPaneLayouts.Values)
            {
                if (layout is null)
                {
                    throw new InvalidDataException(
                        "The workspace contains a null terminal pane layout.");
                }

                EnsureCollectionCount(
                    layout.ColumnWeights,
                    MaximumPaneWeights,
                    "terminal column weights");
                EnsureCollectionCount(
                    layout.RowWeights,
                    MaximumPaneWeights,
                    "terminal row weights");
            }
        }

        if (settings.CustomTheme is not null)
        {
            foreach (var color in EnumerateThemeColors(settings.CustomTheme))
            {
                EnsureSingleLine(color, 16, "custom theme color");
            }
        }
    }

    private static void ValidateShellBounds(ShellPreferences? preferences)
    {
        if (preferences is null)
        {
            return;
        }

        EnsureCollectionCount(
            preferences.ExpandedFolderIds,
            MaximumFolders,
            "expanded-folder references");
        EnsureCollectionCount(
            preferences.ManualTreeItemOrder,
            ShellPreferencesNormalizer.MaximumManualTreeItems,
            "manual tree-order references");
        EnsureCollectionCount(
            preferences.ToolbarCommandIds,
            ToolbarCommandPreferences.MaximumCommandCount,
            "toolbar command identifiers");
        if (preferences.ToolbarCommandIds is not null)
        {
            foreach (var commandId in preferences.ToolbarCommandIds)
            {
                EnsureSingleLine(
                    commandId,
                    ShellCommandDescriptor.MaximumIdLength,
                    "toolbar command identifier");
            }
        }
        EnsureSingleLine(
            preferences.WindowPlacement?.MonitorId,
            MaximumNameCharacters,
            "saved monitor identifier");
    }

    private static void ValidateDockBounds(TerminalDockLayoutNode? root)
    {
        if (root is null)
        {
            return;
        }

        var pending = new Stack<(TerminalDockLayoutNode Node, int Depth)>();
        var visited = new HashSet<TerminalDockLayoutNode>(
            ReferenceEqualityComparer.Instance);
        pending.Push((root, 1));
        while (pending.Count > 0)
        {
            var (node, depth) = pending.Pop();
            if (!visited.Add(node))
            {
                throw new InvalidDataException(
                    "The workspace dock layout reuses a node.");
            }

            if (visited.Count > MaximumDockNodes)
            {
                throw new InvalidDataException(
                    $"The workspace dock layout cannot contain more than " +
                    $"{MaximumDockNodes} nodes.");
            }

            if (depth > MaximumDockDepth)
            {
                throw new InvalidDataException(
                    $"The workspace dock layout cannot exceed a depth of " +
                    $"{MaximumDockDepth}.");
            }

            if (node.First is not null)
            {
                pending.Push((node.First, depth + 1));
            }

            if (node.Second is not null)
            {
                pending.Push((node.Second, depth + 1));
            }
        }
    }

    private static IEnumerable<string?> EnumerateThemeColors(
        ThemePalette palette)
    {
        yield return palette.Window;
        yield return palette.Surface;
        yield return palette.SurfaceAlternate;
        yield return palette.Border;
        yield return palette.Text;
        yield return palette.MutedText;
        yield return palette.Accent;
        yield return palette.AccentHover;
        yield return palette.Success;
        yield return palette.Warning;
        yield return palette.Danger;
        yield return palette.OnAccent;
        yield return palette.TerminalBackdrop;
        yield return palette.Selection;
        yield return palette.FocusRing;
        yield return palette.HoverSurface;
        yield return palette.PressedSurface;
        yield return palette.DisabledText;
        yield return palette.TabActiveIndicator;
    }

    private static void EnsureCollectionCount<T>(
        IReadOnlyCollection<T>? values,
        int maximum,
        string description)
    {
        if (values?.Count > maximum)
        {
            throw new InvalidDataException(
                $"The workspace cannot contain more than {maximum} " +
                $"{description}.");
        }
    }

    private static void EnsureDictionaryCount<TKey, TValue>(
        IReadOnlyDictionary<TKey, TValue>? values,
        int maximum,
        string description)
        where TKey : notnull
    {
        if (values?.Count > maximum)
        {
            throw new InvalidDataException(
                $"The workspace cannot contain more than {maximum} " +
                $"{description}.");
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
            throw new InvalidDataException(
                $"The workspace {description} cannot exceed " +
                $"{maximumCharacters} characters.");
        }

        if (value.Any(char.IsControl))
        {
            throw new InvalidDataException(
                $"The workspace {description} cannot contain control " +
                "characters.");
        }
    }

    private static void EnsureEncodedText(
        string? value,
        int maximumBytes,
        string description)
    {
        if (value is not null && Encoding.UTF8.GetByteCount(value) > maximumBytes)
        {
            throw new InvalidDataException(
                $"The workspace {description} cannot exceed " +
                $"{maximumBytes} UTF-8 bytes.");
        }
    }

    private static InvalidDataException WorkspaceTooLarge()
    {
        return new InvalidDataException(
            $"A workspace file cannot exceed {MaximumEncodedBytes} bytes.");
    }

    private static void Normalize(WorkspaceDocument document)
    {
        var sourceSchemaVersion = document.SchemaVersion;
        document.Settings ??= new WorkspaceSettings();
        document.Folders ??= [];
        document.Profiles ??= [];
        document.PendingCredentialDeletionProfileIds ??= [];
        document.OpenProfileIds ??= [];
        document.OpenSessions ??= [];
        document.RecentConnections = RecentConnectionHistory.Normalize(document.RecentConnections);
        var shellPreferences =
            ShellPreferencesNormalizer.Normalize(document.ShellPreferences);
        // Schema 13 added the Send bar toggle; earlier workspaces keep it hidden.
        if (sourceSchemaVersion <= 12)
        {
            shellPreferences = shellPreferences with { ShowSendBar = false };
        }

        ValidateIdentityIds(document.Folders, document.Profiles);

        document.PendingCredentialDeletionProfileIds =
            CredentialCleanupQueuePolicy.Reconcile(
                    document.PendingCredentialDeletionProfileIds,
                    document.Profiles.Select(profile => profile.Id))
                .ToList();

        document.Settings.PuttyPath = document.Settings.PuttyPath?.Trim() ?? string.Empty;
        document.Settings.TerminalBackendPaths = NormalizeTerminalBackendPaths(
            document.Settings.TerminalBackendPaths);
        document.Settings.Theme = document.Settings.Theme is "System" or "Light" or "Dark" or "Custom"
            ? document.Settings.Theme
            : "System";
        // Schema 11 added semantic palette tokens. Older palettes derive them
        // from their base colours instead of inheriting dark-theme defaults.
        document.Settings.CustomTheme = ThemePaletteValidator.Normalize(
            document.Settings.CustomTheme,
            deriveSemanticTokens: sourceSchemaVersion <= 10);
        if (!Enum.IsDefined(document.Settings.TerminalLayout))
        {
            document.Settings.TerminalLayout = TerminalLayoutMode.Single;
        }

        document.Settings.TerminalPaneLayouts = NormalizeTerminalPaneLayouts(
            document.Settings.TerminalPaneLayouts);
        document.Settings.WindowLeft = FiniteOrNull(document.Settings.WindowLeft);
        document.Settings.WindowTop = FiniteOrNull(document.Settings.WindowTop);
        document.Settings.WindowWidth = ClampFinite(document.Settings.WindowWidth, 840, 10_000, 1240);
        document.Settings.WindowHeight = ClampFinite(document.Settings.WindowHeight, 520, 10_000, 780);
        document.Settings.ServerTreeWidth = ClampFinite(
            document.Settings.ServerTreeWidth,
            190,
            2_000,
            320);
        if (document.Settings.ReconnectMaxAttempts is < 1 or > 20)
        {
            document.Settings.ReconnectMaxAttempts = 3;
        }

        document.Settings.ReconnectInitialDelaySeconds = ClampFinite(
            document.Settings.ReconnectInitialDelaySeconds,
            0.25,
            60,
            2);
        document.Settings.GlobalReconnectIntervalSeconds = ClampFinite(
            document.Settings.GlobalReconnectIntervalSeconds, 0.25, 3600, 30);
        if (sourceSchemaVersion <= 2)
        {
            shellPreferences = ShellPreferencesNormalizer.Normalize(
                shellPreferences with
                {
                    ShowSidebar = document.Settings.ShowServerTree,
                    SidebarWidth = document.Settings.ServerTreeWidth,
                    ConfirmQuitWithOpenSessions =
                        document.Settings.ConfirmBeforeClosingSessions,
                    ExpandedFolderIds = document.Folders
                        .Where(folder => folder.IsExpanded)
                        .Select(folder => folder.Id)
                        .ToArray(),
                });
        }

        if (sourceSchemaVersion <= 7)
        {
            if (shellPreferences.SidebarWidth == LegacyDefaultSidebarWidth)
            {
                shellPreferences = shellPreferences with
                {
                    SidebarWidth = new ShellPreferences().SidebarWidth,
                };
            }

            if (document.Settings.ServerTreeWidth ==
                LegacyDefaultSidebarWidth)
            {
                document.Settings.ServerTreeWidth =
                    new WorkspaceSettings().ServerTreeWidth;
            }
        }

        document.ShellPreferences = shellPreferences;
        document.Settings.Hotkeys = NormalizeHotkeys(document.Settings.Hotkeys);

        var folders = document.Folders.ToDictionary(folder => folder.Id);
        var treeItemIds = document.Folders
            .Select(folder => folder.Id)
            .Concat(document.Profiles.Select(profile => profile.Id))
            .ToHashSet();
        var expandedFolderIds = document.ShellPreferences.ExpandedFolderIds
            .Where(folders.ContainsKey)
            .ToHashSet();
        document.ShellPreferences = ShellPreferencesNormalizer.Normalize(
            document.ShellPreferences with
            {
                ExpandedFolderIds = expandedFolderIds.ToArray(),
                ManualTreeItemOrder = document.ShellPreferences
                    .ManualTreeItemOrder
                    .Where(treeItemIds.Contains)
                    .ToArray(),
            });
        foreach (var folder in document.Folders)
        {
            folder.Name = string.IsNullOrWhiteSpace(folder.Name) ? "Folder" : folder.Name.Trim();
            // Schema 12 added folder colour tags; earlier folders are untagged.
            folder.Color = sourceSchemaVersion <= 11
                ? FolderColorTag.None
                : FolderColorTags.Normalize(folder.Color);
            if (sourceSchemaVersion >= 3)
            {
                folder.IsExpanded = expandedFolderIds.Contains(folder.Id);
            }

            if (folder.ParentId is Guid parentId && !folders.ContainsKey(parentId))
            {
                folder.ParentId = null;
            }
        }

        foreach (var folder in document.Folders)
        {
            BreakParentCycle(folder, folders);
        }

        foreach (var profile in document.Profiles)
        {
            var connectionSourceId = profile.ConnectionSourceId?.Trim();
            var connectionSourceItemId =
                profile.ConnectionSourceItemId?.Trim();
            if (!ConnectionSourceDescriptor.IsStableIdentifier(
                    connectionSourceId) ||
                string.IsNullOrWhiteSpace(connectionSourceItemId))
            {
                profile.ConnectionSourceId = null;
                profile.ConnectionSourceItemId = null;
            }
            else
            {
                profile.ConnectionSourceId = connectionSourceId;
                profile.ConnectionSourceItemId = connectionSourceItemId;
            }

            var terminalBackendId = profile.TerminalBackendId;
            if (string.IsNullOrWhiteSpace(terminalBackendId))
            {
                profile.TerminalBackendId = null;
            }
            else if (terminalBackendId.Length <=
                NmTputty.Core.Terminal.TerminalBackendDescriptor
                    .MaximumIdentifierInputLength)
            {
                profile.TerminalBackendId = terminalBackendId.Trim();
            }

            profile.Name = string.IsNullOrWhiteSpace(profile.Name) ? "Server" : profile.Name.Trim();
            profile.Host = profile.Host?.Trim() ?? string.Empty;
            profile.Username = profile.Username?.Trim() ?? string.Empty;
            profile.PuttySessionName = profile.PuttySessionName?.Trim() ?? string.Empty;
            profile.ExtraArguments ??= string.Empty;
            profile.StartupScript ??= string.Empty;
            profile.AutoLoginDelaySeconds =
                ConnectionProfile.NormalizeAutoLoginDelaySeconds(
                    profile.AutoLoginDelaySeconds);
            profile.StartupScriptDelaySeconds =
                ConnectionProfile.NormalizeStartupScriptDelaySeconds(
                    profile.StartupScriptDelaySeconds);
            if (!Enum.IsDefined(profile.Protocol))
            {
                profile.Protocol = ConnectionProtocol.Ssh;
            }

            if (profile.Port is < 1 or > 65535)
            {
                profile.Port = null;
            }

            if (profile.FolderId is Guid folderId && !folders.ContainsKey(folderId))
            {
                profile.FolderId = null;
            }
        }

        var profileIds = document.Profiles.Select(profile => profile.Id).ToHashSet();
        document.OpenProfileIds = document.OpenProfileIds
            .Where(profileIds.Contains)
            .ToList();
        if (document.SchemaVersion <= 1 && document.OpenSessions.Count == 0)
        {
            document.OpenSessions = document.OpenProfileIds
                .Select(profileId =>
                {
                    var profile = document.Profiles.Single(item => item.Id == profileId);
                    return new OpenSessionState
                    {
                        ProfileId = profileId,
                        Title = profile.Name
                    };
                })
                .ToList();
        }

        var seenOpenSessionIds = new HashSet<Guid>();
        document.OpenSessions = document.OpenSessions
            .OfType<OpenSessionState>()
            .Where(session => profileIds.Contains(session.ProfileId))
            .Select(session =>
            {
                if (session.Id == Guid.Empty || !seenOpenSessionIds.Add(session.Id))
                {
                    session.Id = Guid.NewGuid();
                    seenOpenSessionIds.Add(session.Id);
                }

                var profile = document.Profiles.Single(item => item.Id == session.ProfileId);
                session.Title = string.IsNullOrWhiteSpace(session.Title)
                    ? profile.Name
                    : session.Title.Trim();
                return session;
            })
            .ToList();
        document.OpenProfileIds = document.OpenSessions
            .Select(session => session.ProfileId)
            .ToList();
        var openSessionIds = document.OpenSessions
            .Select(session => session.Id)
            .ToHashSet();
        if (document.ActiveSessionId is not Guid activeSessionId ||
            !openSessionIds.Contains(activeSessionId))
        {
            document.ActiveSessionId = document.OpenSessions
                .LastOrDefault()
                ?.Id;
        }

        document.DockLayout = new TerminalDockLayoutOperations().Normalize(
            document.DockLayout,
            openSessionIds);
        document.SchemaVersion = WorkspaceDocument.CurrentSchemaVersion;
    }

    private static void ValidateIdentityIds(
        IReadOnlyCollection<ConnectionFolder> folders,
        IReadOnlyCollection<ConnectionProfile> profiles)
    {
        if (folders.Any(folder => folder.Id == Guid.Empty) ||
            folders.Select(folder => folder.Id).Distinct().Count() !=
            folders.Count)
        {
            throw new InvalidDataException(
                "The workspace contains an empty or duplicate folder ID.");
        }

        if (profiles.Any(profile => profile.Id == Guid.Empty) ||
            profiles.Select(profile => profile.Id).Distinct().Count() !=
            profiles.Count)
        {
            throw new InvalidDataException(
                "The workspace contains an empty or duplicate profile ID.");
        }

        var profileIds = profiles
            .Select(profile => profile.Id)
            .ToHashSet();
        var crossKindId = folders
            .Select(folder => folder.Id)
            .FirstOrDefault(profileIds.Contains);
        if (crossKindId != Guid.Empty)
        {
            throw new InvalidDataException(
                $"Workspace ID '{crossKindId}' is used by both a folder and " +
                "a profile.");
        }
    }

    private static void BreakParentCycle(
        ConnectionFolder startingFolder,
        IReadOnlyDictionary<Guid, ConnectionFolder> folders)
    {
        var seen = new HashSet<Guid>();
        var current = startingFolder;
        while (true)
        {
            if (!seen.Add(current.Id))
            {
                startingFolder.ParentId = null;
                return;
            }

            if (current.ParentId is not Guid parentId ||
                !folders.TryGetValue(parentId, out current))
            {
                return;
            }
        }
    }

    private static double? FiniteOrNull(double? value)
    {
        return value is double number && double.IsFinite(number) ? number : null;
    }

    private static double ClampFinite(
        double value,
        double minimum,
        double maximum,
        double fallback)
    {
        return double.IsFinite(value) ? Math.Clamp(value, minimum, maximum) : fallback;
    }

    private static Dictionary<string, string> NormalizeTerminalBackendPaths(
        IReadOnlyDictionary<string, string>? paths)
    {
        const int maximumPathLength = 4_096;
        var normalized = new Dictionary<string, string>(
            StringComparer.OrdinalIgnoreCase);

        if (paths is null)
        {
            return normalized;
        }

        foreach (var pair in paths)
        {
            if (normalized.Count >=
                NmTputty.Core.Terminal.TerminalBackendCatalog.MaximumBackends)
            {
                break;
            }

            if (string.IsNullOrWhiteSpace(pair.Key)
                || pair.Key.Length >
                    NmTputty.Core.Terminal.TerminalBackendDescriptor
                        .MaximumIdentifierInputLength
                || string.IsNullOrWhiteSpace(pair.Value)
                || pair.Value.Length > maximumPathLength)
            {
                continue;
            }

            normalized[pair.Key.Trim().ToLowerInvariant()] = pair.Value.Trim();
        }

        return normalized;
    }

    private static Dictionary<HotkeyAction, string> NormalizeHotkeys(
        IReadOnlyDictionary<HotkeyAction, string>? configured)
    {
        var parser = new HotkeyParser();
        var defaults = HotkeyDefaults.Create();
        var normalized = new Dictionary<HotkeyAction, string>();
        var used = new HashSet<HotkeyGesture>();
        foreach (var action in Enum.GetValues<HotkeyAction>())
        {
            var value = configured is not null && configured.TryGetValue(action, out var candidate)
                ? candidate
                : defaults[action];
            if (string.IsNullOrWhiteSpace(value))
            {
                normalized[action] = string.Empty;
                continue;
            }

            if (!parser.TryParse(value, out var gesture, out _) || !used.Add(gesture))
            {
                if (!parser.TryParse(defaults[action], out var fallback, out _) || !used.Add(fallback))
                {
                    normalized[action] = string.Empty;
                    continue;
                }

                gesture = fallback;
            }

            normalized[action] = gesture.ToString();
        }

        return normalized;
    }

    private static Dictionary<TerminalLayoutMode, TerminalPaneLayout> NormalizeTerminalPaneLayouts(
        IReadOnlyDictionary<TerminalLayoutMode, TerminalPaneLayout>? layouts)
    {
        if (layouts is null)
        {
            return [];
        }

        return layouts
            .Where(pair => Enum.IsDefined(pair.Key) &&
                           pair.Key is not TerminalLayoutMode.Single and not TerminalLayoutMode.Docked)
            .ToDictionary(
                pair => pair.Key,
                pair => new TerminalPaneLayout
                {
                    ColumnWeights = NormalizePaneWeights(pair.Value?.ColumnWeights),
                    RowWeights = NormalizePaneWeights(pair.Value?.RowWeights)
                });
    }

    private static List<double> NormalizePaneWeights(IReadOnlyList<double>? weights)
    {
        return weights?
            .Take(MaximumPaneWeights)
            .Select(weight => double.IsFinite(weight) && weight > 0
                ? Math.Clamp(weight, 0.001, 1_000)
                : 1)
            .ToList() ?? [];
    }

    private sealed class BoundedReadStream(
        Stream inner,
        long maximumBytes) : Stream
    {
        private long _bytesRead;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => _bytesRead;

        public override long Position
        {
            get => _bytesRead;
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = inner.Read(
                buffer,
                offset,
                LimitReadCount(count));
            Record(read);
            return read;
        }

        public override int Read(Span<byte> buffer)
        {
            var read = inner.Read(
                buffer[..LimitReadCount(buffer.Length)]);
            Record(read);
            return read;
        }

        public override async Task<int> ReadAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken)
        {
            var read = await inner.ReadAsync(
                    buffer,
                    offset,
                    LimitReadCount(count),
                    cancellationToken)
                .ConfigureAwait(false);
            Record(read);
            return read;
        }

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            var read = await inner.ReadAsync(
                    buffer[..LimitReadCount(buffer.Length)],
                    cancellationToken)
                .ConfigureAwait(false);
            Record(read);
            return read;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException();
        }

        public override void SetLength(long value)
        {
            throw new NotSupportedException();
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
            }

            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            await inner.DisposeAsync().ConfigureAwait(false);
            GC.SuppressFinalize(this);
        }

        private int LimitReadCount(int requestedCount)
        {
            if (requestedCount < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(requestedCount));
            }

            var remainingWithSentinel = maximumBytes - _bytesRead + 1;
            return (int)Math.Min(requestedCount, remainingWithSentinel);
        }

        private void Record(int count)
        {
            _bytesRead += count;
            if (_bytesRead > maximumBytes)
            {
                throw WorkspaceTooLarge();
            }
        }
    }

    private sealed class BoundedWriteStream(
        Stream inner,
        long maximumBytes) : Stream
    {
        private long _bytesWritten;

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => _bytesWritten;

        public override long Position
        {
            get => _bytesWritten;
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
            inner.Flush();
        }

        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            return inner.FlushAsync(cancellationToken);
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            Reserve(count);
            inner.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            Reserve(buffer.Length);
            inner.Write(buffer);
        }

        public override Task WriteAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken)
        {
            Reserve(count);
            return inner.WriteAsync(
                buffer,
                offset,
                count,
                cancellationToken);
        }

        public override ValueTask WriteAsync(
            ReadOnlyMemory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            Reserve(buffer.Length);
            return inner.WriteAsync(buffer, cancellationToken);
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException();
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException();
        }

        public override void SetLength(long value)
        {
            throw new NotSupportedException();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
            }

            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            await inner.DisposeAsync().ConfigureAwait(false);
            GC.SuppressFinalize(this);
        }

        private void Reserve(int count)
        {
            if (count < 0 || _bytesWritten > maximumBytes - count)
            {
                throw WorkspaceTooLarge();
            }

            _bytesWritten += count;
        }
    }
}
