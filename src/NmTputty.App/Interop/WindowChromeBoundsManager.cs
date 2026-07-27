using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace NmTputty.App.Interop;

public static class WindowChromeBoundsManager
{
    private const int GwlStyle = -16;
    private const int GwlExStyle = -20;
    private const long WsBorder = 0x00800000L;
    private const long WsDlgFrame = 0x00400000L;
    private const long WsThickFrame = 0x00040000L;
    private const long WsExDlgModalFrame = 0x00000001L;
    private const long WsExWindowEdge = 0x00000100L;
    private const long WsExClientEdge = 0x00000200L;
    private const long WsExStaticEdge = 0x00020000L;
    private const long NativeFrameStyles =
        WsBorder |
        WsDlgFrame |
        WsThickFrame;
    private const long NativeExtendedFrameStyles =
        WsExDlgModalFrame |
        WsExWindowEdge |
        WsExClientEdge |
        WsExStaticEdge;
    private const int DwmWindowAttributeNonClientRenderingPolicy = 2;
    private const int DwmWindowAttributeWindowCornerPreference = 33;
    private const int DwmWindowAttributeBorderColor = 34;
    private const int DwmNonClientRenderingDisabled = 1;
    private const int DwmWindowCornerPreferenceDoNotRound = 1;
    private const uint DwmColorNone = 0xFFFFFFFE;
    private const int WmSize = 0x0005;
    private const int WmGetMinMaxInfo = 0x0024;
    private const int WmSettingChange = 0x001A;
    private const int WmStyleChanging = 0x007C;
    private const int WmThemeChanged = 0x031A;
    private const int WmDwmCompositionChanged = 0x031E;
    private const int WmDpiChanged = 0x02E0;
    private const uint MonitorDefaultToNearest = 0x00000002;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpFrameChanged = 0x0020;

    public static readonly DependencyProperty IsEnabledProperty =
        DependencyProperty.RegisterAttached(
            "IsEnabled",
            typeof(bool),
            typeof(WindowChromeBoundsManager),
            new PropertyMetadata(false, OnIsEnabledChanged));

    private static readonly DependencyProperty IsAttachedProperty =
        DependencyProperty.RegisterAttached(
            "IsAttached",
            typeof(bool),
            typeof(WindowChromeBoundsManager),
            new PropertyMetadata(false));

    public static bool GetIsEnabled(DependencyObject target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return (bool)target.GetValue(IsEnabledProperty);
    }

    public static void SetIsEnabled(
        DependencyObject target,
        bool value)
    {
        ArgumentNullException.ThrowIfNull(target);
        target.SetValue(IsEnabledProperty, value);
    }

    private static void OnIsEnabledChanged(
        DependencyObject target,
        DependencyPropertyChangedEventArgs eventArgs)
    {
        if (target is not Window window)
        {
            return;
        }

        window.SourceInitialized -= Window_SourceInitialized;
        if (eventArgs.NewValue is true)
        {
            window.SourceInitialized += Window_SourceInitialized;
        }
    }

    private static void Window_SourceInitialized(
        object? sender,
        EventArgs eventArgs)
    {
        _ = eventArgs;
        if (sender is not Window window ||
            (bool)window.GetValue(IsAttachedProperty))
        {
            return;
        }

        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero ||
            HwndSource.FromHwnd(handle) is not { } source)
        {
            return;
        }

