using System.Runtime.InteropServices;
using System.Text;

namespace NmTputty.App.Services;

public sealed record AttachablePuttyWindow(
    IntPtr Handle,
    int ProcessId,
    string Title,
    string ClassName,
    string TerminalBackendId,
    string TerminalBackendDisplayName)
{
    public string DisplayTitle => string.IsNullOrWhiteSpace(Title)
        ? $"Untitled {TerminalBackendDisplayName} session"
        : Title;

    public string ProcessDisplay =>
        $"{ProcessId} · {TerminalBackendDisplayName}";

    public string HandleDisplay => $"0x{Handle.ToInt64():X}";
}

public static class PuttyWindowDiscovery
{
    private const int MaximumWindowTextLength = 32_767;

    public static IReadOnlyList<AttachablePuttyWindow> FindAttachableWindows(
        TerminalBackendAdapterCatalog terminalBackends,
        IReadOnlySet<int>? excludedProcessIds = null)
    {
        ArgumentNullException.ThrowIfNull(terminalBackends);
        var windows = new List<AttachablePuttyWindow>();
        EnumWindows((window, _) =>
        {
            if (!IsWindowVisible(window))
            {
                return true;
            }

            var className = ReadClassName(window);
            if (!terminalBackends.TryFindByWindowClassName(
                    className,
                    out var registration))
            {
                return true;
            }

            var backend = registration.Descriptor;

            GetWindowThreadProcessId(window, out var nativeProcessId);
            if (nativeProcessId == 0 ||
                nativeProcessId > int.MaxValue ||
                excludedProcessIds?.Contains((int)nativeProcessId) == true)
            {
                return true;
            }

            windows.Add(new AttachablePuttyWindow(
                window,
                (int)nativeProcessId,
                ReadWindowTitle(window),
                className,
                backend.Id,
                backend.DisplayName));
            return true;
        }, IntPtr.Zero);

        return windows
            .OrderBy(window => window.DisplayTitle, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(window => window.ProcessId)
            .ToArray();
    }

    private static string ReadClassName(IntPtr window)
    {
        var buffer = new StringBuilder(256);
        var length = GetClassName(window, buffer, buffer.Capacity);
        return length > 0 ? buffer.ToString(0, length) : string.Empty;
    }

    private static string ReadWindowTitle(IntPtr window)
    {
        var length = Math.Clamp(GetWindowTextLength(window), 0, MaximumWindowTextLength);
        var buffer = new StringBuilder(length + 1);
        var copied = GetWindowText(window, buffer, buffer.Capacity);
        return copied > 0 ? buffer.ToString(0, copied) : string.Empty;
    }

    private delegate bool EnumWindowsCallback(IntPtr window, IntPtr parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsCallback callback, IntPtr parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr window, StringBuilder className, int maximumCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr window, StringBuilder text, int maximumCount);

    [DllImport("user32.dll")]
    private static extern int GetWindowTextLength(IntPtr window);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
}
