using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using NmTputty.App.Services;
using NmTputty.Core.Automation;
using NmTputty.Core.Lifecycle;
using NmTputty.Core.Services;

namespace NmTputty.App.Interop;

public sealed class PuttyHost :
    HwndHost,
    ILifecycleTerminalHost
{
    private const int GwlStyle = -16;
    private const long WsChild = 0x40000000L;
    private const long WsVisible = 0x10000000L;
    private const long WsClipSiblings = 0x04000000L;
    private const long WsOverlappedWindow = 0x00CF0000L;
    private const long WsPopup = unchecked((long)0x80000000);
    private const uint WmClose = 0x0010;
    private const uint WmSystemCommand = 0x0112;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpFrameChanged = 0x0020;
    private const uint TpmRightButton = 0x0002;
    private const uint TpmReturnCommand = 0x0100;
    private const int SwHide = 0;
    private const int SwShow = 5;
    private const string HostWindowClassName =
        "NmtPutty.TerminalHost.Dark";
    private const uint HostWindowBackgroundColor = 0x00181310;
    private static readonly object HostWindowClassGate = new();
    private static readonly WindowProcedureCallback HostWindowProcedure =
        DefWindowProcedure;
    private static IntPtr _hostWindowClassInstance;
    private static IntPtr _hostWindowBackgroundBrush;
    private static ushort _hostWindowClassAtom;

    private readonly string? _puttyPath;
    private readonly IReadOnlyList<string> _arguments;
    private readonly IntPtr _existingWindowHandle;
    private readonly string? _expectedWindowClassName;
    private readonly bool _ownsProcess = true;
    private readonly TaskCompletionSource<bool> _hostReady =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private IntPtr _hostHandle;
    private IntPtr _puttyHandle;
    private IntPtr _discoveredWindowHandle;
    private IntPtr _originalStyle;
    private string? _hostedWindowClassName;
    private Process? _process;
    private int _lastExitKind = -1;
    private long _activeOperationGeneration;
    private bool _starting;
    private bool _destroying;
    private bool _detached;
    private bool _titleTrackingEnabled;
    private string? _lastTerminalTitle;
    private DispatcherTimer? _titleTimer;
    private DispatcherTimer? _processExitTimer;
    private Process? _observedProcess;
    private int _nonClientLeft;
    private int _nonClientTop;
    private int _nonClientWidth;
    private int _nonClientHeight;

    public PuttyHost(
        string puttyPath,
        IReadOnlyList<string> arguments,
        string? expectedWindowClassName = null)
    {
        _puttyPath = puttyPath;
        _arguments = arguments;
        _expectedWindowClassName = NormalizeExpectedWindowClassName(
            expectedWindowClassName);
        Focusable = true;
    }

    private PuttyHost(
        Process process,
        IntPtr windowHandle,
        string? expectedWindowClassName)
    {
        _process = process;
        _existingWindowHandle = windowHandle;
        _expectedWindowClassName = expectedWindowClassName;
        _ownsProcess = false;
        _arguments = [];
        Focusable = true;
    }

    public static PuttyHost AttachExisting(
        Process process,
        IntPtr windowHandle,
        string? expectedWindowClassName = null)
    {
        ArgumentNullException.ThrowIfNull(process);
        if (windowHandle == IntPtr.Zero)
        {
            throw new ArgumentException("The terminal window handle is empty.", nameof(windowHandle));
        }

        if (process.HasExited)
        {
            throw new InvalidOperationException("The terminal process has already exited.");
        }

        if (expectedWindowClassName is not null &&
            string.IsNullOrWhiteSpace(expectedWindowClassName))
        {
            throw new ArgumentException(
                "The expected terminal window class is empty.",
                nameof(expectedWindowClassName));
        }

        GetWindowThreadProcessId(windowHandle, out var processId);
        if (processId != unchecked((uint)process.Id))
        {
            throw new InvalidOperationException("The window does not belong to the selected terminal process.");
        }

        var actualClassName = ReadWindowClassName(windowHandle);
        if (string.IsNullOrWhiteSpace(actualClassName))
        {
            throw new InvalidOperationException(
                "The terminal window class could not be read.");
        }

        if (expectedWindowClassName is not null &&
            !actualClassName.Equals(
                expectedWindowClassName.Trim(),
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "The selected terminal window class changed before attachment.");
        }

        return new PuttyHost(
            process,
            windowHandle,
            expectedWindowClassName?.Trim());
    }

    public event Action<ITerminalHost, string>? StatusChanged;

    public event Action<ITerminalHost>? Attached;

    public event Action<ITerminalHost>? ProcessExited;

    public event Action<ITerminalHost, string>? TerminalTitleChanged;

    public FrameworkElement View => this;

    public bool IsAttached => _puttyHandle != IntPtr.Zero && !_detached;

    public bool IsDetached => _detached;

    public bool OwnsProcess => _ownsProcess;

    public int? ProcessId
    {
        get
        {
            try
            {
                return _process is not null && !_process.HasExited ? _process.Id : null;
            }
            catch (InvalidOperationException)
            {
                return null;
            }
        }
    }

    public TerminalExitKind? LastExitKind
    {
        get
        {
            var value = Volatile.Read(ref _lastExitKind);
            return Enum.IsDefined(typeof(TerminalExitKind), value)
                ? (TerminalExitKind)value
                : null;
        }
    }

    public async ValueTask StartProcessAsync(
        long operationGeneration,
        CancellationToken cancellationToken)
    {
        await WaitForHostAsync(cancellationToken).ConfigureAwait(false);
        await InvokeOnDispatcherAsync(
                () => StartProcessCore(operationGeneration),
                cancellationToken)
            .ConfigureAwait(false);
    }

    public async ValueTask DiscoverWindowAsync(
        long operationGeneration,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_ownsProcess)
        {
            throw new InvalidOperationException(
                "An externally attached terminal does not launch or discover " +
                "a new window.");
        }

        if (_activeOperationGeneration != operationGeneration)
        {
            throw new OperationCanceledException(
                "The terminal discovery generation is obsolete.",
                cancellationToken);
        }

        var process = _process ??
            throw new InvalidOperationException(
                "The terminal process has not been started.");
        await InvokeOnDispatcherAsync(
                () => StatusChanged?.Invoke(
                    this,
                    "Discovering terminal window"),
                cancellationToken)
            .ConfigureAwait(false);
        var handle = await WaitForMainWindowAsync(
                process,
                TimeSpan.FromSeconds(15),
                cancellationToken)
            .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (_activeOperationGeneration != operationGeneration ||
            !ReferenceEquals(_process, process))
        {
            throw new OperationCanceledException(
                "The terminal discovery generation is obsolete.",
                cancellationToken);
        }

        _discoveredWindowHandle = handle;
    }

    public async ValueTask HostWindowAsync(
        long operationGeneration,
        TerminalHostOwnership ownership,
        CancellationToken cancellationToken)
    {
        await WaitForHostAsync(cancellationToken).ConfigureAwait(false);
        ValidateOwnership(ownership);

        var hostingTask = await Dispatcher.InvokeAsync(
            () => HostWindowCoreAsync(
                operationGeneration,
                ownership,
                cancellationToken),
            System.Windows.Threading.DispatcherPriority.Normal,
            cancellationToken);
        await hostingTask.ConfigureAwait(false);
    }

    public async ValueTask DetachWindowAsync(
        long operationGeneration,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_activeOperationGeneration != operationGeneration)
        {
            return;
        }

        await InvokeOnDispatcherAsync(Detach, cancellationToken)
            .ConfigureAwait(false);
    }

    public async ValueTask CleanupAttemptAsync(
        long operationGeneration,
        TerminalHostOwnership ownership,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateOwnership(ownership);
        if (_activeOperationGeneration != operationGeneration)
        {
            return;
        }

        await InvokeOnDispatcherAsync(
                () =>
                {
                    CleanupNativeOwnership(ownership);
                    _starting = false;
                    _discoveredWindowHandle = IntPtr.Zero;
                    _hostedWindowClassName = null;
                },
                cancellationToken)
            .ConfigureAwait(false);
    }

    public async ValueTask CleanupSessionAsync(
        TerminalHostOwnership? ownership,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (ownership is null)
        {
            await InvokeOnDispatcherAsync(
                    ReleaseProcessReference,
                    cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        ValidateOwnership(ownership.Value);
        await InvokeOnDispatcherAsync(
                () =>
                {
                    CleanupNativeOwnership(ownership.Value);
                    _starting = false;
                    _discoveredWindowHandle = IntPtr.Zero;
                    _hostedWindowClassName = null;
                },
                cancellationToken)
            .ConfigureAwait(false);
    }

    protected override HandleRef BuildWindowCore(HandleRef hwndParent)
    {
        var hostWindowInstance = EnsureHostWindowClass();
        _hostHandle = CreateWindowEx(
            0,
            HostWindowClassName,
            string.Empty,
            (uint)(WsChild | WsVisible),
            0,
            0,
            Math.Max(1, (int)ActualWidth),
            Math.Max(1, (int)ActualHeight),
            hwndParent.Handle,
            IntPtr.Zero,
            hostWindowInstance,
            IntPtr.Zero);

        if (_hostHandle == IntPtr.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not create terminal host window.");
        }

        _hostReady.TrySetResult(true);
        return new HandleRef(this, _hostHandle);
    }

    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        _destroying = true;
        StopTitleTimer();
        if (!_detached)
        {
            CloseProcess();
        }

        ReleaseProcessReference();
        if (hwnd.Handle != IntPtr.Zero)
        {
            DestroyWindow(hwnd.Handle);
        }

        _hostHandle = IntPtr.Zero;
        _puttyHandle = IntPtr.Zero;
        _discoveredWindowHandle = IntPtr.Zero;
        _hostedWindowClassName = null;
        _hostReady.TrySetResult(false);
    }

    protected override void OnWindowPositionChanged(Rect rcBoundingBox)
    {
        base.OnWindowPositionChanged(rcBoundingBox);
        ResizeChild();
    }

    public void FocusTerminal()
    {
        if (TryValidateHostedWindow())
        {
            _ = TerminalFocusInterop.TryFocus(_puttyHandle);
        }
    }

    public void SetTerminalVisible(bool visible)
    {
        if (TryValidateHostedWindow())
        {
            ShowWindow(_puttyHandle, visible ? SwShow : SwHide);
            if (visible)
            {
                ResizeChild();
            }
        }
    }

    public void SetTitleTracking(bool enabled)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(() => SetTitleTracking(enabled));
            return;
        }

        _titleTrackingEnabled = enabled;
        if (!enabled)
        {
            StopTitleTimer();
            return;
        }

        StartTitleTimer();
    }

    public void SendText(string text)
    {
        EnsureAttached();
        new PuttyWindowMessenger(_puttyHandle, EnsureAttached).SendText(text);
    }

    public void SendText(
        ReadOnlySpan<char> text,
        CancellationToken cancellationToken = default)
    {
        EnsureAttached();
        new PuttyWindowMessenger(_puttyHandle, EnsureAttached).SendText(
            text,
            cancellationToken);
    }

    public void SendKey(
        TerminalAutomationKey key,
        CancellationToken cancellationToken = default)
    {
        EnsureAttached();
        new PuttyWindowMessenger(_puttyHandle, EnsureAttached).SendKey(
            key,
            cancellationToken);
    }

    public void ShowSystemMenu(NativeMenuAnchor? anchor = null)
    {
        EnsureAttached();
        var menu = GetSystemMenu(_puttyHandle, false);
        if (menu == IntPtr.Zero)
        {
            throw new Win32Exception(
                Marshal.GetLastWin32Error(),
                "Could not open the terminal system menu.");
        }

        NativePoint cursor;
        if (anchor is { } requestedAnchor)
        {
            cursor = new NativePoint
            {
                X = requestedAnchor.ScreenX,
                Y = requestedAnchor.ScreenY,
            };
        }
        else if (!GetCursorPos(out cursor))
        {
            throw new Win32Exception(
                Marshal.GetLastWin32Error(),
                "Could not locate the terminal system menu.");
        }

        var menuOwner = Window.GetWindow(this) is { } applicationWindow
            ? new WindowInteropHelper(applicationWindow).Handle
            : IntPtr.Zero;
        if (menuOwner == IntPtr.Zero)
        {
            menuOwner = _puttyHandle;
        }

        var command = TrackPopupMenuEx(
            menu,
            TpmRightButton | TpmReturnCommand,
            cursor.X,
            cursor.Y,
            menuOwner,
            IntPtr.Zero);
        if (command != 0)
        {
            EnsureAttached();
            PostMessage(
                _puttyHandle,
                WmSystemCommand,
                new IntPtr(command),
                IntPtr.Zero);
        }
    }

    public void OpenSettings()
    {
        EnsureAttached();
        var menu = GetSystemMenu(_puttyHandle, false);
        if (menu == IntPtr.Zero)
        {
            throw new Win32Exception(
                Marshal.GetLastWin32Error(),
                "Could not inspect the terminal system menu.");
        }

        if (!NativeSystemMenuCommandResolver.TryFindUniqueEnabledCommand(
                menu,
                "Change Settings",
                out var command))
        {
            throw new InvalidOperationException(
                "The terminal did not expose one enabled Change Settings command.");
        }

        EnsureAttached();
        if (!PostMessage(
                _puttyHandle,
                WmSystemCommand,
                new IntPtr(command),
                IntPtr.Zero))
        {
            throw new Win32Exception(
                Marshal.GetLastWin32Error(),
                "Could not open the terminal settings dialog.");
        }
    }

    public void Detach()
    {
        EnsureAttached();
        Marshal.SetLastPInvokeError(0);
        if (SetParent(_puttyHandle, IntPtr.Zero) == IntPtr.Zero)
        {
            var error = Marshal.GetLastPInvokeError();
            throw error == 0
                ? new InvalidOperationException(
                    "The terminal window could not be detached from its host.")
                : new Win32Exception(
                    error,
                    "The terminal window could not be detached from its host.");
        }

        // Once reparenting succeeds, disposal must never treat this external
        // top-level window as an owned child, even if cosmetic restoration is
        // only partially successful.
        _detached = true;
        StopTitleTimer();
        SetWindowLongPtr(_puttyHandle, GwlStyle, _originalStyle);
        SetWindowPos(
            _puttyHandle,
            IntPtr.Zero,
            100,
            100,
            Math.Max(800, (int)ActualWidth),
            Math.Max(500, (int)ActualHeight),
            SwpNoActivate | SwpFrameChanged);
        ShowWindow(_puttyHandle, SwShow);
        StatusChanged?.Invoke(this, "Detached");
    }

    public void CloseProcess()
    {
        if (!_ownsProcess)
        {
            CleanupAttachedWindow();
            ReleaseProcessReference();
            return;
        }

        var process = _process;
        if (process is null || HasProcessExited(process))
        {
            return;
        }

        var closeRequested = false;
        if (_puttyHandle != IntPtr.Zero)
        {
            try
            {
                EnsureAttached();
                closeRequested = PostMessage(
                    _puttyHandle,
                    WmClose,
                    IntPtr.Zero,
                    IntPtr.Zero);
            }
            catch (InvalidOperationException)
            {
                ClearHostedWindowReference();
            }
        }

        try
        {
            if (!closeRequested)
            {
                closeRequested = process.CloseMainWindow();
            }

            if (closeRequested && process.WaitForExit(2_000))
            {
                return;
            }

            process.Kill(entireProcessTree: true);
            if (!process.WaitForExit(2_000))
            {
                throw new InvalidOperationException(
                    "The owned terminal process did not exit after termination.");
            }
        }
        catch (Exception exception) when (
            (exception is InvalidOperationException or
                Win32Exception or
                NotSupportedException) &&
            HasProcessExited(process))
        {
            // The process exited between the state check and close request.
        }
    }

    private void StartProcessCore(long operationGeneration)
    {
        if (!_ownsProcess)
        {
            throw new InvalidOperationException(
                "An externally attached terminal cannot launch a process.");
        }

        if (_starting || _destroying || _detached)
        {
            throw new InvalidOperationException(
                "The terminal host cannot start another process in its " +
                "current state.");
        }

        ReleaseExitedProcess();
        if (_process is not null)
        {
            throw new InvalidOperationException(
                "The terminal host already owns a running process.");
        }

        if (string.IsNullOrWhiteSpace(_puttyPath) || !File.Exists(_puttyPath))
        {
            throw new FileNotFoundException(
                "The terminal executable was not found.",
                _puttyPath);
        }

        _activeOperationGeneration = operationGeneration;
        _starting = true;
        _discoveredWindowHandle = IntPtr.Zero;
        _puttyHandle = IntPtr.Zero;
        _originalStyle = IntPtr.Zero;
        _hostedWindowClassName = null;
        var startInfo = new ProcessStartInfo
        {
            FileName = _puttyPath,
            UseShellExecute = false,
        };
        foreach (var argument in _arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        StatusChanged?.Invoke(this, "Launching terminal process");
        _process = Process.Start(startInfo)
            ?? throw new InvalidOperationException(
                "Windows did not start the terminal process.");
        Volatile.Write(ref _lastExitKind, -1);
        ConfigureProcessEvents(_process);
    }

    private async Task HostWindowCoreAsync(
        long operationGeneration,
        TerminalHostOwnership ownership,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateOwnership(ownership);

        IntPtr windowHandle;
        if (ownership == TerminalHostOwnership.Attached)
        {
            var process = _process ??
                throw new InvalidOperationException(
                    "The external terminal process is unavailable.");
            if (process.HasExited)
            {
                throw new InvalidOperationException(
                    "The external terminal process has exited.");
            }

            _activeOperationGeneration = operationGeneration;
            _starting = true;
            windowHandle = _existingWindowHandle;
            ConfigureProcessEvents(process);
            StatusChanged?.Invoke(this, "Attaching terminal window");
        }
        else
        {
            if (_activeOperationGeneration != operationGeneration)
            {
                throw new OperationCanceledException(
                    "The terminal hosting generation is obsolete.",
                    cancellationToken);
            }

            windowHandle = _discoveredWindowHandle;
            if (windowHandle == IntPtr.Zero)
            {
                throw new InvalidOperationException(
                    "The terminal window has not been discovered.");
            }

            StatusChanged?.Invoke(this, "Hosting terminal window");
        }

        await EmbedWindowAsync(
            windowHandle,
            operationGeneration,
            cancellationToken);
        _starting = false;
    }

    private void ConfigureProcessEvents(Process process)
    {
        StopProcessExitTimer();
        _observedProcess = process;
        if (_processExitTimer is null)
        {
            _processExitTimer = new DispatcherTimer(
                TimeSpan.FromMilliseconds(100),
                DispatcherPriority.Background,
                ProcessExitTimer_Tick,
                Dispatcher);
        }

        _processExitTimer.Start();
        ObserveProcessExit();
    }

    private async Task EmbedWindowAsync(
        IntPtr windowHandle,
        long operationGeneration,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_destroying ||
            _activeOperationGeneration != operationGeneration ||
            _process?.HasExited != false)
        {
            throw new InvalidOperationException(
                "The terminal window is no longer available for hosting.");
        }

        var windowClassName = ValidateWindowIdentity(windowHandle);
        if (_expectedWindowClassName is not null &&
            !windowClassName.Equals(
                _expectedWindowClassName,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new TerminalLifecycleAdapterException(
                TerminalFailureStage.Hosting,
                TerminalLifecycleFailureCodes.WindowClassMismatch,
                "The terminal window type does not match the selected backend.");
        }

        _puttyHandle = windowHandle;
        _hostedWindowClassName = windowClassName;
        _originalStyle = GetWindowLongPtr(_puttyHandle, GwlStyle);
        var reparented = false;
        try
        {
            Marshal.SetLastPInvokeError(0);
            if (SetParent(_puttyHandle, _hostHandle) == IntPtr.Zero &&
                Marshal.GetLastPInvokeError() != 0)
            {
                throw new Win32Exception(
                    Marshal.GetLastPInvokeError(),
                    "Could not attach the terminal.");
            }

            reparented = true;
            ApplyEmbeddedWindowStyle();
            if (!SetWindowPos(
                    _puttyHandle,
                    IntPtr.Zero,
                    0,
                    0,
                    Math.Max(1, (int)ActualWidth),
                    Math.Max(1, (int)ActualHeight),
                    SwpNoActivate | SwpFrameChanged))
            {
                throw new Win32Exception(
                    Marshal.GetLastPInvokeError(),
                    "Could not size the embedded terminal window.");
            }
        }
        catch
        {
            if (!reparented ||
                RestoreTopLevelAfterFailedEmbedding(windowHandle))
            {
                _puttyHandle = IntPtr.Zero;
                _hostedWindowClassName = null;
            }

            throw;
        }

        EnsureAttached();
        MeasureNonClientArea();
        ResizeChild();
        // PuTTY reapplies part of its non-client style after reparenting. Once
        // that update settles, reapply the child style, force Windows to
        // recalculate the frame, and crop the caption inside our host. Every
        // later resize also repaints the child so newly exposed pixels never
        // show the native host's class background.
        await Task.Delay(120, cancellationToken);
        if (_destroying ||
            _detached ||
            _activeOperationGeneration != operationGeneration ||
            _process?.HasExited != false ||
            _puttyHandle != windowHandle ||
            _hostHandle == IntPtr.Zero)
        {
            throw new InvalidOperationException(
                "The terminal host changed before embedding completed.");
        }

        EnsureAttached();
        RefreshEmbeddedWindowFrame();
        MeasureNonClientArea();
        ResizeChild();
        StatusChanged?.Invoke(this, "Connected");
        StartTitleTimer();
        Attached?.Invoke(this);
        FocusTerminal();
    }

    private async ValueTask WaitForHostAsync(
        CancellationToken cancellationToken)
    {
        var ready = await _hostReady.Task
            .WaitAsync(cancellationToken)
            .ConfigureAwait(false);
        if (!ready || _destroying || _hostHandle == IntPtr.Zero)
        {
            throw new InvalidOperationException(
                "The native terminal host is unavailable.");
        }
    }

    private async ValueTask InvokeOnDispatcherAsync(
        Action action,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Dispatcher.CheckAccess())
        {
            action();
            return;
        }

        await Dispatcher.InvokeAsync(
            action,
            System.Windows.Threading.DispatcherPriority.Normal,
            cancellationToken);
    }

    private void ValidateOwnership(TerminalHostOwnership ownership)
    {
        var expected = _ownsProcess
            ? TerminalHostOwnership.Owned
            : TerminalHostOwnership.Attached;
        if (ownership != expected)
        {
            throw new InvalidOperationException(
                $"The terminal host ownership is '{expected}', not " +
                $"'{ownership}'.");
        }
    }

    private void CleanupNativeOwnership(TerminalHostOwnership ownership)
    {
        if (_detached)
        {
            ReleaseProcessReference();
            return;
        }

        if (ownership == TerminalHostOwnership.Owned)
        {
            CloseProcess();
            ReleaseProcessReference();
            return;
        }

        CleanupAttachedWindow();
        ReleaseProcessReference();
    }

    private void CleanupAttachedWindow()
    {
        if (!IsAttached)
        {
            return;
        }

        try
        {
            EnsureAttached();
        }
        catch (InvalidOperationException)
        {
            // The original external window is already gone or its HWND was
            // reused. Drop our stale reference without touching a different
            // native window.
            ClearHostedWindowReference();
            return;
        }

        Detach();
    }

    private void ClearHostedWindowReference()
    {
        StopTitleTimer();
        _puttyHandle = IntPtr.Zero;
        _discoveredWindowHandle = IntPtr.Zero;
        _originalStyle = IntPtr.Zero;
        _hostedWindowClassName = null;
        _nonClientLeft = 0;
        _nonClientTop = 0;
        _nonClientWidth = 0;
        _nonClientHeight = 0;
    }

    private void StartTitleTimer()
    {
        if (!_titleTrackingEnabled || !IsAttached)
        {
            return;
        }

        if (_titleTimer is null)
        {
            _titleTimer = new DispatcherTimer(
                DispatcherPriority.Background,
                Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(750),
            };
            _titleTimer.Tick += TitleTimer_Tick;
        }

        PublishTerminalTitle();
        _titleTimer?.Start();
    }

    private void StopTitleTimer()
    {
        var timer = _titleTimer;
        if (timer is not null)
        {
            timer.Stop();
            timer.Tick -= TitleTimer_Tick;
            _titleTimer = null;
        }

        _lastTerminalTitle = null;
    }

    private void TitleTimer_Tick(object? sender, EventArgs eventArgs)
    {
        PublishTerminalTitle();
    }

    private void PublishTerminalTitle()
    {
        if (!_titleTrackingEnabled || !TryValidateHostedWindow())
        {
            return;
        }

        var buffer = new StringBuilder(
            OpenSessionOperations.MaximumTitleLength + 1);
        var copied = GetWindowText(
            _puttyHandle,
            buffer,
            buffer.Capacity);
        if (copied <= 0)
        {
            return;
        }

        var rawTitle = buffer.ToString(0, copied);
        var title = new string(
                rawTitle
                    .Where(character => !char.IsControl(character))
                    .ToArray())
            .Trim();
        if (title.Length == 0 ||
            string.Equals(
                title,
                _lastTerminalTitle,
                StringComparison.Ordinal))
        {
            return;
        }

        _lastTerminalTitle = title;
        var handlers = TerminalTitleChanged;
        if (handlers is null)
        {
            return;
        }

        foreach (var handler in handlers
                     .GetInvocationList()
                     .Cast<Action<ITerminalHost, string>>())
        {
            try
            {
                handler(this, title);
            }
            catch
            {
                // A title observer cannot disrupt native host maintenance.
            }
        }
    }

    private void ReleaseExitedProcess()
    {
        var process = _process;
        if (process is null || !HasProcessExited(process))
        {
            return;
        }

        ReleaseProcessReference();
    }

    private void ReleaseProcessReference()
    {
        StopTitleTimer();
        var process = _process;
        if (process is null)
        {
            return;
        }

        _process = null;
        StopProcessExitTimer(process);
        process.Dispose();
    }

    private static bool HasProcessExited(Process process)
    {
        try
        {
            return process.HasExited;
        }
        catch (InvalidOperationException)
        {
            // An invalid wrapper cannot be used for further process control.
            return true;
        }
    }

    private bool RestoreTopLevelAfterFailedEmbedding(IntPtr windowHandle)
    {
        try
        {
            var currentClassName = ValidateWindowIdentity(windowHandle);
            if (string.IsNullOrWhiteSpace(_hostedWindowClassName) ||
                !currentClassName.Equals(
                    _hostedWindowClassName,
                    StringComparison.OrdinalIgnoreCase))
            {
                // The original HWND is gone. Clearing our reference is safer
                // than restoring a replacement window we never hosted.
                return true;
            }

            Marshal.SetLastPInvokeError(0);
            if (SetParent(windowHandle, IntPtr.Zero) == IntPtr.Zero)
            {
                return false;
            }

            _ = SetWindowLongPtr(
                windowHandle,
                GwlStyle,
                _originalStyle);
            _ = SetWindowPos(
                windowHandle,
                IntPtr.Zero,
                100,
                100,
                Math.Max(800, (int)ActualWidth),
                Math.Max(500, (int)ActualHeight),
                SwpNoActivate | SwpFrameChanged);
            _ = ShowWindow(windowHandle, SwShow);
            return true;
        }
        catch (InvalidOperationException)
        {
            // A vanished or reused HWND no longer needs restoration.
            return true;
        }
        catch
        {
            // Best effort: the caller still reports the original embed failure.
            return false;
        }
    }

    private void OnProcessExited(object? sender, EventArgs eventArgs)
    {
        if (sender is not Process exitedProcess ||
            !ReferenceEquals(_process, exitedProcess))
        {
            return;
        }

        Volatile.Write(
            ref _lastExitKind,
            (int)ClassifyExit(exitedProcess));
        BackgroundTaskObserver.Dispatch(
            Dispatcher,
            () =>
            {
                if (!ReferenceEquals(_process, exitedProcess))
                {
                    return;
                }

                _puttyHandle = IntPtr.Zero;
                _discoveredWindowHandle = IntPtr.Zero;
                _hostedWindowClassName = null;
                _starting = false;
                StopTitleTimer();
                if (!_detached)
                {
                    StatusChanged?.Invoke(this, "Disconnected");
                }

                ProcessExited?.Invoke(this);
            },
            "Updating an exited terminal");
    }

    private void ProcessExitTimer_Tick(object? sender, EventArgs eventArgs)
    {
        ObserveProcessExit();
    }

    private void ObserveProcessExit()
    {
        var process = _observedProcess;
        if (process is null ||
            !ReferenceEquals(_process, process))
        {
            StopProcessExitTimer();
            return;
        }

        if (!HasProcessExited(process))
        {
            return;
        }

        StopProcessExitTimer(process);
        OnProcessExited(process, EventArgs.Empty);
    }

    private void StopProcessExitTimer(Process? expectedProcess = null)
    {
        if (expectedProcess is not null &&
            !ReferenceEquals(_observedProcess, expectedProcess))
        {
            return;
        }

        _observedProcess = null;
        _processExitTimer?.Stop();
    }

    private static TerminalExitKind ClassifyExit(Process? process)
    {
        if (process is null)
        {
            return TerminalExitKind.Unexpected;
        }

        try
        {
            return process.ExitCode == 0
                ? TerminalExitKind.Normal
                : TerminalExitKind.Unexpected;
        }
        catch (Exception exception) when (
            exception is InvalidOperationException or
                Win32Exception or
                NotSupportedException)
        {
            return TerminalExitKind.Unexpected;
        }
    }

    private static async Task<IntPtr> WaitForMainWindowAsync(
        Process process,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (process.HasExited)
            {
                throw new TerminalLifecycleAdapterException(
                    TerminalFailureStage.Discovery,
                    TerminalLifecycleFailureCodes.ProcessExitedBeforeWindow,
                    "The terminal process exited before its window was available.");
            }

            process.Refresh();
            if (process.MainWindowHandle != IntPtr.Zero)
            {
                return process.MainWindowHandle;
            }

            await Task.Delay(50, cancellationToken);
        }

        throw new TerminalLifecycleAdapterException(
            TerminalFailureStage.Discovery,
            TerminalLifecycleFailureCodes.WindowDiscoveryTimedOut,
            "Timed out while waiting for the terminal window.");
    }

    private void EnsureAttached()
    {
        if (!IsAttached)
        {
            throw new InvalidOperationException("The terminal session is not attached.");
        }

        var currentClassName = ValidateWindowIdentity(_puttyHandle);
        if (string.IsNullOrWhiteSpace(_hostedWindowClassName) ||
            !currentClassName.Equals(
                _hostedWindowClassName,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "The hosted terminal window identity changed.");
        }
    }

    private bool TryValidateHostedWindow()
    {
        if (!IsAttached)
        {
            return false;
        }

        try
        {
            EnsureAttached();
            return true;
        }
        catch (InvalidOperationException)
        {
            ClearHostedWindowReference();
            return false;
        }
    }

    private string ValidateWindowIdentity(IntPtr windowHandle)
    {
        if (windowHandle == IntPtr.Zero || !IsWindow(windowHandle))
        {
            throw new InvalidOperationException(
                "The hosted terminal window no longer exists.");
        }

        var process = _process ??
            throw new InvalidOperationException(
                "The terminal process is unavailable.");
        int expectedProcessId;
        try
        {
            if (process.HasExited)
            {
                throw new InvalidOperationException(
                    "The terminal process has exited.");
            }

            expectedProcessId = process.Id;
        }
        catch (Exception exception) when (
            exception is InvalidOperationException or
                NotSupportedException)
        {
            throw new InvalidOperationException(
                "The terminal process is unavailable.",
                exception);
        }

        if (GetWindowThreadProcessId(windowHandle, out var nativeProcessId) == 0 ||
            nativeProcessId != unchecked((uint)expectedProcessId))
        {
            throw new InvalidOperationException(
                "The hosted terminal window no longer belongs to its process.");
        }

        var className = ReadWindowClassName(windowHandle);
        return string.IsNullOrWhiteSpace(className)
            ? throw new InvalidOperationException(
                "The hosted terminal window class is unavailable.")
            : className;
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
            : string.Empty;
    }

    private static string? NormalizeExpectedWindowClassName(
        string? expectedWindowClassName)
    {
        if (expectedWindowClassName is null)
        {
            return null;
        }

        var normalized = expectedWindowClassName.Trim();
        if (normalized.Length == 0 ||
            normalized.Length > 255 ||
            normalized.Any(char.IsControl))
        {
            throw new ArgumentException(
                "The expected terminal window class must be a non-empty, " +
                "single-line value of at most 255 characters.",
                nameof(expectedWindowClassName));
        }

        return normalized;
    }

    private static IntPtr EnsureHostWindowClass()
    {
        lock (HostWindowClassGate)
        {
            if (_hostWindowClassAtom != 0)
            {
                return _hostWindowClassInstance;
            }

            var instance = GetModuleHandle(null);
            if (instance == IntPtr.Zero)
            {
                throw new Win32Exception(
                    Marshal.GetLastWin32Error(),
                    "Could not resolve the application module.");
            }

            var backgroundBrush = CreateSolidBrush(
                HostWindowBackgroundColor);
            if (backgroundBrush == IntPtr.Zero)
            {
                throw new Win32Exception(
                    Marshal.GetLastWin32Error(),
                    "Could not create the terminal host background.");
            }

            var windowClass = new WindowClassEx
            {
                Size = unchecked((uint)Marshal.SizeOf<WindowClassEx>()),
                WindowProcedure = HostWindowProcedure,
                Instance = instance,
                BackgroundBrush = backgroundBrush,
                ClassName = HostWindowClassName,
            };
            var atom = RegisterClassEx(ref windowClass);
            if (atom == 0)
            {
                var error = Marshal.GetLastWin32Error();
                _ = DeleteObject(backgroundBrush);
                throw new Win32Exception(
                    error,
                    "Could not register the terminal host window.");
            }

            _hostWindowClassInstance = instance;
            _hostWindowBackgroundBrush = backgroundBrush;
            _hostWindowClassAtom = atom;
            return instance;
        }
    }

    private static IntPtr DefWindowProcedure(
        IntPtr window,
        uint message,
        IntPtr wParam,
        IntPtr lParam)
    {
        return DefWindowProc(window, message, wParam, lParam);
    }

    private void ResizeChild()
    {
        if (!TryValidateHostedWindow())
        {
            return;
        }

        if (SetWindowPos(
                _puttyHandle,
                IntPtr.Zero,
                -_nonClientLeft,
                -_nonClientTop,
                Math.Max(1, (int)ActualWidth) + _nonClientWidth,
                Math.Max(1, (int)ActualHeight) + _nonClientHeight,
                SwpNoActivate))
        {
            RepaintEmbeddedWindow();
        }
    }

    private void MeasureNonClientArea()
    {
        if (!TryValidateHostedWindow() ||
            !GetWindowRect(_puttyHandle, out var windowRect) ||
            !GetClientRect(_puttyHandle, out var clientRect))
        {
            return;
        }

        var clientOrigin = new NativePoint();
        if (!ClientToScreen(_puttyHandle, ref clientOrigin))
        {
            return;
        }

        _nonClientLeft = Math.Max(0, clientOrigin.X - windowRect.Left);
        _nonClientTop = Math.Max(0, clientOrigin.Y - windowRect.Top);
        _nonClientWidth = Math.Max(
            0,
            (windowRect.Right - windowRect.Left) - (clientRect.Right - clientRect.Left));
        _nonClientHeight = Math.Max(
            0,
            (windowRect.Bottom - windowRect.Top) - (clientRect.Bottom - clientRect.Top));
    }

    private void ApplyEmbeddedWindowStyle()
    {
        var embeddedStyle =
            (_originalStyle.ToInt64() &
             ~(WsOverlappedWindow | WsPopup)) |
            WsChild |
            WsVisible |
            WsClipSiblings;
        SetWindowStyleChecked(
            _puttyHandle,
            new IntPtr(embeddedStyle),
            "Could not apply the embedded terminal style.");
    }

    private void RefreshEmbeddedWindowFrame()
    {
        ApplyEmbeddedWindowStyle();
        if (!SetWindowPos(
                _puttyHandle,
                IntPtr.Zero,
                0,
                0,
                0,
                0,
                SwpNoSize |
                SwpNoMove |
                SwpNoZOrder |
                SwpNoActivate |
                SwpFrameChanged))
        {
            throw new Win32Exception(
                Marshal.GetLastPInvokeError(),
                "Could not refresh the embedded terminal frame.");
        }
    }

    private void RepaintEmbeddedWindow()
    {
        _ = InvalidateRect(
            _puttyHandle,
            IntPtr.Zero,
            false);
        _ = UpdateWindow(_puttyHandle);
    }

    private static IntPtr GetWindowLongPtr(IntPtr window, int index)
    {
        return IntPtr.Size == 8
            ? GetWindowLongPtr64(window, index)
            : new IntPtr(GetWindowLong32(window, index));
    }

    private static IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value)
    {
        return IntPtr.Size == 8
            ? SetWindowLongPtr64(window, index, value)
            : new IntPtr(SetWindowLong32(window, index, value.ToInt32()));
    }

    private static void SetWindowStyleChecked(
        IntPtr window,
        IntPtr style,
        string failureMessage)
    {
        Marshal.SetLastPInvokeError(0);
        var previous = SetWindowLongPtr(window, GwlStyle, style);
        var error = Marshal.GetLastPInvokeError();
        if (previous == IntPtr.Zero && error != 0)
        {
            throw new Win32Exception(error, failureMessage);
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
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

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassEx(
        ref WindowClassEx windowClass);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DefWindowProc(
        IntPtr window,
        uint message,
        IntPtr wParam,
        IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string? moduleName);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateSolidBrush(uint color);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr value);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(IntPtr window);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetParent(IntPtr child, IntPtr newParent);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr window);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(
        IntPtr window,
        StringBuilder className,
        int maximumCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(
        IntPtr window,
        StringBuilder text,
        int maximumCount);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr window, int command);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(
        IntPtr window,
        IntPtr insertAfter,
        int x,
        int y,
        int width,
        int height,
        uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(
        IntPtr window,
        uint message,
        IntPtr wParam,
        IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr window, out NativeRect rectangle);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(IntPtr window, out NativeRect rectangle);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClientToScreen(IntPtr window, ref NativePoint point);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool InvalidateRect(
        IntPtr window,
        IntPtr rectangle,
        [MarshalAs(UnmanagedType.Bool)] bool erase);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UpdateWindow(IntPtr window);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetSystemMenu(
        IntPtr window,
        [MarshalAs(UnmanagedType.Bool)] bool revert);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint TrackPopupMenuEx(
        IntPtr menu,
        uint flags,
        int x,
        int y,
        IntPtr owner,
        IntPtr parameters);

    [DllImport("user32.dll", EntryPoint = "GetWindowLong")]
    private static extern int GetWindowLong32(IntPtr window, int index);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
    private static extern IntPtr GetWindowLongPtr64(IntPtr window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLong")]
    private static extern int SetWindowLong32(IntPtr window, int index, int value);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")]
    private static extern IntPtr SetWindowLongPtr64(IntPtr window, int index, IntPtr value);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate IntPtr WindowProcedureCallback(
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
        public WindowProcedureCallback WindowProcedure;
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
}
