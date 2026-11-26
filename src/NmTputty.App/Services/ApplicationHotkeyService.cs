using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using NmTputty.Core.Models;
using NmTputty.Core.Services;

namespace NmTputty.App.Services;

public sealed class ApplicationHotkeyService : IDisposable
{
    private const int WhKeyboardLowLevel = 13;
    private const uint WmKeyDown = 0x0100;
    private const uint WmKeyUp = 0x0101;
    private const uint WmSystemKeyDown = 0x0104;
    private const uint WmSystemKeyUp = 0x0105;
    private const uint LlkhfLowerIlInjected = 0x00000002;
    private const uint LlkhfInjected = 0x00000010;

    private readonly Dispatcher _dispatcher;
    private readonly Func<uint, bool> _ownsForegroundProcess;
    private readonly Action<HotkeyAction> _execute;
    private readonly Func<HotkeyAction, bool>? _canExecute;
    private readonly HookProcedure _hookProcedure;
    private readonly ApplicationHotkeyRouter _router = new();
    private IntPtr _hook;

    public ApplicationHotkeyService(
        Dispatcher dispatcher,
        Func<uint, bool> ownsForegroundProcess,
        Action<HotkeyAction> execute,
        Func<HotkeyAction, bool>? canExecute = null)
    {
        _dispatcher = dispatcher;
        _ownsForegroundProcess = ownsForegroundProcess;
        _execute = execute;
        _canExecute = canExecute;
        _hookProcedure = HookCallback;
    }

    public void Install()
    {
        if (_hook != IntPtr.Zero)
        {
            return;
        }

        _hook = SetWindowsHookEx(
            WhKeyboardLowLevel,
            _hookProcedure,
            GetModuleHandle(null),
            0);
        if (_hook == IntPtr.Zero)
        {
            throw new Win32Exception(
                Marshal.GetLastWin32Error(),
                "Could not install the NMT PuTTY hotkey handler.");
        }
    }

    public void UpdateBindings(IReadOnlyDictionary<HotkeyAction, string> configured)
    {
        _router.UpdateBindings(configured);
    }

    public void Dispose()
    {
        if (_hook == IntPtr.Zero)
        {
            return;
        }

        UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
        GC.SuppressFinalize(this);
    }

    private IntPtr HookCallback(int code, IntPtr message, IntPtr parameter)
    {
        if (code < 0)
        {
            return CallNextHookEx(_hook, code, message, parameter);
        }

        var data = Marshal.PtrToStructure<KeyboardHookData>(parameter);
        var messageId = unchecked((uint)message.ToInt64());
        var inputMessage = messageId switch
        {
            WmKeyDown or WmSystemKeyDown => HotkeyInputMessage.KeyDown,
            WmKeyUp or WmSystemKeyUp => HotkeyInputMessage.KeyUp,
            _ => HotkeyInputMessage.Other,
        };
        var result = _router.Route(
            inputMessage,
            data.VirtualKey,
            GetCurrentModifiers(),
            inputMessage == HotkeyInputMessage.KeyUp ||
                IsOwnedForegroundWindow(),
            (data.Flags & (LlkhfInjected | LlkhfLowerIlInjected)) != 0,
            _canExecute);
        if (result.Action is HotkeyAction action)
        {
            _ = _dispatcher.BeginInvoke(() => _execute(action));
        }

        return result.Consume
            ? new IntPtr(1)
            : CallNextHookEx(_hook, code, message, parameter);
    }

    private bool IsOwnedForegroundWindow()
    {
        var foreground = GetForegroundWindow();
        if (foreground == IntPtr.Zero)
        {
            return false;
        }

        GetWindowThreadProcessId(foreground, out var processId);
        return processId != 0 && _ownsForegroundProcess(processId);
    }

    private static HotkeyModifiers GetCurrentModifiers()
    {
        var modifiers = HotkeyModifiers.None;
        if (IsKeyDown(0x11))
        {
            modifiers |= HotkeyModifiers.Control;
        }

        if (IsKeyDown(0x12))
        {
            modifiers |= HotkeyModifiers.Alt;
        }

        if (IsKeyDown(0x10))
        {
            modifiers |= HotkeyModifiers.Shift;
        }

        if (IsKeyDown(0x5B) || IsKeyDown(0x5C))
        {
            modifiers |= HotkeyModifiers.Windows;
        }

        return modifiers;
    }

    private static bool IsKeyDown(int virtualKey)
    {
        return (GetAsyncKeyState(virtualKey) & 0x8000) != 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct KeyboardHookData
    {
        public readonly uint VirtualKey;
        public readonly uint ScanCode;
        public readonly uint Flags;
        public readonly uint Time;
        public readonly nuint ExtraInfo;
    }

    private delegate IntPtr HookProcedure(int code, IntPtr message, IntPtr parameter);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(
        int hookId,
        HookProcedure callback,
        IntPtr module,
        uint threadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(
        IntPtr hook,
        int code,
        IntPtr message,
        IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? moduleName);

}
