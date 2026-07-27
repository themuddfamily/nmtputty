using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace NmTputty.App.Interop;

internal static class NativeSystemMenuCommandResolver
{
    private const int MaximumMenuItems = 128;
    private const int MaximumMenuTextLength = 256;
    private const uint MfByPosition = 0x00000400;
    private const uint MfDisabled = 0x00000002;
    private const uint MfGrayed = 0x00000001;
    private const uint InvalidMenuCommand = uint.MaxValue;

    public static bool TryFindUniqueEnabledCommand(
        IntPtr menu,
        string expectedLabel,
        out uint command)
    {
        if (menu == IntPtr.Zero)
        {
            throw new ArgumentException(
                "The native menu handle is empty.",
                nameof(menu));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(expectedLabel);
        var expected = NormalizeLabel(expectedLabel);
        if (expected.Length == 0)
        {
            throw new ArgumentException(
                "The native menu label has no searchable text.",
                nameof(expectedLabel));
        }

        var count = GetMenuItemCount(menu);
        if (count < 0)
        {
            throw new Win32Exception(
                Marshal.GetLastWin32Error(),
                "Could not inspect the terminal system menu.");
        }

        if (count > MaximumMenuItems)
        {
            throw new InvalidOperationException(
                "The terminal system menu exceeds the supported item bound.");
        }

        uint? match = null;
        var buffer = new StringBuilder(MaximumMenuTextLength + 1);
        for (var index = 0; index < count; index++)
        {
            buffer.Clear();
            var length = GetMenuString(
                menu,
                unchecked((uint)index),
                buffer,
                buffer.Capacity,
                MfByPosition);
            if (length <= 0 ||
                !string.Equals(
                    NormalizeLabel(buffer.ToString()),
                    expected,
                    StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var state = GetMenuState(
                menu,
                unchecked((uint)index),
                MfByPosition);
            var candidate = GetMenuItemID(menu, index);
            if (state == InvalidMenuCommand ||
                (state & (MfDisabled | MfGrayed)) != 0 ||
                candidate == InvalidMenuCommand ||
                candidate == 0)
            {
                continue;
            }

            if (match is not null)
            {
                command = 0;
                return false;
            }

            match = candidate;
        }

        command = match.GetValueOrDefault();
        return match is not null;
    }

    internal static string NormalizeLabel(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var shortcutIndex = value.IndexOf('\t');
        if (shortcutIndex >= 0)
        {
            value = value[..shortcutIndex];
        }

        var normalized = new StringBuilder(value.Length);
        var previousWasSpace = false;
        foreach (var character in value)
        {
            if (character == '&')
            {
                continue;
            }

            if (char.IsWhiteSpace(character))
            {
                if (!previousWasSpace && normalized.Length > 0)
                {
                    normalized.Append(' ');
                }

                previousWasSpace = true;
                continue;
            }

            if (!char.IsControl(character))
            {
                normalized.Append(character);
                previousWasSpace = false;
            }
        }

        return normalized
            .ToString()
            .Trim()
            .TrimEnd('.', '\u2026')
            .TrimEnd();
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetMenuItemCount(IntPtr menu);

    [DllImport(
        "user32.dll",
        CharSet = CharSet.Unicode,
        SetLastError = true)]
    private static extern int GetMenuString(
        IntPtr menu,
        uint item,
        StringBuilder text,
        int maximumCount,
        uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetMenuState(
        IntPtr menu,
        uint item,
        uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetMenuItemID(
        IntPtr menu,
        int position);
}
