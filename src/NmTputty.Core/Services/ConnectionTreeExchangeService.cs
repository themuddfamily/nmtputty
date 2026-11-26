using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text;
using NmTputty.Core.Models;

namespace NmTputty.Core.Services;

public sealed class ConnectionTreeExchangeService
{
    private const long MaximumImportBytes =
        JsonWorkspaceStore.MaximumEncodedBytes;
    private const int MaximumItems =
        JsonWorkspaceStore.MaximumFolders +
        JsonWorkspaceStore.MaximumProfiles;
    private static readonly UTF8Encoding StrictUtf8 =
        new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        MaxDepth = JsonWorkspaceStore.MaximumDockDepth,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    public async Task ExportAsync(
        string filePath,
        IReadOnlyCollection<ConnectionFolder> folders,
        IReadOnlyCollection<ConnectionProfile> profiles,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(folders);
        ArgumentNullException.ThrowIfNull(profiles);
        cancellationToken.ThrowIfCancellationRequested();

        var encoded = SerializeBounded(
            CreateDocument(folders, profiles));

        var fullPath = Path.GetFullPath(filePath);
        var directory = Path.GetDirectoryName(fullPath)
            ?? throw new InvalidOperationException("The export path has no parent directory.");
        Directory.CreateDirectory(directory);
        var temporaryPath =
            fullPath + $".{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var stream = new FileStream(
                temporaryPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                4096,
                FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await stream.WriteAsync(
                        encoded.AsMemory(),
                        cancellationToken)
                    .ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, fullPath, true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    public string ExportToJson(
        IReadOnlyCollection<ConnectionFolder> folders,
        IReadOnlyCollection<ConnectionProfile> profiles)
    {
        ArgumentNullException.ThrowIfNull(folders);
        ArgumentNullException.ThrowIfNull(profiles);
        return StrictUtf8.GetString(
            SerializeBounded(
                CreateDocument(folders, profiles)));
    }

    public ConnectionTreeImport ImportFromJson(string json, Guid? targetFolderId = null)
    {
        ArgumentNullException.ThrowIfNull(json);
        if (json.Length > MaximumImportBytes ||
            GetEncodedByteCount(json) > MaximumImportBytes)
        {
            throw new InvalidDataException(
                $"The server-tree data exceeds the {MaximumImportBytes / (1024 * 1024)} MB limit.");
        }

        JsonNode node;
        try
        {
            node = JsonNode.Parse(
                    json,
                    documentOptions: new JsonDocumentOptions
                    {
                        AllowTrailingCommas = false,
                        CommentHandling = JsonCommentHandling.Disallow,
                        MaxDepth = JsonWorkspaceStore.MaximumDockDepth,
                    })
                ?? throw new InvalidDataException(
                    "The server-tree data is empty.");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("The server-tree data is not valid JSON.", exception);
        }

        JsonImportSecurityPolicy.RejectSecretFields(
            node,
            "server-tree clipboard data");
        ConnectionTreeDocument document;
        try
        {
            document = node.Deserialize<ConnectionTreeDocument>(
                    JsonOptions)
                ?? throw new InvalidDataException(
                    "The server-tree data is empty.");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                "The server-tree data has unknown or invalid fields.",
                exception);
        }

        return CreateImport(document, targetFolderId);
    }

    public async Task<ConnectionTreeImport> ImportAsync(
        string filePath,
        Guid? targetFolderId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        var fullPath = Path.GetFullPath(filePath);
        var file = new FileInfo(fullPath);
        if (!file.Exists)
        {
            throw new FileNotFoundException("The server-tree file does not exist.", fullPath);
        }

        if (file.Length > MaximumImportBytes)
        {
            throw new InvalidDataException(
                $"The server-tree file exceeds the {MaximumImportBytes / (1024 * 1024)} MB limit.");
        }

        await using var stream = file.OpenRead();
        var encoded = await ReadBoundedAsync(
                stream,
                cancellationToken)
            .ConfigureAwait(false);

        string json;
        try
        {
            json = StrictUtf8.GetString(encoded);
        }
        catch (DecoderFallbackException exception)
        {
            throw new InvalidDataException(
                "The server-tree file is not valid UTF-8.",
                exception);
        }

        return ImportFromJson(json, targetFolderId);
    }

    private static ConnectionTreeDocument CreateDocument(
        IReadOnlyCollection<ConnectionFolder> folders,
        IReadOnlyCollection<ConnectionProfile> profiles)
    {
        var document = new ConnectionTreeDocument
        {
            Folders = folders.Select(CloneFolder).ToList(),
            Profiles = profiles.Select(profile => profile.Copy()).ToList()
        };
        Validate(document);
        return document;
    }

    private static byte[] SerializeBounded(
        ConnectionTreeDocument document)
    {
        return BoundedJsonSerialization.SerializeToUtf8Bytes(
            document,
            JsonOptions,
            MaximumImportBytes,
            TooLarge);
    }

    private static async Task<byte[]> ReadBoundedAsync(
        Stream stream,
        CancellationToken cancellationToken)
    {
        using var memory = new MemoryStream();
        var buffer = new byte[64 * 1024];
        while (true)
        {
            var read = await stream.ReadAsync(
                    buffer.AsMemory(),
                    cancellationToken)
                .ConfigureAwait(false);
            if (read == 0)
            {
                return memory.ToArray();
            }

            if (memory.Length > MaximumImportBytes - read)
            {
                throw TooLarge();
            }

            memory.Write(buffer, 0, read);
        }
    }

