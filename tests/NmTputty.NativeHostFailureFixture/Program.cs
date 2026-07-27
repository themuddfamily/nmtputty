using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;

namespace NmTputty.NativeHostFailureFixture;

internal static class Program
{
    private const string ModePrefix = "--fixture-mode=";
    private const string LogPrefix = "--fixture-log=";
    private const string StatePrefix = "--fixture-state=";
    private const string PuttyWindowClassName = "PuTTY";
    private const string ReconnectWindowTitle =
        "NMT reconnect exhaustion fixture";
    private const uint WsOverlappedWindow = 0x00CF0000;
    private const uint WsVisible = 0x10000000;
    private const int CwUseDefault = unchecked((int)0x80000000);
    private const int SwShowNoActivate = 4;
    private const uint WmDestroy = 0x0002;
    private const uint WmClose = 0x0010;
    private static readonly WindowProcedureDelegate NativeWindowProcedure =
        HandleNativeWindowMessage;

    [STAThread]
    private static int Main(string[] arguments)
    {
        var mode = ReadOption(arguments, ModePrefix) ?? "exit";
        var logPath = ReadOption(arguments, LogPrefix);
        AppendLog(logPath, mode, "started");

        return mode.ToLowerInvariant() switch
        {
            "exit" => ExitImmediately(logPath, mode),
            "no-window" => WaitWithoutWindow(logPath, mode),
            "wrong-window" => RunWrongWindow(logPath, mode),
            "reconnect-exhaustion" => RunReconnectExhaustion(
                logPath,
                mode,
                ReadOption(arguments, StatePrefix)),
            _ => RejectMode(logPath, mode),
        };
    }

    private static int ExitImmediately(string? logPath, string mode)
    {
        AppendLog(logPath, mode, "exiting", "code=23");
        return 23;
    }

    private static int WaitWithoutWindow(string? logPath, string mode)
    {
        AppendLog(logPath, mode, "waiting", "window=none");
        Thread.Sleep(TimeSpan.FromMinutes(2));
        AppendLog(logPath, mode, "exiting", "code=0");
        return 0;
    }

    private static int RunWrongWindow(string? logPath, string mode)
    {
        using var process = Process.GetCurrentProcess();
        var application = new Application
        {
            ShutdownMode = ShutdownMode.OnMainWindowClose,
        };
        var window = new Window
        {
            Title = "NMT incompatible terminal fixture",
            Width = 480,
            Height = 260,
            ShowActivated = false,
            ShowInTaskbar = true,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Content = new System.Windows.Controls.TextBlock
            {
                Margin = new Thickness(24),
                Text = "This window deliberately is not PuTTY.",
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
            },
        };
        window.SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(window).Handle;
            var className = ReadWindowClassName(handle);
            AppendLog(
                logPath,
                mode,
                "window",
                $"handle=0x{handle.ToInt64():X};class={className}");
        };

