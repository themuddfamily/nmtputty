namespace NmTputty.Core.Automation;

public sealed record TerminalAutomationKeyGroup(
    string Name,
    IReadOnlyList<TerminalAutomationKey> Keys);

/// <summary>
/// Presents the named keys Quick Send accepts: grouped for a keypad and
/// matched by prefix so typing a key-like token can suggest completions.
/// </summary>
public static class TerminalAutomationKeyCatalog
{
    public const int MaximumSuggestionTokenLength = 16;

    public static IReadOnlyList<TerminalAutomationKeyGroup> Groups { get; } =
    [
        new("Navigation",
        [
            TerminalAutomationKey.Up,
            TerminalAutomationKey.Down,
            TerminalAutomationKey.Left,
            TerminalAutomationKey.Right,
            TerminalAutomationKey.Home,
            TerminalAutomationKey.End,
            TerminalAutomationKey.PageUp,
            TerminalAutomationKey.PageDown,
        ]),
        new("Editing",
        [
            TerminalAutomationKey.Enter,
            TerminalAutomationKey.Escape,
            TerminalAutomationKey.Tab,
            TerminalAutomationKey.Backspace,
            TerminalAutomationKey.Delete,
            TerminalAutomationKey.Insert,
        ]),
        new("Function",
            Enum.GetValues<TerminalAutomationKey>()
                .Where(key => key is >= TerminalAutomationKey.F1 and <= TerminalAutomationKey.F12)
                .ToArray()),
        new("Control",
            Enum.GetValues<TerminalAutomationKey>()
                .Where(key => key >= TerminalAutomationKey.CtrlA)
                .ToArray()),
    ];

    /// <summary>
    /// Returns display names of keys that start with <paramref name="text"/>
    /// when it looks like a key name (a short token without spaces), or an
    /// empty list for ordinary command text or an already complete key.
    /// </summary>
    public static IReadOnlyList<string> Suggest(string? text, int maximum = 12)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maximum, 1);
        var token = text?.Trim() ?? string.Empty;
        if (token.Length is < 2 or > MaximumSuggestionTokenLength ||
            token.Any(char.IsWhiteSpace) ||
            token.StartsWith('_'))
        {
            return [];
        }

        var matches = Enum.GetValues<TerminalAutomationKey>()
            .Where(key => Matches(key, token))
            .Select(TerminalAutomationKeys.DisplayName)
            .Take(maximum)
            .ToArray();
        return matches.Length == 1 &&
            string.Equals(matches[0], token, StringComparison.OrdinalIgnoreCase)
                ? []
                : matches;
    }

    private static bool Matches(TerminalAutomationKey key, string token)
    {
        return TerminalAutomationKeys.DisplayName(key)
                .StartsWith(token, StringComparison.OrdinalIgnoreCase) ||
            key.ToString().StartsWith(token, StringComparison.OrdinalIgnoreCase);
    }
}
