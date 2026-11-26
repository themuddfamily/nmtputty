using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using NmTputty.Core.Models;

namespace NmTputty.Core.Services;

public sealed class UnsupportedServerTreeTransferVersionException(int version)
    : InvalidOperationException(
        $"Server-tree transfer version '{version}' is not supported.")
{
    public int Version { get; } = version;
}

public sealed class ServerTreeTransferService
{
    public const string FormatName = "NmTputty.ServerTree";
    public const int CurrentVersion = 1;
    public const int MaximumEncodedBytes = 2 * 1024 * 1024;
    public const int MaximumFolders = 4096;
    public const int MaximumProfiles = 4096;
    public const int MaximumJsonDepth = 64;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        MaxDepth = MaximumJsonDepth,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    public string Export(
        WorkspaceDocument document,
        DateTimeOffset? exportedAt = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        JsonWorkspaceStore.ValidateBounds(new WorkspaceDocument
        {
            Folders = document.Folders,
            Profiles = document.Profiles,
        });

        var folders = document.Folders?
            .Select(CloneFolder)
            .ToArray() ?? [];
        var profiles = document.Profiles?
            .Select(profile =>
            {
                var copy = profile.Copy();
                copy.AutoLoginEnabled = false;
                return copy;
            })
            .ToArray() ?? [];
        ValidateCounts(folders.Length, profiles.Length);

        var envelope = new TransferEnvelope
        {
            Format = FormatName,
            Version = CurrentVersion,
            ExportedAt = (exportedAt ?? DateTimeOffset.UtcNow)
                .ToUniversalTime()
                .ToString("O"),
            Payload = new TransferPayload
            {
                Folders = folders,
                Profiles = profiles,
            },
        };
        var encoded = BoundedJsonSerialization.SerializeToUtf8Bytes(
            envelope,
            SerializerOptions,
            MaximumEncodedBytes,
            TooLarge);
        return Encoding.UTF8.GetString(encoded);
    }

    public WorkspaceDocument Import(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        ValidateEncodedSize(json);

        JsonNode rootNode;
        try
        {
            rootNode = JsonNode.Parse(
                json,
                documentOptions: new JsonDocumentOptions
                {
                    AllowTrailingCommas = false,
                    CommentHandling = JsonCommentHandling.Disallow,
                    MaxDepth = MaximumJsonDepth,
                })
                ?? throw new InvalidDataException(
                    "The server-tree transfer document is empty.");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                "The server-tree transfer document is not valid JSON.",
                exception);
        }

        if (rootNode is not JsonObject root)
        {
            throw new InvalidDataException(
                "The server-tree transfer root must be an object.");
        }

        EnsureOnlyProperties(
            root,
            ["format", "version", "exportedAt", "payload"],
            "root");
        var format = ReadRequiredString(root, "format");
        if (!string.Equals(format, FormatName, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"The transfer format must be '{FormatName}'.");
        }

        var version = ReadRequiredInt(root, "version");
        if (version != CurrentVersion)
        {
            throw new UnsupportedServerTreeTransferVersionException(version);
        }

        if (root["payload"] is not JsonObject payload)
        {
            throw new InvalidDataException(
                "The server-tree transfer payload must be an object.");
        }

        EnsureOnlyProperties(
            payload,
            ["folders", "profiles"],
            "payload");
        var folders = RequireArray(payload["folders"], "payload.folders");
        var profiles = RequireArray(payload["profiles"], "payload.profiles");
        ValidateCounts(folders.Count, profiles.Count);
        JsonImportSecurityPolicy.RejectSecretFields(
            payload,
            "a server-tree transfer");

        var workspaceNode = new JsonObject
        {
            ["schemaVersion"] = WorkspaceDocument.CurrentSchemaVersion,
            ["folders"] = folders.DeepClone(),
            ["profiles"] = profiles.DeepClone(),
            ["openProfileIds"] = new JsonArray(),
            ["openSessions"] = new JsonArray(),
            ["dockLayout"] = null,
        };

