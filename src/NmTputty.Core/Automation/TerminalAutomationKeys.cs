namespace NmTputty.Core.Automation;

public static class TerminalAutomationKeys
{
    public static bool TryParse(string? name, out TerminalAutomationKey key)
    {
        var normalized = name?.Trim() ?? string.Empty;
        if (normalized.StartsWith("Ctrl+", StringComparison.OrdinalIgnoreCase))
        {
            normalized = "Ctrl" + normalized[5..];
        }

        normalized = normalized.ToUpperInvariant() switch
        {
            "CTRL[" => nameof(TerminalAutomationKey.CtrlOpenBracket),
            "CTRL\\" => nameof(TerminalAutomationKey.CtrlBackslash),
            "CTRL]" => nameof(TerminalAutomationKey.CtrlCloseBracket),
            "CTRL^" => nameof(TerminalAutomationKey.CtrlCaret),
            "CTRL_" => nameof(TerminalAutomationKey.CtrlUnderscore),
            "CTRL@" or "CTRLSPACE" => nameof(TerminalAutomationKey.CtrlSpace),
            _ => normalized,
        };
        // Enum.TryParse also accepts numbers, which are not named keys.
        return Enum.TryParse(normalized, true, out key) &&
            Enum.IsDefined(key) &&
            !normalized.Contains(',') &&
            !int.TryParse(normalized, out _);
    }

    public static string DisplayName(TerminalAutomationKey key) => key switch
    {
        >= TerminalAutomationKey.CtrlA and <= TerminalAutomationKey.CtrlZ =>
            "Ctrl+" + (char)('A' + (int)key - (int)TerminalAutomationKey.CtrlA),
        TerminalAutomationKey.CtrlOpenBracket => "Ctrl+[",
        TerminalAutomationKey.CtrlBackslash => "Ctrl+\\",
        TerminalAutomationKey.CtrlCloseBracket => "Ctrl+]",
        TerminalAutomationKey.CtrlCaret => "Ctrl+^",
        TerminalAutomationKey.CtrlUnderscore => "Ctrl+_",
        TerminalAutomationKey.CtrlSpace => "Ctrl+Space",
        _ => key.ToString(),
    };

    public static bool TryGetControlCharacter(TerminalAutomationKey key, out char value)
    {
        if (key is >= TerminalAutomationKey.CtrlA and <= TerminalAutomationKey.CtrlZ)
        {
            value = (char)(1 + (int)key - (int)TerminalAutomationKey.CtrlA);
            return true;
        }

        var code = key switch
        {
            TerminalAutomationKey.CtrlSpace => 0,
            TerminalAutomationKey.CtrlOpenBracket => 27,
            TerminalAutomationKey.CtrlBackslash => 28,
            TerminalAutomationKey.CtrlCloseBracket => 29,
            TerminalAutomationKey.CtrlCaret => 30,
            TerminalAutomationKey.CtrlUnderscore => 31,
            _ => -1,
        };
        value = code >= 0 ? (char)code : default;
        return code >= 0;
    }
}
