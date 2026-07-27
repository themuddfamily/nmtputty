namespace NmTputty.Core.Commands;

public sealed class ShellCommandDescriptor
{
    public const int MaximumIdLength = 64;
    public const int MaximumDisplayNameLength = 96;
    public const int MaximumCategoryLength = 48;
    public const int MaximumDescriptionLength = 256;
    public const int MaximumKeywordsLength = 256;
    public const int MaximumShortcutLength = 48;
    public const int MaximumUnavailableReasonLength = 160;

    public ShellCommandDescriptor(
        string id,
        string displayName,
        string category,
        string description,
        string keywords = "",
        string shortcut = "",
        bool isAvailable = true,
        string unavailableReason = "",
        bool changesPersistedState = false,
        bool requiresConfirmation = false)
    {
        Id = NormalizeRequired(
            id,
            nameof(id),
            MaximumIdLength);
        if (!ToolbarCommandPreferences.IsStableIdentifier(Id))
        {
            throw new ArgumentException(
                "Command identifiers must use lowercase letters, digits, " +
                "periods, and hyphens.",
                nameof(id));
        }

        DisplayName = NormalizeRequired(
            displayName,
            nameof(displayName),
            MaximumDisplayNameLength);
        Category = NormalizeRequired(
            category,
            nameof(category),
            MaximumCategoryLength);
        Description = NormalizeOptional(
            description,
            nameof(description),
            MaximumDescriptionLength);
        Keywords = NormalizeOptional(
            keywords,
            nameof(keywords),
            MaximumKeywordsLength);
        Shortcut = NormalizeOptional(
            shortcut,
            nameof(shortcut),
            MaximumShortcutLength);
        UnavailableReason = NormalizeOptional(
            unavailableReason,
            nameof(unavailableReason),
            MaximumUnavailableReasonLength);
        IsAvailable = isAvailable;
        ChangesPersistedState = changesPersistedState;
        RequiresConfirmation = requiresConfirmation;
    }

    public string Id { get; }

    public string DisplayName { get; }

    public string Category { get; }

    public string Description { get; }

    public string Keywords { get; }

    public string Shortcut { get; }

    public bool IsAvailable { get; }

    public string UnavailableReason { get; }

    public bool ChangesPersistedState { get; }

    public bool RequiresConfirmation { get; }

    public override string ToString()
    {
        return DisplayName;
    }

    private static string NormalizeRequired(
        string value,
        string parameterName,
        int maximumLength)
    {
        ArgumentNullException.ThrowIfNull(value, parameterName);
        var normalized = CollapseWhitespace(value);
        if (normalized.Length == 0)
        {
            throw new ArgumentException(
                "Value cannot be empty.",
                parameterName);
        }

        ValidateLength(normalized, parameterName, maximumLength);
        return normalized;
    }

    private static string NormalizeOptional(
        string? value,
        string parameterName,
        int maximumLength)
    {
        var normalized = CollapseWhitespace(value ?? string.Empty);
        ValidateLength(normalized, parameterName, maximumLength);
        return normalized;
    }

    private static string CollapseWhitespace(string value)
    {
        return string.Join(
            ' ',
            value.Split(
                (char[]?)null,
                StringSplitOptions.RemoveEmptyEntries |
                StringSplitOptions.TrimEntries));
    }

    private static void ValidateLength(
        string value,
        string parameterName,
        int maximumLength)
    {
        if (value.Length > maximumLength)
        {
            throw new ArgumentException(
                $"Value cannot exceed {maximumLength} characters.",
                parameterName);
        }
    }

}
