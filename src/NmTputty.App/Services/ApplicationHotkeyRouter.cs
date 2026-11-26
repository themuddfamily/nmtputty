using NmTputty.Core.Models;
using NmTputty.Core.Services;

namespace NmTputty.App.Services;

internal enum HotkeyInputMessage
{
    Other,
    KeyDown,
    KeyUp,
}

internal readonly record struct HotkeyRoutingResult(
    bool Consume,
    HotkeyAction? Action);

internal sealed class ApplicationHotkeyRouter
{
    private readonly HashSet<uint> _pressedKeys = [];
    private readonly HashSet<uint> _consumedKeys = [];
    private IReadOnlyDictionary<HotkeyChord, HotkeyAction> _bindings =
        new Dictionary<HotkeyChord, HotkeyAction>();

    public void UpdateBindings(
        IReadOnlyDictionary<HotkeyAction, string> configured)
    {
        ArgumentNullException.ThrowIfNull(configured);
        var parser = new HotkeyParser();
        var bindings = new Dictionary<HotkeyChord, HotkeyAction>();
        foreach (var (action, value) in configured)
        {
            if (string.IsNullOrWhiteSpace(value) ||
                !parser.TryParse(value, out var gesture, out _) ||
                !HotkeyVirtualKeyMapper.TryGet(
                    gesture.Key,
                    out var virtualKey))
            {
                continue;
            }

            bindings.TryAdd(
                new HotkeyChord(gesture.Modifiers, virtualKey),
                action);
        }

        _bindings = bindings;
        _pressedKeys.Clear();
        _consumedKeys.Clear();
    }

    public HotkeyRoutingResult Route(
        HotkeyInputMessage message,
        uint virtualKey,
        HotkeyModifiers modifiers,
        bool ownsForegroundProcess,
        bool injected,
        Func<HotkeyAction, bool>? canExecute = null)
    {
        if (injected)
        {
            return default;
        }

        if (message == HotkeyInputMessage.KeyUp)
        {
            _pressedKeys.Remove(virtualKey);
            return new HotkeyRoutingResult(
                _consumedKeys.Remove(virtualKey),
                null);
        }

        if (message != HotkeyInputMessage.KeyDown ||
            !ownsForegroundProcess ||
            !_bindings.TryGetValue(
                new HotkeyChord(modifiers, virtualKey),
                out var action) ||
            (canExecute is not null && !canExecute(action)))
        {
            return default;
        }

        _consumedKeys.Add(virtualKey);
        return new HotkeyRoutingResult(
            true,
            _pressedKeys.Add(virtualKey) ? action : null);
    }

    private readonly record struct HotkeyChord(
        HotkeyModifiers Modifiers,
        uint VirtualKey);
}

internal static class HotkeyVirtualKeyMapper
{
    private static readonly IReadOnlyDictionary<string, uint> NamedKeys =
        new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase)
        {
            ["Tab"] = 0x09,
            ["Enter"] = 0x0D,
            ["Escape"] = 0x1B,
            ["Space"] = 0x20,
            ["PageUp"] = 0x21,
            ["PageDown"] = 0x22,
            ["End"] = 0x23,
            ["Home"] = 0x24,
            ["Left"] = 0x25,
            ["Up"] = 0x26,
            ["Right"] = 0x27,
            ["Down"] = 0x28,
            ["PrintScreen"] = 0x2C,
            ["Insert"] = 0x2D,
            ["Delete"] = 0x2E,
            ["Backspace"] = 0x08,
            ["OemTilde"] = 0xC0,
            ["OemMinus"] = 0xBD,
            ["OemPlus"] = 0xBB,
            ["Pause"] = 0x13,
            ["Apps"] = 0x5D,
        };

    public static bool TryGet(string key, out uint virtualKey)
    {
        if (key.Length == 1 && key[0] is >= 'A' and <= 'Z')
        {
            virtualKey = key[0];
            return true;
        }

        if (key.Length == 1 && char.IsDigit(key[0]))
        {
            virtualKey = key[0];
            return true;
        }

        if (key.Length is 2 or 3 &&
            key[0] == 'F' &&
            int.TryParse(key[1..], out var function) &&
            function is >= 1 and <= 24)
        {
            virtualKey = (uint)(0x70 + function - 1);
            return true;
        }

        return NamedKeys.TryGetValue(key, out virtualKey);
    }
}

internal static class HotkeyForegroundScope
{
    public static bool IsApplicationProcess(
        uint candidateProcessId,
        uint applicationProcessId,
        bool applicationIsActive)
    {
        return applicationIsActive &&
            candidateProcessId == applicationProcessId;
    }

    public static bool IsTerminalProcess(
        uint candidateProcessId,
        int? terminalProcessId,
        bool terminalIsAttached,
        bool terminalIsRunning)
    {
        return terminalIsAttached &&
            terminalIsRunning &&
            terminalProcessId is int processId &&
            unchecked((uint)processId) == candidateProcessId;
    }
}