        source.AddHook(WindowProcedure);
        HideSystemBorder(handle);
        ScheduleSystemBorderSuppression(window);
        window.Activated += Window_ChromeStateChanged;
        window.Deactivated += Window_ChromeStateChanged;
        window.StateChanged += Window_ChromeStateChanged;
        window.SetValue(IsAttachedProperty, true);
        window.Closed += (_, _) =>
        {
            source.RemoveHook(WindowProcedure);
            window.Activated -= Window_ChromeStateChanged;
            window.Deactivated -= Window_ChromeStateChanged;
            window.StateChanged -= Window_ChromeStateChanged;
        };
    }

    private static void Window_ChromeStateChanged(
        object? sender,
        EventArgs eventArgs)
    {
        _ = eventArgs;
        if (sender is not Window window)
        {
            return;
        }

        HideSystemBorderIfAvailable(window);
        ScheduleSystemBorderSuppression(window);
    }

    private static void ScheduleSystemBorderSuppression(Window window)
    {
        _ = window.Dispatcher.BeginInvoke(
            DispatcherPriority.Loaded,
            new Action(() => HideSystemBorderIfAvailable(window)));
    }

    private static void HideSystemBorderIfAvailable(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle != IntPtr.Zero && IsWindow(handle))
        {
            HideSystemBorder(handle);
        }
    }

    private static void HideSystemBorder(IntPtr windowHandle)
    {
        // WindowChrome supplies our six-pixel resize hit targets itself.
        // Remove every standard and dialog edge flag so neither WPF nor
        // Windows can contribute a pale activation, resize, or modal rim.
        RemoveNativeFrameEdges(windowHandle);

        // Disable any remaining DWM non-client rendering as a second line of
        // defence against a compositor-drawn outline.
        var nonClientRenderingPolicy = DwmNonClientRenderingDisabled;
        _ = DwmSetWindowAttribute(
            windowHandle,
            DwmWindowAttributeNonClientRenderingPolicy,
            ref nonClientRenderingPolicy,
            sizeof(int));

        // Keep the Windows 11-specific suppression as a second line of defence.
        // Older versions ignore this attribute, while the rendering policy
        // above is available on every supported Windows version.
        var borderColor = DwmColorNone;
        _ = DwmSetWindowAttribute(
            windowHandle,
            DwmWindowAttributeBorderColor,
            ref borderColor,
            sizeof(uint));

        // A rectangular window region prevents the compositor from extending
        // a pale antialiased edge or shadow outside the WPF surface. The
        // WindowChrome resize hit targets remain inside this region.
        var cornerPreference = DwmWindowCornerPreferenceDoNotRound;
        _ = DwmSetWindowAttribute(
            windowHandle,
            DwmWindowAttributeWindowCornerPreference,
            ref cornerPreference,
            sizeof(int));
        ApplyRectangularWindowRegion(windowHandle);
    }

    private static void RemoveNativeFrameEdges(IntPtr windowHandle)
    {
        var style = GetWindowLongPointer(
            windowHandle,
            GwlStyle);
        var extendedStyle = GetWindowLongPointer(
            windowHandle,
            GwlExStyle);
        var borderlessStyle = new IntPtr(
            style.ToInt64() & ~NativeFrameStyles);
        var borderlessExtendedStyle = new IntPtr(
            extendedStyle.ToInt64() &
            ~NativeExtendedFrameStyles);
        if (borderlessStyle == style &&
            borderlessExtendedStyle == extendedStyle)
        {
            return;
        }

        _ = SetWindowLongPointer(
            windowHandle,
            GwlStyle,
            borderlessStyle);
        _ = SetWindowLongPointer(
            windowHandle,
            GwlExStyle,
            borderlessExtendedStyle);
        _ = SetWindowPos(
            windowHandle,
            IntPtr.Zero,
            0,
            0,
            0,
            0,
            SwpNoSize |
            SwpNoMove |
            SwpNoZOrder |
            SwpNoActivate |
            SwpFrameChanged);
    }

    private static IntPtr WindowProcedure(
        IntPtr windowHandle,
        int message,
        IntPtr wParam,
        IntPtr lParam,
        ref bool handled)
    {
        if (message == WmStyleChanging &&
            wParam.ToInt64() == GwlStyle)
        {
            SuppressFrameStyle(
                lParam,
                NativeFrameStyles);
            return IntPtr.Zero;
        }

        if (message == WmStyleChanging &&
            wParam.ToInt64() == GwlExStyle)
        {
            SuppressFrameStyle(
                lParam,
                NativeExtendedFrameStyles);
            return IntPtr.Zero;
        }

        if (message == WmSize)
        {
            ApplyRectangularWindowRegion(windowHandle);
        }

        if (message == WmGetMinMaxInfo)
        {
            ApplyMonitorWorkArea(windowHandle, lParam);
            handled = true;
        }

        if ((message is WmSettingChange or
                WmThemeChanged or
                WmDwmCompositionChanged or
                WmDpiChanged) &&
            HwndSource.FromHwnd(windowHandle)?.RootVisual is Window window)
        {
            ScheduleSystemBorderSuppression(window);
        }

        return IntPtr.Zero;
    }

    private static void ApplyRectangularWindowRegion(
        IntPtr windowHandle)
    {
        if (!GetWindowRect(windowHandle, out var windowBounds))
        {
            return;
        }

        var width = windowBounds.Right - windowBounds.Left;
        var height = windowBounds.Bottom - windowBounds.Top;
        if (width <= 0 || height <= 0)
        {
            return;
        }

        var region = CreateRectRgn(0, 0, width, height);
        if (region == IntPtr.Zero)
        {
            return;
        }

        // SetWindowRgn owns the region after a successful call.
        if (SetWindowRgn(windowHandle, region, redraw: true) == 0)
        {
            _ = DeleteObject(region);
        }
    }

    private static void SuppressFrameStyle(
        IntPtr styleChangePointer,
        long unwantedStyles)
    {
        if (styleChangePointer == IntPtr.Zero)
        {
            return;
        }

        var styleChange = Marshal.PtrToStructure<WindowStyleChange>(
            styleChangePointer);
        styleChange.NewStyle = new IntPtr(
            styleChange.NewStyle.ToInt64() &
            ~unwantedStyles);
        Marshal.StructureToPtr(
            styleChange,
            styleChangePointer,
            fDeleteOld: false);
    }

    private static void ApplyMonitorWorkArea(
        IntPtr windowHandle,
        IntPtr minMaxInfoPointer)
    {
        var monitor = MonitorFromWindow(
            windowHandle,
            MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero)
        {
            return;
        }

        var monitorInfo = new MonitorInfo
        {
            Size = Marshal.SizeOf<MonitorInfo>(),
        };
        if (!GetMonitorInfo(monitor, ref monitorInfo))
        {
            return;
        }

        var minMaxInfo = Marshal.PtrToStructure<MinMaxInfo>(
            minMaxInfoPointer);
        minMaxInfo.MaxPosition.X =
            monitorInfo.WorkArea.Left - monitorInfo.MonitorArea.Left;
        minMaxInfo.MaxPosition.Y =
            monitorInfo.WorkArea.Top - monitorInfo.MonitorArea.Top;
        minMaxInfo.MaxSize.X =
            monitorInfo.WorkArea.Right - monitorInfo.WorkArea.Left;
        minMaxInfo.MaxSize.Y =
            monitorInfo.WorkArea.Bottom - monitorInfo.WorkArea.Top;
        Marshal.StructureToPtr(
            minMaxInfo,
            minMaxInfoPointer,
            fDeleteOld: false);
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(
        IntPtr windowHandle,
        uint flags);

    [DllImport(
        "user32.dll",
        EntryPoint = "GetWindowLongW",
        SetLastError = true)]
    private static extern int GetWindowLong32(
        IntPtr windowHandle,
        int index);

    [DllImport(
        "user32.dll",
        EntryPoint = "GetWindowLongPtrW",
        SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr64(
        IntPtr windowHandle,
        int index);

    [DllImport(
        "user32.dll",
        EntryPoint = "SetWindowLongW",
        SetLastError = true)]
    private static extern int SetWindowLong32(
        IntPtr windowHandle,
        int index,
        int newValue);

    [DllImport(
        "user32.dll",
        EntryPoint = "SetWindowLongPtrW",
        SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr64(
        IntPtr windowHandle,
        int index,
        IntPtr newValue);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(
        IntPtr windowHandle,
        IntPtr insertAfter,
        int x,
        int y,
        int width,
        int height,
        uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr windowHandle);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(
        IntPtr windowHandle,
        out NativeRectangle rectangle);

    [DllImport("user32.dll")]
    private static extern int SetWindowRgn(
        IntPtr windowHandle,
        IntPtr region,
        [MarshalAs(UnmanagedType.Bool)] bool redraw);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRectRgn(
        int left,
        int top,
        int right,
        int bottom);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr objectHandle);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(
        IntPtr windowHandle,
        int attribute,
        ref int attributeValue,
        int attributeSize);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(
        IntPtr windowHandle,
        int attribute,
        ref uint attributeValue,
        int attributeSize);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(
        IntPtr monitor,
        ref MonitorInfo monitorInfo);

    private static IntPtr GetWindowLongPointer(
        IntPtr windowHandle,
        int index)
    {
        return IntPtr.Size == 8
            ? GetWindowLongPtr64(windowHandle, index)
            : new IntPtr(GetWindowLong32(windowHandle, index));
    }

    private static IntPtr SetWindowLongPointer(
        IntPtr windowHandle,
        int index,
        IntPtr newValue)
    {
        return IntPtr.Size == 8
            ? SetWindowLongPtr64(windowHandle, index, newValue)
            : new IntPtr(
                SetWindowLong32(
                    windowHandle,
                    index,
                    newValue.ToInt32()));
    }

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
    private struct MinMaxInfo
    {
        public NativePoint Reserved;
        public NativePoint MaxSize;
        public NativePoint MaxPosition;
        public NativePoint MinTrackSize;
        public NativePoint MaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowStyleChange
    {
        public IntPtr OldStyle;
        public IntPtr NewStyle;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRectangle MonitorArea;
        public NativeRectangle WorkArea;
        public uint Flags;
    }
}
