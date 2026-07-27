namespace NmTputty.Core.Commands;

public static class CommandPaletteSearch
{
    public const int MaximumCatalogSize = 256;
    public const int MaximumQueryLength = 128;
    public const int MaximumResultCount = 100;
    public const int DefaultResultCount = 60;

    public static IReadOnlyList<ShellCommandDescriptor> Filter(
        IEnumerable<ShellCommandDescriptor> commands,
        string? query,
        int maximumResults = DefaultResultCount)
    {
        ArgumentNullException.ThrowIfNull(commands);
        if (maximumResults is < 1 or > MaximumResultCount)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maximumResults),
                maximumResults,
                $"Result count must be between 1 and {MaximumResultCount}.");
        }

        var catalog = commands
            .Take(MaximumCatalogSize + 1)
            .ToArray();
        if (catalog.Length > MaximumCatalogSize)
        {
            throw new ArgumentException(
                $"Command catalog cannot exceed {MaximumCatalogSize} entries.",
                nameof(commands));
        }

        if (catalog.Any(command => command is null))
        {
            throw new ArgumentException(
                "Command catalog cannot contain null entries.",
                nameof(commands));
        }

        var duplicate = catalog
            .GroupBy(command => command.Id, StringComparer.Ordinal)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicate is not null)
        {
            throw new ArgumentException(
                $"Command catalog contains duplicate identifier " +
                $"'{duplicate.Key}'.",
                nameof(commands));
        }

        var normalizedQuery = NormalizeQuery(query);
        var tokens = normalizedQuery.Length == 0
            ? []
            : normalizedQuery.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        return catalog
            .Select(command => new
            {
                Command = command,
                SearchDocument = BuildSearchDocument(command),
            })
            .Where(item => tokens.All(
                token => item.SearchDocument.Contains(
                    token,
                    StringComparison.Ordinal)))
            .Select(item => new
            {
                item.Command,
                Rank = Rank(item.Command, normalizedQuery),
            })
            .OrderBy(item => item.Rank)
            .ThenBy(item => item.Command.IsAvailable ? 0 : 1)
            .ThenBy(
                item => item.Command.Category,
                StringComparer.OrdinalIgnoreCase)
            .ThenBy(
                item => item.Command.DisplayName,
                StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.Command.Id, StringComparer.Ordinal)
            .Take(maximumResults)
            .Select(item => item.Command)
            .ToArray();
    }

    private static string NormalizeQuery(string? query)
    {
        var value = query ?? string.Empty;
        if (value.Length > MaximumQueryLength)
        {
            throw new ArgumentException(
                $"Query cannot exceed {MaximumQueryLength} characters.",
                nameof(query));
        }

        return string.Join(
                ' ',
                value.Split(
                    (char[]?)null,
                    StringSplitOptions.RemoveEmptyEntries |
                    StringSplitOptions.TrimEntries))
            .ToLowerInvariant();
    }

    private static string BuildSearchDocument(ShellCommandDescriptor command)
    {
        return string.Join(
                ' ',
                command.DisplayName,
                command.Category,
                command.Description,
                command.Keywords,
                command.Shortcut,
                command.Id)
            .ToLowerInvariant();
    }

    private static int Rank(
        ShellCommandDescriptor command,
        string normalizedQuery)
    {
        if (normalizedQuery.Length == 0)
        {
            return 10;
        }

        var displayName = command.DisplayName.ToLowerInvariant();
        if (displayName == normalizedQuery)
        {
            return 0;
        }

        if (displayName.StartsWith(
                normalizedQuery,
                StringComparison.Ordinal))
        {
            return 1;
        }

        if (displayName
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Any(word => word.StartsWith(
                normalizedQuery,
                StringComparison.Ordinal)))
        {
            return 2;
        }

        if (displayName.Contains(
                normalizedQuery,
                StringComparison.Ordinal))
        {
            return 3;
        }

        if (command.Id.StartsWith(
                normalizedQuery,
                StringComparison.Ordinal))
        {
            return 4;
        }

        return 5;
    }
}
