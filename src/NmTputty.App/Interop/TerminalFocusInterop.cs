using System.Runtime.InteropServices;

namespace NmTputty.App.Interop;

internal static class TerminalFocusInterop
{
    public static bool TryFocus(IntPtr window)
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

            _ = SetFocus(window);
            return GetFocus() == window;
        }
        finally
        {
            if (attached)
            {
                _ = AttachThreadInput(
                    currentThread,
                    targetThread,
                    false);
            }
        }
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
    private static extern IntPtr GetFocus();
}
