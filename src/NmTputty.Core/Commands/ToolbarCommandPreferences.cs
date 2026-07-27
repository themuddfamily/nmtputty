namespace NmTputty.Core.Commands;

public static class ToolbarCommandPreferences
{
    public const int MaximumCommandCount = 8;

    public static IReadOnlyList<string> Normalize(
        IReadOnlyList<string>? commandIds)
    {
        if (commandIds is null)
        {
            return ToolbarCommandDefaults.Create();
        }

        if (commandIds.Count == 0)
        {
            return [];
        }

        var normalized = new List<string>(
            Math.Min(commandIds.Count, MaximumCommandCount));
        var included = new HashSet<string>(StringComparer.Ordinal);
        foreach (var value in commandIds)
        {
            var commandId = value?.Trim() ?? string.Empty;
            if (!IsStableIdentifier(commandId) ||
                !included.Add(commandId))
            {
                continue;
            }

            normalized.Add(commandId);
            if (normalized.Count == MaximumCommandCount)
            {
                break;
            }
        }

        return normalized;
    }

    public static bool IsStableIdentifier(string value)
    {
        return value.Length is > 0 and <=
                ShellCommandDescriptor.MaximumIdLength &&
            value.All(character =>
                character is >= 'a' and <= 'z' or
                >= '0' and <= '9' or
                '.' or
                '-');
    }
}
