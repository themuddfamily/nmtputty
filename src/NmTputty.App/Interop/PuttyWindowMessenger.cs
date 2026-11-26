using System.ComponentModel;
using System.Runtime.InteropServices;
using NmTputty.Core.Automation;

namespace NmTputty.App.Interop;

public sealed class PuttyWindowMessenger
{
    public const uint WmKeyDown = 0x0100;
    public const uint WmKeyUp = 0x0101;
    public const uint WmChar = 0x0102;
    public const uint WmImeChar = 0x0286;

    private const uint MapVirtualKeyToScanCode = 0;
    private const uint SmtoBlock = 0x0001;
    private const uint SmtoAbortIfHung = 0x0002;
    private const uint SmtoErrorOnExit = 0x0020;
    private const int ErrorTimeout = 1_460;
    private const uint DefaultMessageTimeoutMilliseconds = 2_000;
    private readonly IntPtr _windowHandle;
    private readonly Action? _validateTarget;
    private readonly uint _messageTimeoutMilliseconds;

    public PuttyWindowMessenger(
        IntPtr windowHandle,
        Action? validateTarget = null)
        : this(
            windowHandle,
            validateTarget,
            DefaultMessageTimeoutMilliseconds)
    {
    }

    internal PuttyWindowMessenger(
        IntPtr windowHandle,
        Action? validateTarget,
        uint messageTimeoutMilliseconds)
    {
        if (windowHandle == IntPtr.Zero)
        {
            throw new ArgumentException("The terminal window handle is empty.", nameof(windowHandle));
        }

        if (messageTimeoutMilliseconds is < 1 or > 30_000)
        {
            throw new ArgumentOutOfRangeException(
                nameof(messageTimeoutMilliseconds),
                "The native message timeout must be between 1 ms and 30 seconds.");
        }

        _windowHandle = windowHandle;
        _validateTarget = validateTarget;
        _messageTimeoutMilliseconds = messageTimeoutMilliseconds;
    }

    public void SendText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        SendText(text.AsSpan());
    }

    public void SendText(
        ReadOnlySpan<char> text,
        CancellationToken cancellationToken = default)
    {
        for (var index = 0; index < text.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var character = text[index];
            if (character == '\n')
            {
                if (index > 0 && text[index - 1] == '\r')
                {
                    continue;
                }

                character = '\r';
            }

            SendMessage(WmChar, new IntPtr(character), IntPtr.Zero, "text");
        }
    }

    public void SendKey(
        TerminalAutomationKey key,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (TerminalAutomationKeys.TryGetControlCharacter(key, out var controlCharacter))
        {
            // PuTTY accepts macro control bytes through WM_IME_CHAR. This
            // targets one terminal and does not change global keyboard state.
            SendMessage(WmImeChar, new IntPtr(controlCharacter), IntPtr.Zero, "control key");
            return;
        }

        if (key == TerminalAutomationKey.Escape)
        {
            // PuTTY translates ordinary virtual keys with ToUnicodeEx.
            // A targeted message does not alter the physical keyboard
            // state, so VK_ESCAPE can be acknowledged without producing
            // terminal input. PuTTY's WM_IME_CHAR handler deliberately
            // accepts macro input and forwards a one-byte control
            // character through the line discipline.
            SendMessage(
                WmImeChar,
                new IntPtr(0x1B),
                IntPtr.Zero,
                "Escape key");
            return;
        }

        var message = EncodeKey(key);
        SendMessage(
            WmKeyDown,
            new IntPtr(message.VirtualKey),
            new IntPtr(message.KeyDownData),
            "special key");
        cancellationToken.ThrowIfCancellationRequested();
        SendMessage(
            WmKeyUp,
            new IntPtr(message.VirtualKey),
            new IntPtr(message.KeyUpData),
            "special key");
    }

    public static PuttyKeyMessage EncodeKey(TerminalAutomationKey key)
    {
        var virtualKey = key switch
        {
            TerminalAutomationKey.Escape => 0x1B,
            TerminalAutomationKey.Enter => 0x0D,
            TerminalAutomationKey.Tab => 0x09,
            TerminalAutomationKey.Up => 0x26,
            TerminalAutomationKey.Down => 0x28,
            TerminalAutomationKey.Left => 0x25,
            TerminalAutomationKey.Right => 0x27,
            TerminalAutomationKey.Home => 0x24,
            TerminalAutomationKey.End => 0x23,
            TerminalAutomationKey.PageUp => 0x21,
            TerminalAutomationKey.PageDown => 0x22,
            TerminalAutomationKey.Insert => 0x2D,
            TerminalAutomationKey.Delete => 0x2E,
            TerminalAutomationKey.Backspace => 0x08,
            TerminalAutomationKey.F1 => 0x70,
            TerminalAutomationKey.F2 => 0x71,
            TerminalAutomationKey.F3 => 0x72,
            TerminalAutomationKey.F4 => 0x73,
            TerminalAutomationKey.F5 => 0x74,
            TerminalAutomationKey.F6 => 0x75,
            TerminalAutomationKey.F7 => 0x76,
            TerminalAutomationKey.F8 => 0x77,
            TerminalAutomationKey.F9 => 0x78,
            TerminalAutomationKey.F10 => 0x79,
            TerminalAutomationKey.F11 => 0x7A,
            TerminalAutomationKey.F12 => 0x7B,
            _ => throw new ArgumentOutOfRangeException(nameof(key), key, null)
        };
        var scanCode = MapVirtualKey(unchecked((uint)virtualKey), MapVirtualKeyToScanCode);
        var extended = key is TerminalAutomationKey.Up
            or TerminalAutomationKey.Down
            or TerminalAutomationKey.Left
            or TerminalAutomationKey.Right
            or TerminalAutomationKey.Home
            or TerminalAutomationKey.End
            or TerminalAutomationKey.PageUp
            or TerminalAutomationKey.PageDown
            or TerminalAutomationKey.Insert
            or TerminalAutomationKey.Delete;
        var keyDownData = 1u | (scanCode << 16) | (extended ? 1u << 24 : 0);
        var keyUpData = keyDownData | (1u << 30) | (1u << 31);
        return new PuttyKeyMessage(
            virtualKey,
            unchecked((int)keyDownData),
            unchecked((int)keyUpData));
    }

    private void SendMessage(
        uint message,
        IntPtr wParam,
        IntPtr lParam,
        string description)
    {
        _validateTarget?.Invoke();
        Marshal.SetLastPInvokeError(0);
        if (SendMessageTimeout(
                _windowHandle,
                message,
                wParam,
                lParam,
                SmtoBlock | SmtoAbortIfHung | SmtoErrorOnExit,
                _messageTimeoutMilliseconds,
                out _) != IntPtr.Zero)
        {
            return;
        }

        var error = Marshal.GetLastPInvokeError();
        throw error is 0 or ErrorTimeout
            ? new TimeoutException(
                $"The terminal did not process the {description} message in time.")
            : new Win32Exception(error, $"Could not send {description} to the terminal.");
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(
        IntPtr window,
        uint message,
        IntPtr wParam,
        IntPtr lParam,
        uint flags,
        uint timeout,
        out IntPtr result);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint code, uint mapType);
}

public readonly record struct PuttyKeyMessage(
    int VirtualKey,
    int KeyDownData,
    int KeyUpData);