        try
        {
            var document =
                workspaceNode.Deserialize<WorkspaceDocument>(SerializerOptions)
                ?? throw new InvalidDataException(
                    "The server-tree transfer payload could not be read.");
            foreach (var folder in document.Folders)
            {
                folder.Color = FolderColorTags.Normalize(folder.Color);
            }

            foreach (var profile in document.Profiles)
            {
                profile.AutoLoginEnabled = false;
                profile.AutoLoginDelaySeconds =
                    ConnectionProfile.NormalizeAutoLoginDelaySeconds(
                        profile.AutoLoginDelaySeconds);
                profile.StartupScriptDelaySeconds =
                    ConnectionProfile.NormalizeStartupScriptDelaySeconds(
                        profile.StartupScriptDelaySeconds);
            }

            JsonWorkspaceStore.ValidateBounds(document);
            return document;
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                "The server-tree transfer payload is invalid.",
                exception);
        }
    }

    private static JsonArray RequireArray(JsonNode? node, string path)
    {
        return node as JsonArray ??
            throw new InvalidDataException(
                $"The server-tree transfer field '{path}' must be an array.");
    }

    private static int ReadRequiredInt(JsonObject root, string name)
    {
        try
        {
            return root[name]?.GetValue<int>() ??
                throw new InvalidDataException(
                    $"The server-tree transfer field '{name}' is required.");
        }
        catch (InvalidOperationException exception)
        {
            throw new InvalidDataException(
                $"The server-tree transfer field '{name}' must be an integer.",
                exception);
        }
    }

    private static string ReadRequiredString(JsonObject root, string name)
    {
        try
        {
            return root[name]?.GetValue<string>() ??
                throw new InvalidDataException(
                    $"The server-tree transfer field '{name}' is required.");
        }
        catch (InvalidOperationException exception)
        {
            throw new InvalidDataException(
                $"The server-tree transfer field '{name}' must be a string.",
                exception);
        }
    }

    private static void EnsureOnlyProperties(
        JsonObject value,
        IReadOnlyCollection<string> allowedProperties,
        string path)
    {
        var allowed = allowedProperties.ToHashSet(
            StringComparer.OrdinalIgnoreCase);
        var unexpected = value
            .Select(property => property.Key)
            .FirstOrDefault(property => !allowed.Contains(property));
        if (unexpected is not null)
        {
            throw new InvalidDataException(
                $"The server-tree transfer field '{path}.{unexpected}' " +
                "is not supported.");
        }
    }

    private static void ValidateCounts(
        int folderCount,
        int profileCount)
    {
        if (folderCount > MaximumFolders)
        {
            throw new InvalidDataException(
                $"A server-tree transfer cannot contain more than " +
                $"{MaximumFolders} folders.");
        }

        if (profileCount > MaximumProfiles)
        {
            throw new InvalidDataException(
                $"A server-tree transfer cannot contain more than " +
                $"{MaximumProfiles} profiles.");
        }
    }

    private static void ValidateEncodedSize(string json)
    {
        if (Encoding.UTF8.GetByteCount(json) > MaximumEncodedBytes)
        {
            throw TooLarge();
        }
    }

    private static InvalidDataException TooLarge()
    {
        return new InvalidDataException(
            $"A server-tree transfer cannot exceed " +
            $"{MaximumEncodedBytes} encoded bytes.");
    }

    private static ConnectionFolder CloneFolder(
        ConnectionFolder folder)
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

    private sealed class TransferEnvelope
    {
        public string Format { get; init; } = FormatName;

        public int Version { get; init; } = CurrentVersion;

        public string ExportedAt { get; init; } = string.Empty;

        public TransferPayload Payload { get; init; } = new();
    }

    private sealed class TransferPayload
    {
        public IReadOnlyList<ConnectionFolder> Folders { get; init; } = [];

        public IReadOnlyList<ConnectionProfile> Profiles { get; init; } = [];
    }

}
