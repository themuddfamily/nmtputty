using System.Text.Json;
using System.Text.Json.Serialization;

namespace NmTputty.Core.Models;

public sealed class ConnectionFolder
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid? ParentId { get; set; }

    public string Name { get; set; } = "New folder";

    public bool IsExpanded { get; set; } = true;

    /// <summary>
    /// Optional colour tag (schema 12), inherited by the servers and folders
    /// it contains. Untagged folders omit the field so exported trees stay
    /// readable by earlier versions.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [JsonConverter(typeof(FolderColorTagJsonConverter))]
    public FolderColorTag Color { get; set; }
}

/// <summary>
/// Persists <see cref="FolderColorTag"/> as a camel-case name ("red") in every
/// serializer, including those without a global enum converter.
/// </summary>
public sealed class FolderColorTagJsonConverter()
    : JsonStringEnumConverter<FolderColorTag>(JsonNamingPolicy.CamelCase, allowIntegerValues: false);
