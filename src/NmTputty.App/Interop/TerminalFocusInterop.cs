using System.ComponentModel;
using System.Runtime.InteropServices;

namespace NmTputty.App.Interop;

internal static class TerminalFocusInterop
{
    public static bool ProcessHasFocus(int? processId)
    {
        var focused = GetFocus();
        if (focused == IntPtr.Zero || processId is not int expected) return false;
        _ = GetWindowThreadProcessId(focused, out var actual);
        return actual == unchecked((uint)expected);
    }

    public static TerminalInputQueueAttachment Attach(
        IntPtr hostWindow,
        IntPtr terminalWindow)
    {
        if (hostWindow == IntPtr.Zero || !IsWindow(hostWindow))
        {
            throw new InvalidOperationException(
                "The native terminal host window is unavailable.");
        }

        if (terminalWindow == IntPtr.Zero || !IsWindow(terminalWindow))
        {
            throw new InvalidOperationException(
                "The embedded terminal window is unavailable.");
        }

        var hostThread = GetWindowThreadProcessId(hostWindow, out _);
        var terminalThread = GetWindowThreadProcessId(terminalWindow, out _);
        if (hostThread == 0 || terminalThread == 0)
        {
            throw new InvalidOperationException(
                "The terminal input threads could not be resolved.");
        }

        var attached = hostThread != terminalThread;
        if (attached &&
            !AttachThreadInput(hostThread, terminalThread, true))
        {
            throw new Win32Exception(
                Marshal.GetLastWin32Error(),
                "Could not join the application and terminal input queues.");
        }

        return new TerminalInputQueueAttachment(
            hostThread,
            terminalThread,
            terminalWindow,
            attached);
    }

    public static bool TryFocus(IntPtr window, bool activate = false)
    {
        if (window == IntPtr.Zero || !IsWindow(window))
        {
            return false;
        }

        var targetThread = GetWindowThreadProcessId(window, out _);
        var currentThread = GetCurrentThreadId();
        if (targetThread == 0 || currentThread == 0)
        {
            return false;
        }

        var attached = false;
        var focused = false;
        try
        {
            if (targetThread != currentThread)
            {
                attached = AttachThreadInput(
                    currentThread,
                    targetThread,
                    true);
                if (!attached)
                {
                    return false;
                }
            }

            if (activate)
            {
                _ = SetActiveWindow(window);
            }

            _ = SetFocus(window);
            focused = GetFocus() == window;
        }
        finally
        {
            if (attached)
            {
                var detached = false;
                for (var attempt = 0; attempt < 3 && !detached; attempt++)
                {
                    detached = AttachThreadInput(
                        currentThread,
                        targetThread,
                        false);
                }

                focused &= detached || !IsWindow(window);
            }
        }

        return focused;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr window);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(
        IntPtr window,
        out uint processId);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachThreadInput(
        uint sourceThread,
        uint targetThread,
        [MarshalAs(UnmanagedType.Bool)] bool attach);

    [DllImport("user32.dll")]
    private static extern IntPtr SetFocus(IntPtr window);

    [DllImport("user32.dll")]
    private static extern IntPtr SetActiveWindow(IntPtr window);

    [DllImport("user32.dll")]
    private static extern IntPtr GetFocus();
}

internal sealed class TerminalInputQueueAttachment : IDisposable
{
    private readonly uint _hostThread;
    private readonly uint _terminalThread;
    private readonly IntPtr _terminalWindow;
    private readonly bool _attached;
    private int _disposed;

    internal TerminalInputQueueAttachment(
        uint hostThread,
        uint terminalThread,
        IntPtr terminalWindow,
        bool attached)
    {
        _hostThread = hostThread;
        _terminalThread = terminalThread;
        _terminalWindow = terminalWindow;
        _attached = attached;
    }

    public bool TryFocus(IntPtr terminalWindow)
    {
        if (Volatile.Read(ref _disposed) != 0 ||
            terminalWindow != _terminalWindow)
        {
            return false;
        }

        _ = SetFocus(terminalWindow);
        return GetFocus() == terminalWindow;
    }

    public void Dispose()
    {
        if (Interlocked.CompareExchange(ref _disposed, 1, 0) != 0)
        {
            return;
        }

        if (!_attached)
        {
            Volatile.Write(ref _disposed, 2);
            return;
        }

        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (AttachThreadInput(
                    _hostThread,
                    _terminalThread,
                    false))
            {
                Volatile.Write(ref _disposed, 2);
                return;
            }

            // Windows removes an input-queue attachment when either thread
            // exits. A vanished terminal therefore has nothing left to undo.
            if (!IsWindow(_terminalWindow))
            {
                Volatile.Write(ref _disposed, 2);
                return;
            }
        }

        var error = Marshal.GetLastWin32Error();
        Volatile.Write(ref _disposed, 0);
        throw new Win32Exception(
            error,
            "Could not separate the application and terminal input queues.");
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr window);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachThreadInput(
        uint sourceThread,
        uint targetThread,
        [MarshalAs(UnmanagedType.Bool)] bool attach);

    [DllImport("user32.dll")]
    private static extern IntPtr SetFocus(IntPtr window);

    [DllImport("user32.dll")]
    private static extern IntPtr GetFocus();
}