    private static int GetEncodedByteCount(string json)
    {
        try
        {
            return StrictUtf8.GetByteCount(json);
        }
        catch (EncoderFallbackException exception)
        {
            throw new InvalidDataException(
                "The server-tree data contains invalid Unicode.",
                exception);
        }
    }

    private static InvalidDataException TooLarge()
    {
        return new InvalidDataException(
            $"The server-tree data exceeds the " +
            $"{MaximumImportBytes / (1024 * 1024)} MB limit.");
    }

    private static ConnectionTreeImport CreateImport(
        ConnectionTreeDocument document,
        Guid? targetFolderId)
    {
        if (document.SchemaVersion > ConnectionTreeDocument.CurrentSchemaVersion)
        {
            throw new InvalidDataException(
                $"Server-tree schema {document.SchemaVersion} is newer than supported schema " +
                $"{ConnectionTreeDocument.CurrentSchemaVersion}.");
        }

        document.Folders ??= [];
        document.Profiles ??= [];
        Validate(document);

        var folderIdMap = document.Folders.ToDictionary(folder => folder.Id, _ => Guid.NewGuid());
        var folders = document.Folders.Select(folder => new ConnectionFolder
        {
            Id = folderIdMap[folder.Id],
            ParentId = folder.ParentId is Guid parentId
                ? folderIdMap[parentId]
                : targetFolderId,
            Name = folder.Name.Trim(),
            IsExpanded = folder.IsExpanded,
            Color = FolderColorTags.Normalize(folder.Color),
        }).ToArray();
        var profiles = document.Profiles.Select(profile =>
        {
            var imported = profile.Copy();
            imported.Id = Guid.NewGuid();
            imported.FolderId = profile.FolderId is Guid folderId
                ? folderIdMap[folderId]
                : targetFolderId;
            imported.Name = imported.Name.Trim();
            imported.Host = imported.Host.Trim();
            imported.Username = imported.Username.Trim();
            imported.PuttySessionName = imported.PuttySessionName.Trim();
            imported.AutoLoginEnabled = false;
            imported.AutoLoginDelaySeconds =
                ConnectionProfile.NormalizeAutoLoginDelaySeconds(
                    imported.AutoLoginDelaySeconds);
            imported.StartupScriptDelaySeconds =
                ConnectionProfile.NormalizeStartupScriptDelaySeconds(
                    imported.StartupScriptDelaySeconds);
            return imported;
        }).ToArray();

        return new ConnectionTreeImport(folders, profiles);
    }

    private static void Validate(ConnectionTreeDocument document)
    {
        JsonWorkspaceStore.ValidateBounds(new WorkspaceDocument
        {
            Folders = document.Folders,
            Profiles = document.Profiles,
        });

        if ((long)document.Folders.Count + document.Profiles.Count > MaximumItems)
        {
            throw new InvalidDataException($"A server tree may contain at most {MaximumItems:N0} items.");
        }

        if (document.Folders.Select(folder => folder.Id).Distinct().Count() != document.Folders.Count)
        {
            throw new InvalidDataException("The server tree contains duplicate folder IDs.");
        }

        if (document.Profiles.Select(profile => profile.Id).Distinct().Count() != document.Profiles.Count)
        {
            throw new InvalidDataException("The server tree contains duplicate profile IDs.");
        }

        var folders = document.Folders.ToDictionary(folder => folder.Id);
        foreach (var folder in document.Folders)
        {
            if (folder.Id == Guid.Empty)
            {
                throw new InvalidDataException("A folder has an empty ID.");
            }

            if (string.IsNullOrWhiteSpace(folder.Name))
            {
                throw new InvalidDataException("A folder has no name.");
            }

            if (folder.ParentId is Guid parentId && !folders.ContainsKey(parentId))
            {
                throw new InvalidDataException($"Folder '{folder.Name}' refers to a missing parent.");
            }

            EnsureAcyclic(folder, folders);
        }

        foreach (var profile in document.Profiles)
        {
            if (profile.Id == Guid.Empty)
            {
                throw new InvalidDataException("A profile has an empty ID.");
            }

            if (string.IsNullOrWhiteSpace(profile.Name))
            {
                throw new InvalidDataException("A profile has no name.");
            }

            if (string.IsNullOrWhiteSpace(profile.Host) &&
                string.IsNullOrWhiteSpace(profile.PuttySessionName))
            {
                throw new InvalidDataException(
                    $"Profile '{profile.Name}' has neither a host nor a saved PuTTY session.");
            }

            if (profile.Port is < 1 or > 65535)
            {
                throw new InvalidDataException($"Profile '{profile.Name}' has an invalid port.");
            }

            if (profile.FolderId is Guid folderId && !folders.ContainsKey(folderId))
            {
                throw new InvalidDataException($"Profile '{profile.Name}' refers to a missing folder.");
            }
        }
    }

    private static void EnsureAcyclic(
        ConnectionFolder folder,
        IReadOnlyDictionary<Guid, ConnectionFolder> folders)
    {
        var seen = new HashSet<Guid> { folder.Id };
        var current = folder;
        while (current.ParentId is Guid parentId)
        {
            if (!seen.Add(parentId))
            {
                throw new InvalidDataException($"Folder '{folder.Name}' is part of a parent cycle.");
            }

            current = folders[parentId];
        }
    }

    private static ConnectionFolder CloneFolder(ConnectionFolder folder)
    {
        return new ConnectionFolder
        {
            Id = folder.Id,
            ParentId = folder.ParentId,
            Name = folder.Name,
            IsExpanded = folder.IsExpanded,
            Color = folder.Color,
        };
    }

}
