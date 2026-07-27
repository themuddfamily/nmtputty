using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using NmTputty.Core.Models;
using NmTputty.Core.Services;

namespace NmTputty.App.Interop;

public static class NativeWindowPlacementManager
{
    private const uint MonitorDefaultToNearest = 0x00000002;
    private const uint ShowNormal = 1;

    public static bool TryApply(
        Window window,
        SavedWindowPlacement? savedPlacement)
    {
        ArgumentNullException.ThrowIfNull(window);

        var placement =
            ShellPreferencesNormalizer.NormalizeSavedPlacement(savedPlacement);
        var handle = new WindowInteropHelper(window).Handle;
        if (placement is null ||
            handle == IntPtr.Zero ||
            !TryCreateRectangle(placement, out var rectangle))
        {
            return false;
        }

        var nativePlacement = new WindowPlacement
        {
            Length = Marshal.SizeOf<WindowPlacement>(),
            // Apply the normal rectangle during SourceInitialized. MainWindow
            // applies a saved maximized state from Loaded, after WindowChrome's
            // WM_GETMINMAXINFO work-area hook is installed.
            ShowCommand = ShowNormal,
            NormalPosition = rectangle,
        };
        return SetWindowPlacement(handle, ref nativePlacement);
    }

    public static SavedWindowPlacement? Capture(
        Window window,
        bool isMaximized)
    {
        ArgumentNullException.ThrowIfNull(window);

        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
        {
            return null;
        }

        var nativePlacement = new WindowPlacement
        {
            Length = Marshal.SizeOf<WindowPlacement>(),
        };
        if (!GetWindowPlacement(handle, ref nativePlacement))
        {
            return null;
        }

        var rectangle = nativePlacement.NormalPosition;
        var width = (long)rectangle.Right - rectangle.Left;
        var height = (long)rectangle.Bottom - rectangle.Top;
        if (width < ShellPreferencesNormalizer.MinimumWindowWidth ||
            height < ShellPreferencesNormalizer.MinimumWindowHeight)
        {
            return null;
        }

        return new SavedWindowPlacement
        {
            Left = rectangle.Left,
            Top = rectangle.Top,
            Width = width,
            Height = height,
            IsMaximized = isMaximized,
            MonitorId = GetMonitorDeviceName(handle),
        };
    }

    private static bool TryCreateRectangle(
        SavedWindowPlacement placement,
        out NativeRectangle rectangle)
    {
        try
        {
            var left = checked((int)Math.Round(placement.Left));
            var top = checked((int)Math.Round(placement.Top));
            var width = checked((int)Math.Round(placement.Width));
            var height = checked((int)Math.Round(placement.Height));
            if (width < ShellPreferencesNormalizer.MinimumWindowWidth ||
                height < ShellPreferencesNormalizer.MinimumWindowHeight)
            {
                rectangle = default;
                return false;
            }

            rectangle = new NativeRectangle
            {
                Left = left,
                Top = top,
                Right = checked(left + width),
                Bottom = checked(top + height),
            };
            return true;
        }
        catch (OverflowException)
        {
            rectangle = default;
            return false;
        }
    }

    private static string? GetMonitorDeviceName(IntPtr windowHandle)
    {
        var monitor = MonitorFromWindow(
            windowHandle,
            MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero)
        {
            return null;
        }

        var monitorInfo = new MonitorInfo
        {
            Size = Marshal.SizeOf<MonitorInfo>(),
        };
        return GetMonitorInfo(monitor, ref monitorInfo)
            ? monitorInfo.DeviceName
            : null;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowPlacement(
        IntPtr windowHandle,
        ref WindowPlacement placement);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPlacement(
        IntPtr windowHandle,
        ref WindowPlacement placement);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(
        IntPtr windowHandle,
        uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(
        IntPtr monitor,
        ref MonitorInfo monitorInfo);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRectangle
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPlacement
    {
        public int Length;
        public uint Flags;
        public uint ShowCommand;
        public NativePoint MinimumPosition;
        public NativePoint MaximumPosition;
        public NativeRectangle NormalPosition;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRectangle MonitorArea;
        public NativeRectangle WorkArea;
        public uint Flags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
    }
}
