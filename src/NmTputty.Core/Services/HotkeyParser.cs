using System.Text.RegularExpressions;
using NmTputty.Core.Models;

namespace NmTputty.Core.Services;

public sealed partial class HotkeyParser
{
    private static readonly IReadOnlyDictionary<string, string> KeyAliases =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Esc"] = "Escape",
            ["Return"] = "Enter",
            ["Del"] = "Delete",
            ["Ins"] = "Insert",
            ["PgUp"] = "PageUp",
            ["PgDn"] = "PageDown",
            ["Prior"] = "PageUp",
            ["Next"] = "PageDown",
            ["Spacebar"] = "Space",
            ["WinMenu"] = "Apps",
            ["`"] = "OemTilde",
            ["~"] = "OemTilde",
            ["-"] = "OemMinus",
            ["="] = "OemPlus"
        };

    private static readonly HashSet<string> NamedKeys = new(
        new[]
        {
            "Tab", "Enter", "Escape", "Space", "Backspace", "Delete", "Insert",
            "Home", "End", "PageUp", "PageDown", "Up", "Down", "Left", "Right",
            "OemTilde", "OemMinus", "OemPlus", "Pause", "PrintScreen", "Apps"
        },
        StringComparer.OrdinalIgnoreCase);

    public bool TryParse(string? value, out HotkeyGesture gesture, out string error)
    {
        gesture = default;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(value))
        {
            error = "The hotkey is empty.";
            return false;
        }

        var parts = value
            .Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var modifiers = HotkeyModifiers.None;
        string? key = null;
        foreach (var part in parts)
        {
            var modifier = part.ToUpperInvariant() switch
            {
                "CTRL" or "CONTROL" => HotkeyModifiers.Control,
                "ALT" => HotkeyModifiers.Alt,
                "SHIFT" => HotkeyModifiers.Shift,
                "WIN" or "WINDOWS" => HotkeyModifiers.Windows,
                _ => HotkeyModifiers.None
            };
            if (modifier != HotkeyModifiers.None)
            {
                if (modifiers.HasFlag(modifier))
                {
                    error = $"Modifier '{part}' is repeated.";
                    return false;
                }

                modifiers |= modifier;
                continue;
            }

            if (key is not null)
            {
                error = "A hotkey must contain exactly one non-modifier key.";
                return false;
            }

            key = NormalizeKey(part);
            if (key is null)
            {
                error = $"Key '{part}' is not supported.";
                return false;
            }
        }

        if (key is null)
        {
            error = "A hotkey must contain a non-modifier key.";
            return false;
        }

        if (IsTextKey(key) &&
            (modifiers & (HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Windows)) == 0)
        {
            error = "Letters, numbers, and punctuation require Ctrl, Alt, or Win.";
            return false;
        }

        gesture = new HotkeyGesture(modifiers, key);
        return true;
    }

    public HotkeyGesture Parse(string value)
    {
        return TryParse(value, out var gesture, out var error)
            ? gesture
            : throw new FormatException(error);
    }

    private static string? NormalizeKey(string value)
    {
        if (KeyAliases.TryGetValue(value, out var alias))
        {
            return alias;
        }

        if (value.Length == 1 && char.IsLetter(value[0]))
        {
            return char.ToUpperInvariant(value[0]).ToString();
        }

        if (value.Length == 1 && char.IsDigit(value[0]))
        {
            return value;
        }

        if (FunctionKeyRegex().IsMatch(value))
        {
            return value.ToUpperInvariant();
        }

        return NamedKeys.FirstOrDefault(key => key.Equals(value, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsTextKey(string key)
    {
        return key.Length == 1 || key is "Space" or "OemTilde" or "OemMinus" or "OemPlus";
    }

    [GeneratedRegex(@"^F(?:[1-9]|1[0-9]|2[0-4])$", RegexOptions.IgnoreCase)]
    private static partial Regex FunctionKeyRegex();
}

