using System.Globalization;
using System.Text;
using System.Xml;
using NmTputty.Core.Models;

namespace NmTputty.Core.Services;

public sealed record MtputtyXmlImportResult(
    WorkspaceDocument Workspace,
    int IgnoredCredentialFields,
    int IgnoredCommandLineFields,
    int IgnoredAutomationFields,
    int SkippedUnsupportedNodes,
    int SkippedInvalidProfiles,
    int DefaultedProtocolProfiles);

/// <summary>
/// Imports the documented-on-disk MTPuTTY XML tree without importing secrets,
/// free-form command lines, scripts, application settings, or layout state.
/// MTPuTTY does not publish a schema, so this reader intentionally supports
/// only the common Servers/Putty/Node structure.
/// </summary>
public sealed class MtputtyXmlImportService
{
    public const int MaximumInputBytes = 2 * 1024 * 1024;
    public const int MaximumXmlDepth = 64;
    public const int MaximumElements = 32 * 1024;
    public const int MaximumFieldCharacters = 4096;

    public MtputtyXmlImportResult Import(string xml)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(xml);
        if (Encoding.UTF8.GetByteCount(xml) > MaximumInputBytes)
        {
            throw InputTooLarge();
        }

        using var textReader = new StringReader(xml);
        return Import(textReader);
    }

    public async Task<MtputtyXmlImportResult> ImportFileAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = Path.GetFullPath(path);
        if (string.IsNullOrWhiteSpace(Path.GetFileName(fullPath)))
        {
            throw new ArgumentException(
                "An MTPuTTY import path must include a file name.",
                nameof(path));
        }

        return await Task.Run(
                () =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    using var stream = new FileStream(
                        fullPath,
                        FileMode.Open,
                        FileAccess.Read,
                        FileShare.Read,
                        bufferSize: 64 * 1024,
                        options: FileOptions.SequentialScan);
                    if (stream.Length > MaximumInputBytes)
                    {
                        throw InputTooLarge();
                    }

                    return Import(stream, cancellationToken);
                },
                cancellationToken)
            .ConfigureAwait(false);
    }

    private static MtputtyXmlImportResult Import(
        TextReader input,
        CancellationToken cancellationToken = default)
    {
        using var reader = XmlReader.Create(input, CreateReaderSettings());
        return Import(reader, cancellationToken);
    }

    private static MtputtyXmlImportResult Import(
        Stream input,
        CancellationToken cancellationToken)
    {
        using var reader = XmlReader.Create(input, CreateReaderSettings());
        return Import(reader, cancellationToken);
    }

    private static MtputtyXmlImportResult Import(
        XmlReader reader,
        CancellationToken cancellationToken)
    {
        var context = new ImportContext(cancellationToken);
        try
        {
            while (Read(reader, context))
            {
                if (reader.NodeType != XmlNodeType.Element ||
                    !NameIs(reader, "Servers"))
                {
                    continue;
                }

                if (context.FoundServers)
                {
                    throw new InvalidDataException(
                        "The MTPuTTY XML contains more than one Servers section.");
                }

                context.FoundServers = true;
                ReadServers(reader, context);
            }
        }
        catch (XmlException exception)
        {
            throw new InvalidDataException(
                "The file is not valid, safe MTPuTTY XML.",
                exception);
        }

        if (!context.FoundServers)
        {
            throw new InvalidDataException(
                "The MTPuTTY XML does not contain a Servers section.");
        }

        if (!context.FoundPuttyTree)
        {
            throw new InvalidDataException(
                "The MTPuTTY Servers section does not contain a Putty tree.");
        }

        var workspace = new WorkspaceDocument
        {
            Folders = context.Folders,
            Profiles = context.Profiles,
            ShellPreferences = new ShellPreferences
            {
                TreeSort = SessionTreeSortPreference.Manual,
                SortFoldersFirst = false,
                ManualTreeItemOrder = context.TreeItemOrder.ToArray(),
            },
        };
        JsonWorkspaceStore.ValidateBounds(workspace);
        return new MtputtyXmlImportResult(
            workspace,
            context.IgnoredCredentialFields,
            context.IgnoredCommandLineFields,
            context.IgnoredAutomationFields,
            context.SkippedUnsupportedNodes,
            context.SkippedInvalidProfiles,
            context.DefaultedProtocolProfiles);
    }

    private static XmlReaderSettings CreateReaderSettings()
    {
        return new XmlReaderSettings
        {
            CheckCharacters = true,
            CloseInput = false,
            ConformanceLevel = ConformanceLevel.Document,
            DtdProcessing = DtdProcessing.Prohibit,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            IgnoreWhitespace = true,
            MaxCharactersFromEntities = 0,
            MaxCharactersInDocument = MaximumInputBytes,
            XmlResolver = null,
        };
    }

    private static void ReadServers(XmlReader reader, ImportContext context)
    {
        var depth = reader.Depth;
        if (reader.IsEmptyElement)
        {
            return;
        }

        while (Read(reader, context))
        {
            if (IsEnd(reader, depth))
            {
                return;
            }

            if (reader.NodeType != XmlNodeType.Element ||
                reader.Depth != depth + 1)
            {
                continue;
            }

            if (NameIs(reader, "Putty"))
            {
                if (context.FoundPuttyTree)
                {
                    throw new InvalidDataException(
                        "The MTPuTTY Servers section contains more than one " +
                        "Putty tree.");
                }

                context.FoundPuttyTree = true;
                ReadPuttyTree(reader, context);
            }
            else
            {
                SkipElement(reader, context);
            }
        }

        throw UnexpectedEnd();
    }

    private static void ReadPuttyTree(XmlReader reader, ImportContext context)
    {
        var depth = reader.Depth;
        if (reader.IsEmptyElement)
        {
            return;
        }

        while (Read(reader, context))
        {
            if (IsEnd(reader, depth))
            {
                return;
            }

            if (reader.NodeType != XmlNodeType.Element ||
                reader.Depth != depth + 1)
            {
                continue;
            }

            if (NameIs(reader, "Node"))
            {
                ReadNode(reader, context, parentFolderId: null);
            }
            else
            {
                SkipElement(reader, context);
            }
        }

        throw UnexpectedEnd();
    }

    private static void ReadNode(
        XmlReader reader,
        ImportContext context,
        Guid? parentFolderId)
    {
        context.NodeCount++;
        if (context.NodeCount >
            ServerTreeTransferService.MaximumFolders +
            ServerTreeTransferService.MaximumProfiles)
        {
            throw new InvalidDataException(
                "The MTPuTTY tree contains too many folders and servers.");
        }

        var type = ReadAttribute(reader, "Type");
        switch (type)
        {
            case "0":
                ReadFolder(reader, context, parentFolderId);
                break;
            case "1":
                ReadProfile(reader, context, parentFolderId);
                break;
            default:
                context.SkippedUnsupportedNodes++;
                SkipElement(reader, context);
                break;
        }
    }

    private static void ReadFolder(
        XmlReader reader,
        ImportContext context,
        Guid? parentFolderId)
    {
        if (context.Folders.Count >= ServerTreeTransferService.MaximumFolders)
        {
            throw new InvalidDataException(
                $"An MTPuTTY import cannot contain more than " +
                $"{ServerTreeTransferService.MaximumFolders} folders.");
        }

        var folder = new ConnectionFolder
        {
            Id = Guid.NewGuid(),
            ParentId = parentFolderId,
            Name = "Imported folder",
        };
        context.Folders.Add(folder);
        context.TreeItemOrder.Add(folder.Id);

        var depth = reader.Depth;
        if (reader.IsEmptyElement)
        {
            return;
        }

        var seenDisplayName = false;
        while (Read(reader, context))
        {
            if (IsEnd(reader, depth))
            {
                return;
            }

            if (reader.NodeType != XmlNodeType.Element ||
                reader.Depth != depth + 1)
            {
                continue;
            }

            if (NameIs(reader, "Node"))
            {
                ReadNode(reader, context, folder.Id);
                continue;
            }

            if (NameIs(reader, "DisplayName"))
            {
                if (seenDisplayName)
                {
                    throw DuplicateField("DisplayName");
                }

                seenDisplayName = true;
                var name = ReadTextElement(reader, context).Trim();
                if (!string.IsNullOrWhiteSpace(name))
                {
                    folder.Name = name;
                }

                continue;
            }

            SkipLegacyField(reader, context);
        }

        throw UnexpectedEnd();
    }

    private static void ReadProfile(
        XmlReader reader,
        ImportContext context,
        Guid? parentFolderId)
    {
        if (context.Profiles.Count >= ServerTreeTransferService.MaximumProfiles)
        {
            throw new InvalidDataException(
                $"An MTPuTTY import cannot contain more than " +
                $"{ServerTreeTransferService.MaximumProfiles} servers.");
        }

        var fields = new Dictionary<string, string>(
            StringComparer.OrdinalIgnoreCase);
        var depth = reader.Depth;
        if (!reader.IsEmptyElement)
        {
            while (Read(reader, context))
            {
                if (IsEnd(reader, depth))
                {
                    break;
                }

                if (reader.NodeType != XmlNodeType.Element ||
                    reader.Depth != depth + 1)
                {
                    continue;
                }

                if (NameIs(reader, "Node"))
                {
                    throw new InvalidDataException(
                        "An MTPuTTY server node cannot contain another Node.");
                }

                var fieldName = reader.LocalName;
                if (IsStructuredProfileField(fieldName))
                {
                    if (fields.ContainsKey(fieldName))
                    {
                        throw DuplicateField(fieldName);
                    }

                    fields.Add(
                        fieldName,
                        ReadTextElement(reader, context).Trim());
                }
                else
                {
                    SkipLegacyField(reader, context);
                }
            }
        }

        var profile = CreateProfile(fields, parentFolderId, context);
        if (profile is null)
        {
            context.SkippedInvalidProfiles++;
            return;
        }

        context.Profiles.Add(profile);
        context.TreeItemOrder.Add(profile.Id);
    }

    private static ConnectionProfile? CreateProfile(
        IReadOnlyDictionary<string, string> fields,
        Guid? parentFolderId,
        ImportContext context)
    {
        var savedSession = ReadField(fields, "SavedSession");
        var displayName = ReadField(fields, "DisplayName");
        var serverName = ReadField(fields, "ServerName");
        var username = ReadField(fields, "UserName");
        var connectionTypeText = ReadField(fields, "PuttyConType");
        var portText = ReadField(fields, "Port");

        if (string.IsNullOrWhiteSpace(serverName) &&
            string.IsNullOrWhiteSpace(savedSession))
        {
            return null;
        }

        var name = FirstNonEmpty(displayName, serverName, savedSession);
        if (name is null)
        {
            return null;
        }

        var connectionType = 0;
        if (!string.IsNullOrEmpty(connectionTypeText) &&
            !int.TryParse(
                connectionTypeText,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out connectionType))
        {
            throw new InvalidDataException(
                "An MTPuTTY PuttyConType field is not an integer.");
        }

        ConnectionProtocol protocol;
        switch (connectionType)
        {
            case 0:
                protocol = ConnectionProtocol.Ssh;
                context.DefaultedProtocolProfiles++;
                break;
            case 1:
                protocol = ConnectionProtocol.Raw;
                break;
            case 2:
                protocol = ConnectionProtocol.Telnet;
                break;
            case 3:
                protocol = ConnectionProtocol.Rlogin;
                break;
            case 4:
                protocol = ConnectionProtocol.Ssh;
                break;
            case 5:
                protocol = ConnectionProtocol.Serial;
                break;
            default:
                return null;
        }

        int? port = null;
        if (!string.IsNullOrEmpty(portText))
        {
            if (!int.TryParse(
                    portText,
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var parsedPort))
            {
                throw new InvalidDataException(
                    "An MTPuTTY Port field is not an integer.");
            }

            if (parsedPort is < 0 or > 65535)
            {
                throw new InvalidDataException(
                    "An MTPuTTY Port field must be between 0 and 65535.");
            }

            port = parsedPort == 0 ? null : parsedPort;
        }

        return new ConnectionProfile
        {
            Id = Guid.NewGuid(),
            FolderId = parentFolderId,
            Name = name,
            Host = serverName,
            Protocol = protocol,
            Port = port,
            Username = username,
            PuttySessionName = savedSession,
            ExtraArguments = string.Empty,
            StartupScript = string.Empty,
            AutoReconnect = false,
            IncludeInBatch = true,
        };
    }

    private static void SkipLegacyField(
        XmlReader reader,
        ImportContext context)
    {
        if (LooksLikeCredentialField(reader.LocalName))
        {
            context.IgnoredCredentialFields++;
        }
        else if (NameIs(reader, "CLParams"))
        {
            context.IgnoredCommandLineFields++;
        }
        else if (reader.LocalName.Contains(
                     "script",
                     StringComparison.OrdinalIgnoreCase))
        {
            context.IgnoredAutomationFields++;
        }

        SkipElement(reader, context);
    }

    private static bool LooksLikeCredentialField(string fieldName)
    {
        var normalized = fieldName
            .Replace("_", string.Empty, StringComparison.Ordinal)
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .ToLowerInvariant();
        return normalized.Contains("password", StringComparison.Ordinal) ||
            normalized.Contains("secret", StringComparison.Ordinal) ||
            normalized.EndsWith("token", StringComparison.Ordinal) ||
            normalized.Contains("credential", StringComparison.Ordinal);
    }

    private static bool IsStructuredProfileField(string fieldName)
    {
        return fieldName.Equals(
                   "SavedSession",
                   StringComparison.OrdinalIgnoreCase) ||
            fieldName.Equals(
                "DisplayName",
                StringComparison.OrdinalIgnoreCase) ||
            fieldName.Equals(
                "ServerName",
                StringComparison.OrdinalIgnoreCase) ||
            fieldName.Equals(
                "PuttyConType",
                StringComparison.OrdinalIgnoreCase) ||
            fieldName.Equals("Port", StringComparison.OrdinalIgnoreCase) ||
            fieldName.Equals("UserName", StringComparison.OrdinalIgnoreCase);
    }

    private static string ReadTextElement(
        XmlReader reader,
        ImportContext context)
    {
        var depth = reader.Depth;
        if (reader.IsEmptyElement)
        {
            return string.Empty;
        }

        var builder = new StringBuilder();
        while (Read(reader, context))
        {
            if (IsEnd(reader, depth))
            {
                var value = builder.ToString();
                if (value.Any(char.IsControl))
                {
                    throw new InvalidDataException(
                        "An MTPuTTY structured field contains control " +
                        "characters.");
                }

                return value;
            }

            switch (reader.NodeType)
            {
                case XmlNodeType.Text:
                case XmlNodeType.CDATA:
                case XmlNodeType.Whitespace:
                case XmlNodeType.SignificantWhitespace:
                    if (builder.Length + reader.Value.Length >
                        MaximumFieldCharacters)
                    {
                        throw new InvalidDataException(
                            $"An MTPuTTY field cannot exceed " +
                            $"{MaximumFieldCharacters} characters.");
                    }

                    builder.Append(reader.Value);
                    break;
                case XmlNodeType.Element:
                    throw new InvalidDataException(
                        $"The MTPuTTY field '{reader.LocalName}' has unexpected " +
                        "nested XML.");
            }
        }

        throw UnexpectedEnd();
    }

    private static void SkipElement(
        XmlReader reader,
        ImportContext context)
    {
        var depth = reader.Depth;
        if (reader.IsEmptyElement)
        {
            return;
        }

        while (Read(reader, context))
        {
            if (IsEnd(reader, depth))
            {
                return;
            }
        }

        throw UnexpectedEnd();
    }

    private static bool Read(XmlReader reader, ImportContext context)
    {
        context.CancellationToken.ThrowIfCancellationRequested();
        if (!reader.Read())
        {
            return false;
        }

        if (reader.Depth > MaximumXmlDepth)
        {
            throw new InvalidDataException(
                $"MTPuTTY XML cannot exceed a depth of {MaximumXmlDepth}.");
        }

        if (reader.NodeType == XmlNodeType.Element)
        {
            context.ElementCount++;
            if (context.ElementCount > MaximumElements)
            {
                throw new InvalidDataException(
                    $"MTPuTTY XML cannot contain more than " +
                    $"{MaximumElements} elements.");
            }
        }

        return true;
    }

    private static bool IsEnd(XmlReader reader, int depth)
    {
        return reader.NodeType == XmlNodeType.EndElement &&
            reader.Depth == depth;
    }

    private static bool NameIs(XmlReader reader, string expected)
    {
        return reader.LocalName.Equals(
            expected,
            StringComparison.OrdinalIgnoreCase);
    }

    private static string? ReadAttribute(XmlReader reader, string name)
    {
        if (!reader.HasAttributes)
        {
            return null;
        }

        while (reader.MoveToNextAttribute())
        {
            if (reader.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                var value = reader.Value;
                if (value.Length > MaximumFieldCharacters ||
                    value.Any(char.IsControl))
                {
                    throw new InvalidDataException(
                        $"The MTPuTTY attribute '{name}' is invalid.");
                }

                reader.MoveToElement();
                return value.Trim();
            }
        }

        reader.MoveToElement();
        return null;
    }

    private static string ReadField(
        IReadOnlyDictionary<string, string> fields,
        string name)
    {
        return fields.TryGetValue(name, out var value)
            ? value
            : string.Empty;
    }

    private static string? FirstNonEmpty(params string[] values)
    {
        return values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
    }

    private static InvalidDataException DuplicateField(string name)
    {
        return new InvalidDataException(
            $"The MTPuTTY node contains more than one '{name}' field.");
    }

    private static InvalidDataException InputTooLarge()
    {
        return new InvalidDataException(
            $"An MTPuTTY XML import cannot exceed {MaximumInputBytes} bytes.");
    }

    private static InvalidDataException UnexpectedEnd()
    {
        return new InvalidDataException(
            "The MTPuTTY XML ended before the current element was closed.");
    }

    private sealed class ImportContext(CancellationToken cancellationToken)
    {
        public CancellationToken CancellationToken { get; } =
            cancellationToken;

        public List<ConnectionFolder> Folders { get; } = [];

        public List<ConnectionProfile> Profiles { get; } = [];

        public List<Guid> TreeItemOrder { get; } = [];

        public bool FoundServers { get; set; }

        public bool FoundPuttyTree { get; set; }

        public int ElementCount { get; set; }

        public int NodeCount { get; set; }

        public int IgnoredCredentialFields { get; set; }

        public int IgnoredCommandLineFields { get; set; }

        public int IgnoredAutomationFields { get; set; }

        public int SkippedUnsupportedNodes { get; set; }

        public int SkippedInvalidProfiles { get; set; }

        public int DefaultedProtocolProfiles { get; set; }
    }
}