        var exitCode = application.Run(window);
        AppendLog(logPath, mode, "exiting", $"code={exitCode}");
        return exitCode;
    }

    private static int RunReconnectExhaustion(
        string? logPath,
        string mode,
        string? statePath)
    {
        if (string.IsNullOrWhiteSpace(statePath))
        {
            AppendLog(logPath, mode, "rejected", "missing=fixture-state;code=64");
            return 64;
        }

        int invocation;
        try
        {
            invocation = IncrementInvocationCounter(statePath);
        }
        catch (Exception exception) when (
            exception is IOException or
                UnauthorizedAccessException or
                FormatException or
                OverflowException)
        {
            AppendLog(
                logPath,
                mode,
                "state-error",
                $"type={exception.GetType().Name};code=70");
            return 70;
        }

        AppendLog(logPath, mode, "invocation", $"index={invocation}");
        if (invocation > 1)
        {
            AppendLog(
                logPath,
                mode,
                "exiting",
                $"invocation={invocation};code=23");
            return 23;
        }

        return RunNativePuttyWindow(logPath, mode, invocation);
    }

    private static int IncrementInvocationCounter(string statePath)
    {
        var fullPath = Path.GetFullPath(statePath);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        using var stream = new FileStream(
            fullPath,
            FileMode.OpenOrCreate,
            FileAccess.ReadWrite,
            FileShare.Read);
        if (stream.Length > 32)
        {
            throw new FormatException(
                "The reconnect fixture counter is not a bounded integer.");
        }

        var buffer = new byte[checked((int)stream.Length)];
        var bytesRead = stream.Read(buffer, 0, buffer.Length);
        var currentText = Encoding.UTF8
            .GetString(buffer, 0, bytesRead)
            .Trim();
        var current = currentText.Length == 0
            ? 0
            : int.Parse(
                currentText,
                System.Globalization.CultureInfo.InvariantCulture);
        var next = checked(current + 1);
        var nextBytes = Encoding.UTF8.GetBytes(
            next.ToString(System.Globalization.CultureInfo.InvariantCulture));
        stream.Position = 0;
        stream.SetLength(0);
        stream.Write(nextBytes, 0, nextBytes.Length);
        stream.Flush(flushToDisk: true);
        return next;
    }

    private static int RunNativePuttyWindow(
        string? logPath,
        string mode,
        int invocation)
    {
        var instance = GetModuleHandle(null);
        var windowClass = new WindowClassEx
        {
            Size = checked((uint)Marshal.SizeOf<WindowClassEx>()),
            Instance = instance,
            ClassName = PuttyWindowClassName,
            WindowProcedure = NativeWindowProcedure,
            Cursor = LoadCursor(IntPtr.Zero, new IntPtr(32512)),
            BackgroundBrush = new IntPtr(6),
        };
        if (RegisterClassEx(ref windowClass) == 0)
        {
            var error = Marshal.GetLastWin32Error();
            AppendLog(
                logPath,
                mode,
                "window-error",
                $"stage=register;error={error};code=70");
            return 70;
        }

        var window = CreateWindowEx(
            0,
            PuttyWindowClassName,
            ReconnectWindowTitle,
            WsOverlappedWindow | WsVisible,
            CwUseDefault,
            CwUseDefault,
            720,
            440,
            IntPtr.Zero,
            IntPtr.Zero,
            instance,
            IntPtr.Zero);
        if (window == IntPtr.Zero)
        {
            var error = Marshal.GetLastWin32Error();
            AppendLog(
                logPath,
                mode,
                "window-error",
                $"stage=create;error={error};code=70");
            return 70;
        }

        _ = ShowWindow(window, SwShowNoActivate);
        _ = UpdateWindow(window);
        AppendLog(
            logPath,
            mode,
            "window",
            $"invocation={invocation};handle=0x{window.ToInt64():X};" +
            $"class={ReadWindowClassName(window)}");

        while (true)
        {
            var result = GetMessage(
                out var message,
                IntPtr.Zero,
                0,
                0);
            if (result == 0)
            {
                var exitCode = message.WParam.ToInt32();
                AppendLog(logPath, mode, "exiting", $"code={exitCode}");
                return exitCode;
            }

            if (result < 0)
            {
                var error = Marshal.GetLastWin32Error();
                AppendLog(
                    logPath,
                    mode,
                    "window-error",
                    $"stage=message-loop;error={error};code=70");
                return 70;
            }

            _ = TranslateMessage(ref message);
            _ = DispatchMessage(ref message);
        }
    }

    private static IntPtr HandleNativeWindowMessage(
        IntPtr window,
        uint message,
        IntPtr wParam,
        IntPtr lParam)
    {
        if (message == WmClose)
        {
            _ = DestroyWindow(window);
            return IntPtr.Zero;
        }

        if (message == WmDestroy)
        {
            PostQuitMessage(0);
            return IntPtr.Zero;
        }

        return DefWindowProc(window, message, wParam, lParam);
    }

    private static int RejectMode(string? logPath, string mode)
    {
        AppendLog(logPath, mode, "rejected", "code=64");
        return 64;
    }

    private static string? ReadOption(
        IEnumerable<string> arguments,
        string prefix)
    {
        return arguments
            .FirstOrDefault(
                argument => argument.StartsWith(
                    prefix,
                    StringComparison.OrdinalIgnoreCase))
            ?[prefix.Length..];
    }

    private static void AppendLog(
        string? logPath,
        string mode,
        string eventName,
        string? details = null)
    {
        if (string.IsNullOrWhiteSpace(logPath))
        {
            return;
        }

        try
        {
            var fullPath = Path.GetFullPath(logPath);
            var directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            using var stream = new FileStream(
                fullPath,
                FileMode.Append,
                FileAccess.Write,
                FileShare.ReadWrite);
            using var writer = new StreamWriter(stream, new UTF8Encoding(false));
            writer.Write(DateTimeOffset.UtcNow.ToString("O"));
            writer.Write('|');
            writer.Write(Environment.ProcessId);
            writer.Write('|');
            writer.Write(mode);
            writer.Write('|');
            writer.Write(eventName);
            if (!string.IsNullOrEmpty(details))
            {
                writer.Write('|');
                writer.Write(details);
            }

            writer.WriteLine();
        }
        catch
        {
            // Diagnostic logging must never change the requested fixture mode.
        }
    }

    private static string ReadWindowClassName(IntPtr windowHandle)
    {
        var buffer = new StringBuilder(256);
        var length = GetClassName(
            windowHandle,
            buffer,
            buffer.Capacity);
        return length > 0
            ? buffer.ToString(0, length)
            : "<unavailable>";
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(
        IntPtr windowHandle,
        StringBuilder className,
        int maximumCount);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? moduleName);

    [DllImport(
        "user32.dll",
        CharSet = CharSet.Unicode,
        SetLastError = true)]
    private static extern ushort RegisterClassEx(ref WindowClassEx windowClass);

    [DllImport(
        "user32.dll",
        CharSet = CharSet.Unicode,
        SetLastError = true)]
    private static extern IntPtr CreateWindowEx(
        uint extendedStyle,
        string className,
        string windowName,
        uint style,
        int x,
        int y,
        int width,
        int height,
        IntPtr parent,
        IntPtr menu,
        IntPtr instance,
        IntPtr parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr window, int command);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UpdateWindow(IntPtr window);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetMessage(
        out NativeMessage message,
        IntPtr window,
        uint minimumMessage,
        uint maximumMessage);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TranslateMessage(ref NativeMessage message);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessage(ref NativeMessage message);

    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProc(
        IntPtr window,
        uint message,
        IntPtr wParam,
        IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(IntPtr window);

    [DllImport("user32.dll")]
    private static extern void PostQuitMessage(int exitCode);

    [DllImport("user32.dll")]
    private static extern IntPtr LoadCursor(
        IntPtr instance,
        IntPtr cursorName);

    private delegate IntPtr WindowProcedureDelegate(
        IntPtr window,
        uint message,
        IntPtr wParam,
        IntPtr lParam);

    [StructLayout(
        LayoutKind.Sequential,
        CharSet = CharSet.Unicode)]
    private struct WindowClassEx
    {
        public uint Size;
        public uint Style;
        public WindowProcedureDelegate WindowProcedure;
        public int ClassExtraBytes;
        public int WindowExtraBytes;
        public IntPtr Instance;
        public IntPtr Icon;
        public IntPtr Cursor;
        public IntPtr BackgroundBrush;
        public string? MenuName;
        public string ClassName;
        public IntPtr SmallIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMessage
    {
        public IntPtr Window;
        public uint Message;
        public IntPtr WParam;
        public IntPtr LParam;
        public uint Time;
        public NativePoint Point;
        public uint Private;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }
}
