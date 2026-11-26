using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Shell;
using Microsoft.Win32;
using NmTputty.App.Interop;
using NmTputty.App.Services;
using NmTputty.App.ViewModels;
using NmTputty.App.Views;
using NmTputty.Core.Automation;
using NmTputty.Core.Lifecycle;
using NmTputty.Core.Models;
using NmTputty.Core.Security;
using NmTputty.Core.Services;
using NmTputty.Core.Sources;
using NmTputty.Core.Terminal;

internal static class Program
{
    private const uint WmChar = 0x0102;
    private const uint WmKeyDown = 0x0100;
    private const uint WmKeyUp = 0x0101;
    private const uint WmImeChar = 0x0286;
    private const uint WmClose = 0x0010;
    private const uint WmDestroy = 0x0002;
    private const uint GuiResourceUserObjects = 1;
    private const int GwlStyle = -16;
    private const long WsBorder = 0x00800000L;
    private const long WsDlgFrame = 0x00400000L;
    private const long WsThickFrame = 0x00040000L;
    private static readonly IntPtr MessageOnlyWindow = new(-3);
    private static readonly StringBuilder ReceivedText = new();
    private static readonly List<ReceivedKeyMessage> ReceivedKeys = [];
    private static readonly List<ReceivedNativeMessage> ReceivedNativeMessages =
        [];
    private static readonly WindowProcedureCallback WindowProcedure = HandleWindowMessage;

    [STAThread]
    private static int Main(string[] args)
    {
        if (args is ["--feature-views", var desktopName]) return FeatureViewScenarios.RunChild(desktopName);
        RunExecutableResolverTests();
        RunTerminalBackendAdapterTests();
        RunConnectionProtocolPresentationTests();
        RunWorkspaceLocationTests();
        RunWorkspaceInstanceCoordinatorTests();
        RunMtputtyConfigurationLocationTests();
        RunOwnedProcessLifetimeTests();
        RunApplicationHotkeyRoutingTests();
        RunNativeSystemMenuResolverTests();
        RunWindowsCredentialProviderTests();
        RunCredentialProviderPresentationTests();
        RunWindowsCredentialBulkUpdateTests();
        RunPuttyRegistryImporterTests();
        RunPuttyCloseWarningSuppressionTests();
        RunTreeContextMenuSelectionTests();
        RunTreeItemViewModelTests();
        RunTabTitleStateTests();
        RunBroadcastSelectionStateTests();
        RunBroadcastSelectionPersistenceTests();
        RunAutomationCapabilityTests();
        RunDockRestoreRenderPlanTests();
        RunWindowChromeResizeStyleTests();
        var puttyBackend = BuiltInTerminalBackends.Catalog.GetRequired(
            BuiltInTerminalBackends.PuttyBackendId);
        var kittyBackend = BuiltInTerminalBackends.Catalog.GetRequired(
            BuiltInTerminalBackends.KittyBackendId);
        Assert(
            puttyBackend.WindowClassName == "PuTTY" &&
            kittyBackend.WindowClassName == "KiTTY",
            "A built-in backend did not declare its native window class.");
        Console.WriteLine(
            "PASS built-in backends declare their native window identity");
        var accessibleBackendChoice = new TerminalBackendChoice(
            puttyBackend.Id,
            puttyBackend.DisplayName,
            IsAvailable: true);
        Assert(
            accessibleBackendChoice.ToString() == "PuTTY",
            "The backend selector exposed record internals instead of its " +
            "display name.");
        Console.WriteLine(
            "PASS terminal backend choices expose concise accessible names");
        Assert(
            BuiltInTerminalBackends.TryFindByWindowClassName(
                " kitty ",
                out var discoveredKittyBackend) &&
            discoveredKittyBackend.Id ==
                BuiltInTerminalBackends.KittyBackendId &&
            !BuiltInTerminalBackends.TryFindByWindowClassName(
                "UnrelatedWindow",
                out _),
            "Native window classes did not resolve to the correct backend.");
        var untitledKitty = new AttachablePuttyWindow(
            new IntPtr(1),
            2,
            string.Empty,
            "KiTTY",
            discoveredKittyBackend.Id,
            discoveredKittyBackend.DisplayName);
        Assert(
            untitledKitty.DisplayTitle == "Untitled KiTTY session" &&
            untitledKitty.ProcessDisplay == "2 · KiTTY",
            "Attachable KiTTY metadata lost its backend identity.");
        Console.WriteLine(
            "PASS attachable native windows retain their terminal backend identity");
        Assert(
            TerminalBackendActionPolicy.Evaluate(
                    puttyBackend,
                    TerminalBackendAction.ShowNativeMenu)
                .IsAvailable,
            "PuTTY did not advertise its native settings menu.");
        Assert(
            TerminalBackendActionPolicy.Evaluate(
                    puttyBackend,
                    TerminalBackendAction.ChangeNativeSettings)
                .IsAvailable,
            "PuTTY did not advertise its native settings dialog.");
        Assert(
            !TerminalBackendActionPolicy.Evaluate(
                    puttyBackend,
                    TerminalBackendAction.ApplyPalette)
                .IsAvailable,
            "PuTTY advertised an unsupported programmatic palette action.");
        Console.WriteLine("PASS PuTTY appearance capability follows its native menu");

        var className = $"NmtPuttyTransportTest-{Guid.NewGuid():N}";
        var instance = GetModuleHandle(null);
        var windowClass = new WindowClass
        {
            Size = unchecked((uint)Marshal.SizeOf<WindowClass>()),
            Instance = instance,
            WindowProcedure = WindowProcedure,
            ClassName = className
        };
        var atom = RegisterClassEx(ref windowClass);
        if (atom == 0)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not register test window.");
        }

        var window = IntPtr.Zero;
        try
        {
            window = CreateWindowEx(
                0,
                className,
                string.Empty,
                0,
                0,
                0,
                0,
                0,
                MessageOnlyWindow,
                IntPtr.Zero,
                instance,
                IntPtr.Zero);
            if (window == IntPtr.Zero)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not create test window.");
            }

            using (var ownedHost = new PuttyHost("not-started.exe", []))
            {
                Assert(ownedHost.OwnsProcess, "A launched host did not report process ownership.");
            }
            Console.WriteLine("PASS launched terminal hosts own their process");

            var hiddenStart = PuttyHost.CreateOwnedProcessStartInfo(
                Path.Combine(
                    Path.GetTempPath(),
                    "nmtputty-terminal",
                    "putty.exe"),
                ["-ssh", "example.invalid"]);
            Assert(
                !hiddenStart.UseShellExecute &&
                hiddenStart.WindowStyle == ProcessWindowStyle.Hidden &&
                hiddenStart.WorkingDirectory == Path.Combine(
                    Path.GetTempPath(),
                    "nmtputty-terminal") &&
                hiddenStart.ArgumentList.SequenceEqual(
                    ["-ssh", "example.invalid"]),
                "An owned terminal launch could expose its top-level window " +
                "before NMT embeds it or lock NMT PuTTY's install directory.");
            Console.WriteLine(
                "PASS owned terminal launches stay hidden until embedded");

            using (var currentProcess = Process.GetCurrentProcess())
            using (var attachedHost = PuttyHost.AttachExisting(currentProcess, window))
            {
                Assert(
                    !attachedHost.OwnsProcess,
                    "An externally attached host claimed process ownership.");
                attachedHost.CloseProcess();
                using var verificationProcess =
                    Process.GetProcessById(Environment.ProcessId);
                Assert(!verificationProcess.HasExited,
                    "Closing an external host terminated its process.");
            }
            Console.WriteLine("PASS externally attached hosts never close their process");

            using (var currentProcess = Process.GetCurrentProcess())
            {
                var rejectedChangedClass = false;
                try
                {
                    using var invalidHost = PuttyHost.AttachExisting(
                        currentProcess,
                        window,
                        "DifferentTerminalClass");
                }
                catch (InvalidOperationException)
                {
                    rejectedChangedClass = true;
                }

                Assert(
                    rejectedChangedClass,
                    "Attachment accepted a window whose class changed.");
            }
            Console.WriteLine("PASS attachment revalidates the selected window class");

            using (var firstHost = new PuttyHost("first-not-started.exe", []))
            using (var secondHost = new PuttyHost("second-not-started.exe", []))
            {
                var lifecycleMachine = new TerminalLifecycleMachine(
                    new TerminalReconnectPolicy
                    {
                        Enabled = true,
                        MaxAttempts = 1,
                        InitialDelay = TimeSpan.FromMilliseconds(250),
                        MaximumDelay = TimeSpan.FromMilliseconds(250),
                        BackoffFactor = 1,
                    },
                    new TerminalExitPolicy
                    {
                        UnexpectedExit = TerminalExitAction.Reconnect,
                    });
                var lifecycleCoordinator = new TerminalLifecycleCoordinator(
                    new NoOpLifecycleAdapter(),
                    lifecycleMachine);
                var session = new TerminalSessionViewModel(
                    new ConnectionProfile(),
                    "Generation",
                    firstHost,
                    lifecycleCoordinator);
                var initialGeneration = session.OperationGeneration;
                session.Host = secondHost;
                Assert(
                    session.OperationGeneration == initialGeneration + 1,
                    "Replacing a terminal host did not advance its automation generation.");
                Assert(
                    session.SendAutomationText(
                        initialGeneration,
                        "stale-secret".AsSpan(),
                        CancellationToken.None) ==
                    TerminalAutomationDeliveryStatus.GenerationMismatch,
                    "Stale automation was not rejected after host replacement.");
                lifecycleMachine.Apply(new StartOwnedTerminal());
                lifecycleMachine.Apply(new OwnedProcessStarted());
                lifecycleMachine.Apply(new TerminalWindowDiscovered());
                lifecycleMachine.Apply(new TerminalHostingCompleted());
                Assert(
                    session.TabTone == TerminalVisualTone.Success,
                    "A connected session did not use the success tab tone.");
                Assert(
                    session.TabVisualState == TerminalVisualState.Active &&
                    session.TabVisualStateLabel == "Active terminal session",
                    "A connected session did not expose its active tab state.");
                session.Status = "Connected";
                Assert(
                    session.TabAutomationHelpText ==
                        "Active terminal session. Connected",
                    "A connected session did not expose accessible state text.");
                Assert(
                    lifecycleCoordinator.Snapshot.OperationGeneration !=
                    session.OperationGeneration,
                    "The automation-generation regression needs distinct " +
                    "lifecycle and session generations.");
                Assert(
                    session.SendAutomationText(
                        lifecycleCoordinator.Snapshot.OperationGeneration,
                        "wrong-generation-domain".AsSpan(),
                        CancellationToken.None) ==
                    TerminalAutomationDeliveryStatus.GenerationMismatch,
                    "Lifecycle generation was incorrectly accepted as an " +
                    "automation target generation.");
                Assert(
                    session.SendAutomationText(
                        session.OperationGeneration,
                        "current-generation".AsSpan(),
                        CancellationToken.None) ==
                    TerminalAutomationDeliveryStatus.TargetUnavailable,
                    "The current session automation generation was rejected " +
                    "before host availability was checked.");
                var connectedGeneration = session.OperationGeneration;
                lifecycleMachine.Apply(
                    new TerminalProcessExited(TerminalExitKind.Unexpected));
                Assert(
                    session.TabTone == TerminalVisualTone.Warning,
                    "A reconnecting session did not use the warning tab tone.");
                Assert(
                    session.TabVisualState ==
                        TerminalVisualState.Reconnecting &&
                    session.TabVisualStateLabel ==
                        "Reconnecting terminal session",
                    "A reconnecting session did not expose its tab state.");
                Assert(
                    session.SendAutomationText(
                        connectedGeneration,
                        "stale-during-backoff".AsSpan(),
                        CancellationToken.None) ==
                    TerminalAutomationDeliveryStatus.TargetUnavailable,
                    "Automation remained available during reconnect backoff.");
                lifecycleMachine.Apply(new ReconnectDelayElapsed());
                Assert(
                    session.OperationGeneration != connectedGeneration,
                    "A reconnect attempt did not advance automation generation.");
                Assert(
                    session.SendAutomationText(
                        connectedGeneration,
                        "stale-after-reconnect".AsSpan(),
                        CancellationToken.None) ==
                    TerminalAutomationDeliveryStatus.GenerationMismatch,
                    "Reconnect did not invalidate automation captured for the old process.");
                lifecycleMachine.Apply(
                    new FailTerminal(
                        new TerminalLifecycleFailure(
                            TerminalFailureStage.Launch,
                            TerminalLifecycleFailureCodes.LaunchFailed,
                            "The terminal process could not be started.",
                            DateTimeOffset.UtcNow)));
                Assert(
                    session.TabTone == TerminalVisualTone.Danger,
                    "A failed session did not use the danger tab tone.");
                Assert(
                    session.TabVisualState == TerminalVisualState.Error &&
                    session.TabVisualStateLabel == "Failed terminal session",
                    "A failed session did not expose its tab state.");
                lifecycleCoordinator
                    .DisposeAsync()
                    .AsTask()
                    .GetAwaiter()
                    .GetResult();
            }
            Console.WriteLine("PASS terminal replacement advances automation generation");
            Console.WriteLine("PASS stale automation is rejected before delivery");
            Console.WriteLine("PASS automation targets use the session generation domain");
            Console.WriteLine("PASS reconnect invalidates captured automation targets");
            Console.WriteLine("PASS terminal lifecycle selects semantic tab tones");

            var targetValidationCount = 0;
            var messenger = new PuttyWindowMessenger(
                window,
                () => targetValidationCount++);
            messenger.SendText("alpha\nbeta\r\n😀");
            Assert(
                ReceivedText.ToString() == "alpha\rbeta\r😀",
                $"Text transport changed data: '{ReceivedText}'.");
            Assert(
                targetValidationCount == ReceivedText.Length,
                "Text delivery did not revalidate every message boundary.");
            Console.WriteLine("PASS targeted text reaches a message-only receiver");
            Console.WriteLine("PASS text target is revalidated for every message");

            var blockedLength = ReceivedText.Length;
            var invalidTargetRejected = false;
            try
            {
                new PuttyWindowMessenger(
                        window,
                        () => throw new InvalidOperationException(
                            "Synthetic target mismatch."))
                    .SendText("must-not-arrive");
            }
            catch (InvalidOperationException)
            {
                invalidTargetRejected = true;
            }

            Assert(
                invalidTargetRejected &&
                ReceivedText.Length == blockedLength,
                "A failed target revalidation still delivered text.");
            Console.WriteLine("PASS failed target revalidation blocks delivery");

            using (var cancelled = new CancellationTokenSource())
            {
                cancelled.Cancel();
                var receivedLength = ReceivedText.Length;
                var cancellationObserved = false;
                try
                {
                    messenger.SendText(
                        "must-not-be-sent".AsSpan(),
                        cancelled.Token);
                }
                catch (OperationCanceledException)
                {
                    cancellationObserved = true;
                }

                Assert(
                    cancellationObserved && ReceivedText.Length == receivedLength,
                    "Cancelled text delivery reached the target window.");
            }
            Console.WriteLine("PASS cancelled text is not delivered");

            messenger.SendKey(TerminalAutomationKey.Left);
            Assert(ReceivedKeys.Count == 2, "Special key did not produce down and up messages.");
            Assert(
                targetValidationCount == ReceivedText.Length + 2,
                "Special-key delivery did not revalidate both message boundaries.");
            var down = ReceivedKeys[0];
            var up = ReceivedKeys[1];
            Assert(
                down.Message == WmKeyDown && up.Message == WmKeyUp,
                "Special key message order changed.");
            Assert(down.VirtualKey == 0x25 && up.VirtualKey == 0x25,
                "Left key virtual-key code changed.");
            Assert((down.Data & 0x01000000) != 0, "Extended-key flag was not set.");
            Assert((down.Data & 0xC0000000) == 0, "Key-down carried key-up flags.");
            Assert((up.Data & 0xC0000000) == 0xC0000000, "Key-up flags were not set.");
            Assert((down.Data & 0x00FF0000) != 0, "Scan code was not included.");
            Console.WriteLine("PASS targeted special key includes Win32 scan metadata");

            var keyMessageCount = ReceivedKeys.Count;
            var validationCount = targetValidationCount;
            messenger.SendKey(TerminalAutomationKey.Escape);
            Assert(
                ReceivedKeys.Count == keyMessageCount + 1,
                "Escape did not produce one direct control-key message.");
            var escape = ReceivedKeys[^1];
            Assert(
                escape.Message == WmImeChar &&
                escape.VirtualKey == 0x1B &&
                escape.Data == 0,
                "Escape did not use PuTTY's direct control-byte path.");
            Assert(
                targetValidationCount == validationCount + 1,
                "Escape delivery did not revalidate its message boundary.");
            Console.WriteLine(
                "PASS Escape uses PuTTY's direct control path");
            foreach (var key in Enum.GetValues<TerminalAutomationKey>())
            {
                if (!TerminalAutomationKeys.TryGetControlCharacter(key, out var controlCharacter))
                {
                    continue;
                }

                var before = ReceivedKeys.Count;
                messenger.SendKey(key);
                var received = ReceivedKeys.Skip(before).Single();
                Assert(received.Message == WmImeChar && received.VirtualKey == controlCharacter && received.Data == 0,
                    $"Control macro {key} did not deliver its exact targeted control byte.");
            }

            Console.WriteLine("PASS named Ctrl macros deliver exact targeted control bytes");

            var lineEndingMessageStart = ReceivedNativeMessages.Count;
            using (var nativeHost = new RecordingTerminalHost(window))
            {
                var coordinator = new TerminalLifecycleCoordinator(
                    new NoOpLifecycleAdapter());
                try
                {
                    _ = coordinator
                        .StartOwnedAsync()
                        .GetAwaiter()
                        .GetResult();
                    var session = new TerminalSessionViewModel(
                        new ConnectionProfile(),
                        "Line endings",
                        nativeHost,
                        coordinator);
                    var sink = new TerminalAutomationSink(
                        System.Windows.Threading.Dispatcher
                            .CurrentDispatcher,
                        sessionId => sessionId == session.Id
                            ? new TerminalAutomationEndpoint(
                                session,
                                puttyBackend)
                            : null);
                    var plan = new TerminalScriptCompiler().Compile(
                        "LF-A\n\nLF-B\nFINAL");
                    var execution = new TerminalAutomationExecutor(
                            sink,
                            new TerminalAutomationExecutorOptions
                            {
                                MaximumConcurrency = 1,
                                DeliveryTimeout =
                                    TimeSpan.FromSeconds(1),
                            })
                        .ExecuteAsync(
                            plan,
                            [
                                new TerminalAutomationTarget(
                                    session.Id,
                                    session.OperationGeneration),
                            ]);
                    var result = AwaitWithDispatcher(execution);
                    Assert(
                        result.CompletedCount == 1 &&
                        result.FailedCount == 0,
                        "The compiled line-ending plan did not complete.");
                }
                finally
                {
                    coordinator
                        .DisposeAsync()
                        .AsTask()
                        .GetAwaiter()
                        .GetResult();
                }
            }

            var lineEndingMessages = ReceivedNativeMessages
                .Skip(lineEndingMessageStart)
                .ToArray();
            var deliveredCharacters = new string(
                lineEndingMessages
                    .Where(message => message.Message == WmChar)
                    .Select(message => unchecked((char)message.Value))
                    .ToArray());
            Assert(
                deliveredCharacters == "LF-ALF-BFINAL",
                "LF-only script text changed during native delivery.");
            Assert(
                lineEndingMessages.Count(message =>
                    message.Message == WmKeyDown &&
                    message.Value == 0x0D) == 3 &&
                lineEndingMessages.Count(message =>
                    message.Message == WmKeyUp &&
                    message.Value == 0x0D) == 3,
                "LF-only or blank lines did not produce exactly three Enters.");
            var finalMessages = lineEndingMessages[^5..];
            Assert(
                finalMessages.All(message =>
                    message.Message == WmChar) &&
                new string(finalMessages
                    .Select(message =>
                        unchecked((char)message.Value))
                    .ToArray()) == "FINAL",
                "The unterminated final line synthesized a native Enter.");
            Console.WriteLine(
                "PASS LF-only, blank, and unterminated lines preserve native delivery");

            RunHungNativeWindowIsolationTests();
            RunThreadedNativeWindowSoakTests();

            Assert(
                PuttyWindowMessenger.EncodeKey(
                    TerminalAutomationKey.F12).VirtualKey == 0x7B,
                "F12 virtual-key mapping changed.");
            Console.WriteLine("PASS function-key automation maps to Win32 virtual keys");
            FeatureViewScenarios.RunAll();
            Console.WriteLine("All app adapter checks passed.");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"FAIL {exception}");
            return 1;
        }
        finally
        {
            if (window != IntPtr.Zero)
            {
                DestroyWindow(window);
            }

            UnregisterClass(className, instance);
            GC.KeepAlive(WindowProcedure);
        }
    }

    private static void RunOwnedProcessLifetimeTests()
    {
        static Process StartSleeper()
        {
            var commandInterpreter =
                Environment.GetEnvironmentVariable("ComSpec") ??
                Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.System),
                    "cmd.exe");
            var startInfo = new ProcessStartInfo
            {
                FileName = commandInterpreter,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            startInfo.ArgumentList.Add("/d");
            startInfo.ArgumentList.Add("/c");
            startInfo.ArgumentList.Add("ping 127.0.0.1 -n 31 > nul");
            return Process.Start(startInfo) ??
                throw new InvalidOperationException(
                    "Windows did not start the lifetime-test process.");
        }

        using (var terminated = StartSleeper())
        {
            using (var lifetime = OwnedProcessLifetimeJob.Attach(terminated))
            {
            }

            Assert(
                terminated.WaitForExit(5_000),
                "Closing an owned lifetime job did not terminate its process.");
        }

        using (var detached = StartSleeper())
        {
            try
            {
                using (var lifetime = OwnedProcessLifetimeJob.Attach(detached))
                {
                    lifetime.AllowProcessToSurviveClose();
                }

                Thread.Sleep(100);
                Assert(
                    !detached.HasExited,
                    "A terminal released for explicit detach was terminated.");
            }
            finally
            {
                if (!detached.HasExited)
                {
                    detached.Kill(entireProcessTree: true);
                    _ = detached.WaitForExit(5_000);
                }
            }
        }

        Console.WriteLine(
            "PASS owned terminal jobs end forced-exit orphans but preserve detach");
    }

    private static void RunWorkspaceInstanceCoordinatorTests()
    {
        var workspacePath = Path.Combine(
            Path.GetTempPath(),
            $"nmtputty-instance-{Guid.NewGuid():N}",
            "workspace.json");
        Assert(
            WorkspaceInstanceCoordinator.CreateObjectName(workspacePath) ==
            WorkspaceInstanceCoordinator.CreateObjectName(
                workspacePath.ToUpperInvariant()),
            "Workspace instance identity changed with path casing.");

        using (var first = new WorkspaceInstanceCoordinator(workspacePath))
        using (var second = new WorkspaceInstanceCoordinator(workspacePath))
        {
            Assert(
                first.TryAcquire(),
                "The first workspace instance did not acquire ownership.");
            var secondAcquired = Task.Run(second.TryAcquire)
                .GetAwaiter()
                .GetResult();
            Assert(
                !secondAcquired,
                "A second process could acquire the same workspace instance.");
            second.SignalPrimary();
        }

        using (var replacement =
               new WorkspaceInstanceCoordinator(workspacePath))
        {
            Assert(
                replacement.TryAcquire(),
                "Workspace ownership was not released during shutdown.");
        }

        Console.WriteLine(
            "PASS workspace instance ownership prevents stale parallel writers");
    }

    private static void RunConnectionProtocolPresentationTests()
    {
        var options = ConnectionProtocolOption.All;
        Assert(
            options.Select(option => option.Value).SequenceEqual(
                Enum.GetValues<ConnectionProtocol>()) &&
            options.Select(option => option.DisplayName).SequenceEqual(
            [
                "SSH",
                "Telnet",
                "Rlogin",
                "Raw",
                "Serial",
            ]) &&
            ConnectionProtocolOption.For(ConnectionProtocol.Ssh).ToString() ==
                "SSH" &&
            options.All(option => option.ToString() == option.DisplayName),
            "Protocol selectors did not expose the canonical user-facing " +
            "labels.");
        Console.WriteLine(
            "PASS protocol selectors display SSH with canonical capitalization");
    }

    private static void RunHungNativeWindowIsolationTests()
    {
        var blockedTarget = new TerminalAutomationTarget(
            Guid.Parse("47000000-0000-0000-0000-000000000001"),
            OperationGeneration: 1);
        var healthyTarget = new TerminalAutomationTarget(
            Guid.Parse("47000000-0000-0000-0000-000000000002"),
            OperationGeneration: 1);
        var plan = new TerminalScriptCompiler().Compile("native-isolation");

        using (var blocked = new ThreadedMessageWindow(
            blockCharacters: true,
            expectedCharacterCount: "native-isolation".Length))
        using (var healthy = new ThreadedMessageWindow(
            blockCharacters: false,
            expectedCharacterCount: "native-isolation".Length))
        {
            var sink = new NativeWindowAutomationSink(
                new Dictionary<Guid, PuttyWindowMessenger>
                {
                    [blockedTarget.SessionId] = new PuttyWindowMessenger(
                        blocked.Handle,
                        validateTarget: null,
                        messageTimeoutMilliseconds: 5_000),
                    [healthyTarget.SessionId] = new PuttyWindowMessenger(
                        healthy.Handle,
                        validateTarget: null,
                        messageTimeoutMilliseconds: 5_000),
                });
            var execution = new TerminalAutomationExecutor(
                    sink,
                    new TerminalAutomationExecutorOptions
                    {
                        MaximumConcurrency = 2,
                        DeliveryTimeout = TimeSpan.FromSeconds(10),
                    })
                .ExecuteAsync(plan, [blockedTarget, healthyTarget]);

            blocked.MessageEntered.Task
                .WaitAsync(TimeSpan.FromSeconds(2))
                .GetAwaiter()
                .GetResult();
            healthy.MessageDelivered.Task
                .WaitAsync(TimeSpan.FromSeconds(2))
                .GetAwaiter()
                .GetResult();

            Assert(
                !execution.IsCompleted &&
                healthy.ReceivedText == "native-isolation",
                "A blocked native target delayed its healthy sibling.");
            blocked.Release();

            var result = execution.GetAwaiter().GetResult();
            Assert(
                result.CompletedCount == 2 &&
                result.FailedCount == 0 &&
                blocked.ReceivedText == "native-isolation",
                "Concurrent native delivery did not complete after release.");
        }

        Console.WriteLine(
            "PASS blocked native messaging leaves healthy automation responsive");

        using (var blocked = new ThreadedMessageWindow(
            blockCharacters: true,
            expectedCharacterCount: "native-isolation".Length))
        using (var healthy = new ThreadedMessageWindow(
            blockCharacters: false,
            expectedCharacterCount: "native-isolation".Length))
        {
            var sink = new NativeWindowAutomationSink(
                new Dictionary<Guid, PuttyWindowMessenger>
                {
                    [blockedTarget.SessionId] = new PuttyWindowMessenger(
                        blocked.Handle,
                        validateTarget: null,
                        messageTimeoutMilliseconds: 100),
                    [healthyTarget.SessionId] = new PuttyWindowMessenger(
                        healthy.Handle,
                        validateTarget: null,
                        messageTimeoutMilliseconds: 100),
                });
            var result = new TerminalAutomationExecutor(
                    sink,
                    new TerminalAutomationExecutorOptions
                    {
                        MaximumConcurrency = 2,
                        DeliveryTimeout = TimeSpan.FromSeconds(1),
                    })
                .ExecuteAsync(plan, [blockedTarget, healthyTarget])
                .GetAwaiter()
                .GetResult();

            Assert(
                blocked.MessageEntered.Task.IsCompletedSuccessfully &&
                result.Outcomes[0].Kind ==
                    TerminalAutomationOutcomeKind.Failed &&
                result.Outcomes[0].ErrorCode ==
                    TerminalAutomationExecutor.DeliveryTimedOutErrorCode &&
                result.Outcomes[1].Kind ==
                    TerminalAutomationOutcomeKind.Completed &&
                healthy.ReceivedText == "native-isolation",
                "A hung native target was not isolated as a delivery timeout.");
        }

        Console.WriteLine(
            "PASS hung native window reports an isolated delivery timeout");
    }

    private static void RunThreadedNativeWindowSoakTests()
    {
        const int iterationCount = 64;
        using var process = Process.GetCurrentProcess();
        process.Refresh();
        var handlesBefore = process.HandleCount;
        var threadsBefore = process.Threads.Count;
        var userObjectsBefore = GetGuiResources(
            process.Handle,
            GuiResourceUserObjects);

        var destroyedHandles = new List<IntPtr>(iterationCount);
        for (var iteration = 0; iteration < iterationCount; iteration++)
        {
            var handle = RunThreadedNativeWindowCycle();
            destroyedHandles.Add(handle);
            Assert(
                !IsWindow(handle),
                $"Native soak HWND 0x{handle.ToInt64():X} survived disposal.");
        }

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        process.Refresh();

        var handlesAfter = process.HandleCount;
        var threadsAfter = process.Threads.Count;
        var userObjectsAfter = GetGuiResources(
            process.Handle,
            GuiResourceUserObjects);
        Assert(
            destroyedHandles.All(handle => !IsWindow(handle)),
            "A destroyed native soak HWND became live again.");
        Assert(
            userObjectsAfter <= userObjectsBefore + 1,
            $"Native soak leaked USER objects: " +
            $"{userObjectsBefore} -> {userObjectsAfter}.");
        Assert(
            handlesAfter <= handlesBefore + 8,
            $"Native soak leaked process handles: " +
            $"{handlesBefore} -> {handlesAfter}.");
        Assert(
            threadsAfter <= threadsBefore + 2,
            $"Native soak leaked threads: " +
            $"{threadsBefore} -> {threadsAfter}.");

        Console.WriteLine(
            $"PASS native HWND soak releases {iterationCount} windows " +
            $"(USER {userObjectsBefore}->{userObjectsAfter}, " +
            $"handles {handlesBefore}->{handlesAfter}, " +
            $"threads {threadsBefore}->{threadsAfter})");
    }

    private static IntPtr RunThreadedNativeWindowCycle()
    {
        using var window = new ThreadedMessageWindow(
            blockCharacters: false,
            expectedCharacterCount: 1);
        new PuttyWindowMessenger(
                window.Handle,
                validateTarget: null,
                messageTimeoutMilliseconds: 1_000)
            .SendText("x");
        window.MessageDelivered.Task
            .WaitAsync(TimeSpan.FromSeconds(1))
            .GetAwaiter()
            .GetResult();
        Assert(
            window.ReceivedText == "x",
            "A native soak window did not receive its targeted character.");
        return window.Handle;
    }

    private static void RunWindowChromeResizeStyleTests()
    {
        var window = new Window
        {
            Width = 800,
            Height = 600,
            ResizeMode = ResizeMode.CanResize,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
        };
        WindowChrome.SetWindowChrome(
            window,
            new WindowChrome
            {
                CaptionHeight = 40,
                GlassFrameThickness = new Thickness(0),
                ResizeBorderThickness = new Thickness(6),
                UseAeroCaptionButtons = false,
            });
        WindowChromeBoundsManager.SetIsEnabled(window, true);

        var handle = IntPtr.Zero;
        try
        {
            handle = new WindowInteropHelper(window).EnsureHandle();
            var style = GetWindowStyle(handle);
            Assert(
                (style & WsThickFrame) != 0,
                "Custom chrome removed WS_THICKFRAME and disabled native " +
                "edge resizing.");
            Assert(
                (style & (WsBorder | WsDlgFrame)) == 0,
                "Custom chrome retained a painted standard frame style.");
        }
        finally
        {
            window.Close();
        }

        Console.WriteLine(
            "PASS custom chrome retains native sizing without a painted frame");
    }

    private static long GetWindowStyle(IntPtr window)
    {
        return IntPtr.Size == 8
            ? GetWindowLongPtr64(window, GwlStyle).ToInt64()
            : GetWindowLong32(window, GwlStyle);
    }

    private static void RunDockRestoreRenderPlanTests()
    {
        var firstId = Guid.NewGuid();
        var secondId = Guid.NewGuid();
        var thirdId = Guid.NewGuid();
        var persisted = new TerminalDockLayoutNode
        {
            Orientation = TerminalSplitOrientation.Rows,
            Ratio = 0.4,
            First = TerminalDockLayoutNode.Leaf(firstId),
            Second = new TerminalDockLayoutNode
            {
                Orientation = TerminalSplitOrientation.Columns,
                Ratio = 0.65,
                First = TerminalDockLayoutNode.Leaf(secondId),
                Second = TerminalDockLayoutNode.Leaf(thirdId)
            }
        };
        var operations = new TerminalDockLayoutOperations();

        var firstRestoreFrame = TerminalDockRenderPlanner.Create(
            operations,
            persisted,
            [firstId],
            true);
        Assert(
            !firstRestoreFrame.CommitToWorkspace &&
            operations.EnumerateSessionIds(firstRestoreFrame.Layout)
                .SequenceEqual([firstId]),
            "Progressive restore did not use a transient current-session layout.");
        Assert(
            persisted.Orientation == TerminalSplitOrientation.Rows &&
            persisted.Ratio == 0.4 &&
            persisted.Second?.Orientation == TerminalSplitOrientation.Columns &&
            persisted.Second.Ratio == 0.65 &&
            operations.EnumerateSessionIds(persisted)
                .SequenceEqual([firstId, secondId, thirdId]),
            "Progressive restore mutated the persisted nested dock tree.");

        var completedRestore = TerminalDockRenderPlanner.Create(
            operations,
            persisted,
            [firstId, secondId, thirdId],
            false);
        Assert(
            completedRestore.CommitToWorkspace &&
            completedRestore.Layout?.Orientation ==
                TerminalSplitOrientation.Rows &&
            completedRestore.Layout.Second?.Orientation ==
                TerminalSplitOrientation.Columns &&
            completedRestore.Layout.Ratio == 0.4 &&
            completedRestore.Layout.Second.Ratio == 0.65,
            "Completed restore did not recover the persisted mixed dock tree.");
        Console.WriteLine(
            "PASS progressive restore preserves the persisted dock tree");
    }

    private static void RunPuttyRegistryImporterTests()
    {
        const string secretCanary = "registry-secret-canary";
        var testRoot =
            $@"Software\NMT PuTTY\Tests\{Guid.NewGuid():N}";
        var sessionsPath = testRoot + @"\Sessions";
        try
        {
            using var sessions = Registry.CurrentUser.CreateSubKey(
                sessionsPath,
                writable: true)
                ?? throw new InvalidOperationException(
                    "Could not create the isolated PuTTY registry fixture.");

            using (var defaults = sessions.CreateSubKey("Default%20Settings"))
            {
                defaults?.SetValue("Protocol", "ssh");
            }

            using (var production = sessions.CreateSubKey(
                       "Production%20SSH"))
            {
                production?.SetValue("HostName", "prod.example.test");
                production?.SetValue("UserName", "operator");
                production?.SetValue("Protocol", "ssh");
                production?.SetValue("PortNumber", 2222);
                production?.SetValue("Password", secretCanary);
            }

            using (var fallback = sessions.CreateSubKey("Fallback"))
            {
                fallback?.SetValue("HostName", "fallback.example.test");
                fallback?.SetValue("Protocol", "999");
                fallback?.SetValue("PortNumber", 70_000);
            }

            using (var malformed = sessions.CreateSubKey("Line%0ABreak"))
            {
                malformed?.SetValue("HostName", "malformed.example.test");
                malformed?.SetValue("Protocol", "ssh");
            }

            var result = new PuttySessionImporter(sessionsPath)
                .ReadProfiles();
            Assert(
                result.Profiles.Count == 2,
                "The isolated registry import returned the wrong profile count.");
            var productionProfile = result.Profiles.Single(
                profile => profile.Name == "Production SSH");
            var fallbackProfile = result.Profiles.Single(
                profile => profile.Name == "Fallback");
            Assert(
                productionProfile.Host == "prod.example.test" &&
                productionProfile.Username == "operator" &&
                productionProfile.Protocol == ConnectionProtocol.Ssh &&
                productionProfile.Port == 2222,
                "The isolated registry profile metadata changed.");
            Assert(
                fallbackProfile.Protocol == ConnectionProtocol.Ssh &&
                fallbackProfile.Port is null &&
                result.DefaultedProtocols == 1 &&
                result.ClearedInvalidPorts == 1,
                "Invalid registry protocol or port metadata was not repaired.");
            Assert(
                result.IgnoredDefaultSettings == 1 &&
                result.SkippedEntries == 1,
                "Default or malformed registry entries changed.");
            Assert(
                !JsonSerializer.Serialize(result).Contains(
                    secretCanary,
                    StringComparison.Ordinal),
                "Registry import exposed a credential value.");

            var kittyImporter =
                PuttySessionImporter.CreateKitty(sessionsPath);
            var kittyResult = kittyImporter.ReadProfiles();
            Assert(
                kittyImporter.DisplayName == "KiTTY" &&
                kittyImporter.TargetFolderName == "KiTTY sessions" &&
                kittyImporter.Descriptor.Id ==
                    BuiltInConnectionSourceIds.KittyRegistry &&
                kittyResult.Profiles.Count == 2 &&
                kittyResult.Profiles.All(profile =>
                    profile.TerminalBackendId ==
                    BuiltInTerminalBackends.KittyBackendId),
                "The isolated KiTTY registry import was not backend scoped.");
            Assert(
                !JsonSerializer.Serialize(kittyResult).Contains(
                    secretCanary,
                    StringComparison.Ordinal),
                "KiTTY registry import exposed a credential value.");
            Console.WriteLine(
                "PASS isolated PuTTY/KiTTY registry import is bounded and secret-free");

            var store = new RecordingWorkspaceStore();
            var synchronizer = new ConnectionSourceSynchronizationService(
                new WorkspaceTreeCommitService(store));
            var document = new WorkspaceDocument();
            var firstSync = synchronizer
                .SynchronizeAsync(
                    document,
                    new PuttySessionImporter(sessionsPath))
                .GetAwaiter()
                .GetResult();
            Assert(
                firstSync.WorkspaceRefresh is
                {
                    AddedProfiles: 2,
                    RefreshedProfiles: 0,
                    UnchangedProfiles: 0,
                    FolderCreated: true,
                } &&
                store.SaveCount == 1 &&
                document.Folders.Single().Name == "PuTTY sessions",
                "The first registry synchronization did not import and persist sessions.");
            Assert(
                document.Profiles.All(profile =>
                    profile.ConnectionSourceId ==
                        BuiltInConnectionSourceIds.PuttyRegistry &&
                    !string.IsNullOrWhiteSpace(
                        profile.ConnectionSourceItemId)),
                "Registry synchronization did not persist source identity.");

            var synchronizedProduction = document.Profiles.Single(profile =>
                profile.PuttySessionName == "Production SSH");
            var productionId = synchronizedProduction.Id;
            synchronizedProduction.Name = "Production Friendly Name";
            synchronizedProduction.StartupScript = "keep-local-script";
            synchronizedProduction.IncludeInBatch = false;
            using (var production = sessions.OpenSubKey(
                       "Production%20SSH",
                       writable: true))
            {
                production?.SetValue(
                    "HostName",
                    "prod-reloaded.example.test");
            }

            using (var operations = sessions.CreateSubKey(
                       "Operations%20SSH"))
            {
                operations?.SetValue(
                    "HostName",
                    "operations.example.test");
                operations?.SetValue("Protocol", "ssh");
                operations?.SetValue("PortNumber", 2200);
            }

            var secondSync = synchronizer
                .SynchronizeAsync(
                    document,
                    new PuttySessionImporter(sessionsPath))
                .GetAwaiter()
                .GetResult();
            var reloadedProduction = document.Profiles.Single(profile =>
                profile.PuttySessionName == "Production SSH");
            Assert(
                secondSync.WorkspaceRefresh is
                {
                    AddedProfiles: 1,
                    RefreshedProfiles: 1,
                    UnchangedProfiles: 1,
                    FolderCreated: false,
                } &&
                store.SaveCount == 2 &&
                document.Profiles.Count == 3,
                "On-demand registry reload returned the wrong synchronization result.");
            Assert(
                reloadedProduction.Id == productionId &&
                reloadedProduction.Host == "prod-reloaded.example.test" &&
                reloadedProduction.Name == "Production Friendly Name" &&
                reloadedProduction.StartupScript == "keep-local-script" &&
                !reloadedProduction.IncludeInBatch,
                "Registry reload did not preserve local profile identity and customization.");
            Assert(
                !JsonSerializer.Serialize(document).Contains(
                    secretCanary,
                    StringComparison.Ordinal),
                "Registry synchronization persisted a credential value.");

            var emptySync = synchronizer
                .SynchronizeAsync(
                    document,
                    new PuttySessionImporter(testRoot + @"\Missing"))
                .GetAwaiter()
                .GetResult();
            Assert(
                emptySync.WorkspaceRefresh is null &&
                emptySync.SourceImport.Profiles.Count == 0 &&
                store.SaveCount == 2,
                "An empty registry synchronization wrote the workspace.");
            Console.WriteLine(
                "PASS PuTTY session reload adds, refreshes, preserves, and persists atomically");
            Console.WriteLine(
                "PASS empty registry reload does not rewrite the workspace");
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(
                testRoot,
                throwOnMissingSubKey: false);
        }
    }

    private static void RunPuttyCloseWarningSuppressionTests()
    {
        var testRoot =
            $@"Software\NMT PuTTY\Tests\{Guid.NewGuid():N}";
        var sessionsPath = testRoot + @"\Sessions";
        try
        {
            using (var sessions = Registry.CurrentUser.CreateSubKey(
                       sessionsPath,
                       writable: true))
            {
                using var defaults = sessions?.CreateSubKey(
                    "Default%20Settings",
                    writable: true);
                defaults?.SetValue(
                    PuttyCloseWarningSuppression.WarningRegistryValueName,
                    1,
                    RegistryValueKind.DWord);

                using var production = sessions?.CreateSubKey(
                    "Production%20SSH",
                    writable: true);
                production?.SetValue("HostName", "example.invalid");
            }

            var defaultsSuppression =
                new PuttyCloseWarningSuppression(sessionsPath, null);
            string firstTemporarySession;
            using (var first = defaultsSuppression.Acquire())
            {
                firstTemporarySession = first.TemporarySessionName ??
                    throw new InvalidOperationException(
                        "A temporary PuTTY session was not created.");
                Assert(
                    ReadWarningValue(
                        sessionsPath,
                        "Default%20Settings") == 1,
                    "The user's default PuTTY close warning was changed.");
                Assert(
                    ReadWarningValue(
                        sessionsPath,
                        firstTemporarySession) == 0,
                    "The temporary PuTTY session did not suppress the warning.");
                using (var second = defaultsSuppression.Acquire())
                {
                    Assert(
                        second.TemporarySessionName is not null &&
                        second.TemporarySessionName != firstTemporarySession,
                        "Overlapping launches shared a temporary session.");
                    Assert(
                        ReadWarningValue(
                            sessionsPath,
                            "Default%20Settings") == 1,
                        "An overlapping launch changed the user's setting.");
                }
            }

            Assert(
                ReadWarningValue(
                    sessionsPath,
                    "Default%20Settings") == 1,
                "The original PuTTY close-warning value changed.");
            Assert(
                Registry.CurrentUser.OpenSubKey(
                    $@"{sessionsPath}\{firstTemporarySession}") is null,
                "A disposed temporary PuTTY session was retained.");

            string productionTemporarySession;
            using (var productionScope = new PuttyCloseWarningSuppression(
                       sessionsPath,
                       "Production SSH").Acquire())
            {
                productionTemporarySession =
                    productionScope.TemporarySessionName ??
                    throw new InvalidOperationException(
                        "The named PuTTY session was not cloned.");
                Assert(
                    ReadWarningValue(
                        sessionsPath,
                        productionTemporarySession) == 0,
                    "A named temporary session did not suppress its warning.");
                using var temporary = Registry.CurrentUser.OpenSubKey(
                    $@"{sessionsPath}\{productionTemporarySession}");
                Assert(
                    string.Equals(
                        temporary?.GetValue("HostName") as string,
                        "example.invalid",
                        StringComparison.Ordinal),
                    "The named PuTTY session values were not cloned.");
            }

            using (var production = Registry.CurrentUser.OpenSubKey(
                       $@"{sessionsPath}\Production%20SSH"))
            {
                Assert(
                    production is not null &&
                    !production.GetValueNames().Contains(
                        PuttyCloseWarningSuppression
                            .WarningRegistryValueName,
                        StringComparer.OrdinalIgnoreCase),
                    "A session without WarnOnClose gained a persistent value.");
            }

            using (var fallback = new PuttyCloseWarningSuppression(
                       sessionsPath,
                       "Missing session").Acquire())
            {
                Assert(
                    fallback.TemporarySessionName is not null &&
                    ReadWarningValue(
                        sessionsPath,
                        fallback.TemporarySessionName) == 0 &&
                    ReadWarningValue(
                        sessionsPath,
                        "Default%20Settings") == 1,
                    "A missing saved session did not fall back to defaults.");
            }

            var staleSessionName =
                PuttyCloseWarningSuppression.TemporarySessionPrefix + "stale";
            using (var stale = Registry.CurrentUser.CreateSubKey(
                       $@"{sessionsPath}\{staleSessionName}",
                       writable: true))
            {
                stale?.SetValue(
                    PuttyCloseWarningSuppression.TemporarySessionMarkerName,
                    1,
                    RegistryValueKind.DWord);
            }

            var unmarkedSessionName =
                PuttyCloseWarningSuppression.TemporarySessionPrefix + "user";
            using (Registry.CurrentUser.CreateSubKey(
                       $@"{sessionsPath}\{unmarkedSessionName}",
                       writable: true))
            {
            }

            using (defaultsSuppression.Acquire())
            {
                Assert(
                    Registry.CurrentUser.OpenSubKey(
                        $@"{sessionsPath}\{staleSessionName}") is null,
                    "A stale marked temporary session was not cleaned up.");
                using var unmarked = Registry.CurrentUser.OpenSubKey(
                    $@"{sessionsPath}\{unmarkedSessionName}");
                Assert(
                    unmarked is not null,
                    "An unmarked registry session was deleted as stale.");
            }

            var suppressedArguments = PuttyHost
                .CreateSuppressedLaunchArguments(
                    ["-load", "Production SSH", "-ssh", "host.invalid"],
                    "temporary-session");
            Assert(
                suppressedArguments.SequenceEqual(
                    ["-load", "temporary-session", "-ssh", "host.invalid"]),
                "The PuTTY launch did not replace the saved-session argument.");
            Assert(
                PuttyCloseWarningSuppression.RetryPendingCleanup() == 0,
                "Temporary PuTTY session cleanup remained pending.");
            Console.WriteLine(
                "PASS NMT-owned PuTTY launches use isolated close-warning sessions");
            Console.WriteLine(
                "PASS stale temporary PuTTY sessions are cleaned without touching user sessions");
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(
                testRoot,
                throwOnMissingSubKey: false);
        }
    }

    private static int? ReadWarningValue(
        string sessionsPath,
        string encodedSessionName)
    {
        using var session = Registry.CurrentUser.OpenSubKey(
            $@"{sessionsPath}\{encodedSessionName}");
        return session?.GetValue(
            PuttyCloseWarningSuppression.WarningRegistryValueName,
            null,
            RegistryValueOptions.DoNotExpandEnvironmentNames) as int?;
    }

    private static void RunTerminalBackendAdapterTests()
    {
        var customDescriptor = new TerminalBackendDescriptor(
            "custom-engine",
            "Custom Engine",
            TerminalBackendCapability.Launch |
            TerminalBackendCapability.Attach |
            TerminalBackendCapability.Detach |
            TerminalBackendCapability.Resize,
            "CustomEngineWindow");
        var custom = new RecordingTerminalBackendAdapter(
            customDescriptor,
            "custom-engine.exe");
        var catalog = new TerminalBackendAdapterCatalog(
            [custom],
            customDescriptor.Id);

        Assert(
            custom.DescriptorReadCount == 1 &&
            custom.SuggestedExecutableReadCount == 1,
            "The terminal adapter catalog did not capture metadata exactly once.");
        Assert(
            ReferenceEquals(catalog.Default.Adapter, custom) &&
            ReferenceEquals(
                catalog.GetRequired("CUSTOM-ENGINE").Adapter,
                custom) &&
            ReferenceEquals(
                catalog.Descriptors.Default,
                catalog.Default.Descriptor),
            "The terminal adapter catalog did not preserve default or ID routing.");
        Assert(
            catalog.TryFindByWindowClassName(
                " customenginewindow ",
                out var nativeRegistration) &&
            ReferenceEquals(nativeRegistration.Adapter, custom),
            "The terminal adapter catalog did not route an attachable window class.");

        var profile = new ConnectionProfile
        {
            Name = "Adapter route",
            Host = "example.invalid",
            Protocol = ConnectionProtocol.Raw,
        };
        Assert(
            catalog.Default.BuildLaunchPreview(profile) ==
                "custom-preview" &&
            custom.PreviewCount == 1 &&
            custom.LastPreviewProfile is not null &&
            !ReferenceEquals(custom.LastPreviewProfile, profile),
            "A custom terminal adapter did not own bounded launch preview generation.");
        using (var host = catalog.Default.CreateOwnedHost(
            "custom-engine.exe",
            profile))
        {
            Assert(
                custom.CreateCount == 1 &&
                custom.LastExecutablePath == "custom-engine.exe" &&
                custom.LastProfile is not null &&
                !ReferenceEquals(custom.LastProfile, profile) &&
                host.OwnsProcess,
                "A custom terminal adapter did not own lifecycle-host creation.");
        }
        Console.WriteLine(
            "PASS custom terminal adapter owns preview and lifecycle-host creation");

        AssertThrows<ArgumentException>(
            () => new TerminalBackendAdapterCatalog(
                [
                    custom,
                    new RecordingTerminalBackendAdapter(
                        new TerminalBackendDescriptor(
                            "duplicate-class",
                            "Duplicate class",
                            TerminalBackendCapability.Attach |
                            TerminalBackendCapability.Detach,
                            "customenginewindow"),
                        "duplicate.exe"),
                ],
                customDescriptor.Id),
            "Duplicate attachable window classes were accepted.");
        AssertThrows<ArgumentException>(
            () => new TerminalBackendAdapterCatalog(
                [
                    new RecordingTerminalBackendAdapter(
                        new TerminalBackendDescriptor(
                            "missing-class",
                            "Missing class",
                            TerminalBackendCapability.Attach |
                            TerminalBackendCapability.Detach),
                        "missing.exe"),
                ],
                "missing-class"),
            "An attachable adapter without a native window class was accepted.");
        AssertThrows<ArgumentException>(
            () => new TerminalBackendAdapterCatalog(
                [
                    new RecordingTerminalBackendAdapter(
                        new TerminalBackendDescriptor(
                            "unsafe-name",
                            "Unsafe executable name",
                            TerminalBackendCapability.Launch),
                        @"folder\unsafe.exe"),
                ],
                "unsafe-name"),
            "An adapter supplied an executable path instead of a bounded file name.");
        var oversizedPreviewAdapter = new RecordingTerminalBackendAdapter(
            new TerminalBackendDescriptor(
                "oversized-preview",
                "Oversized preview",
                TerminalBackendCapability.Launch),
            "oversized.exe")
        {
            PreviewResult = new string(
                'x',
                TerminalBackendAdapterRegistration
                    .MaximumLaunchPreviewLength + 1),
        };
        var oversizedPreviewCatalog = new TerminalBackendAdapterCatalog(
            [oversizedPreviewAdapter],
            "oversized-preview");
        AssertThrows<InvalidOperationException>(
            () => oversizedPreviewCatalog.Default.BuildLaunchPreview(profile),
            "An oversized adapter launch preview was accepted.");
        AssertThrows<ArgumentException>(
            () => new TerminalBackendAdapterCatalog(
                [custom, custom],
                customDescriptor.Id),
            "Duplicate terminal adapter IDs were accepted.");
        AssertThrows<ArgumentNullException>(
            () => new TerminalBackendAdapterCatalog(
                [null!],
                customDescriptor.Id),
            "A null terminal adapter was accepted.");

        var excessive = Enumerable
            .Range(0, TerminalBackendCatalog.MaximumBackends + 1)
            .Select(index =>
                (ITerminalBackendAdapter)new RecordingTerminalBackendAdapter(
                    new TerminalBackendDescriptor(
                        $"engine-{index}",
                        $"Engine {index}",
                        TerminalBackendCapability.Launch),
                    $"engine-{index}.exe"))
            .ToArray();
        AssertThrows<ArgumentOutOfRangeException>(
            () => new TerminalBackendAdapterCatalog(excessive, "engine-0"),
            "An excessive terminal adapter catalog was accepted.");
        Console.WriteLine(
            "PASS terminal adapter composition rejects null, duplicate, ambiguous, and excessive registrations");

        var builtIns = BuiltInTerminalBackends.CreateAdapterCatalog();
        Assert(
            builtIns.All.Count == 2 &&
            builtIns.Default.Descriptor.Id ==
                BuiltInTerminalBackends.PuttyBackendId &&
            builtIns.GetRequired(
                BuiltInTerminalBackends.KittyBackendId)
                .SuggestedExecutableFileName == "kitty.exe",
            "Built-in PuTTY/KiTTY adapters were not composed through the catalog.");
        Assert(
            typeof(SettingsWindow).GetConstructor(
            [
                typeof(WorkspaceSettings),
                typeof(ShellPreferences),
                typeof(CredentialProviderDescriptor),
                typeof(IReadOnlyList<NmTputty.Core.Commands.ShellCommandDescriptor>),
                typeof(SettingsCategory?),
                typeof(string),
                typeof(TerminalBackendAdapterCatalog),
            ]) is not null,
            "Settings does not accept the composed terminal adapter catalog.");
        Console.WriteLine(
            "PASS PuTTY and KiTTY settings use the bounded terminal adapter catalog");
    }

    private static void RunExecutableResolverTests()
    {
        var temporaryDirectory = Path.Combine(
            Path.GetTempPath(),
            $"NmtPuttyResolverTests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temporaryDirectory);
        try
        {
            var puttyPath = Path.Combine(temporaryDirectory, "putty.exe");
            var kittyPath = Path.Combine(temporaryDirectory, "kitty.exe");
            var customPath = Path.Combine(temporaryDirectory, "custom.exe");
            var unsupportedPath = Path.Combine(
                temporaryDirectory,
                "not-an-executable.txt");
            File.WriteAllBytes(puttyPath, []);
            File.WriteAllBytes(kittyPath, []);
            File.WriteAllBytes(customPath, []);
            File.WriteAllText(unsupportedPath, "not executable");

            var catalog = BuiltInTerminalBackends.CreateCatalog();
            var putty = catalog.GetRequired(BuiltInTerminalBackends.PuttyBackendId);
            var kitty = catalog.GetRequired(BuiltInTerminalBackends.KittyBackendId);

            var legacy = new WorkspaceSettings { PuttyPath = puttyPath };
            Assert(
                TerminalExecutableResolver.Find(legacy, putty) == Path.GetFullPath(puttyPath),
                "Legacy PuTTY path was not resolved.");
            Console.WriteLine("PASS legacy PuTTY path resolves through the default backend");

            var separate = new WorkspaceSettings
            {
                PuttyPath = puttyPath,
                TerminalBackendPaths = new Dictionary<string, string>
                {
                    [BuiltInTerminalBackends.KittyBackendId] = kittyPath,
                },
            };
            Assert(
                TerminalExecutableResolver.Find(separate, kitty) == Path.GetFullPath(kittyPath),
                "KiTTY path was not resolved independently.");
            Console.WriteLine("PASS KiTTY uses its independent configured path");

            TerminalExecutableResolver.Remember(separate, putty, puttyPath);
            Assert(
                separate.TerminalBackendPaths[BuiltInTerminalBackends.PuttyBackendId]
                    == Path.GetFullPath(puttyPath)
                && separate.PuttyPath == Path.GetFullPath(puttyPath),
                "Remembering PuTTY did not update legacy and backend settings.");
            Console.WriteLine("PASS PuTTY path migration writes both settings");

            var custom = new TerminalBackendDescriptor(
                "custom",
                "Custom",
                TerminalBackendCapability.Launch);
            separate.TerminalBackendPaths[custom.Id] = customPath;
            Assert(
                TerminalExecutableResolver.Find(separate, custom) == Path.GetFullPath(customPath),
                "Custom backend path was not resolved.");
            Console.WriteLine("PASS custom backend resolves only its configured executable");

            separate.TerminalBackendPaths.Remove(custom.Id);
            Assert(
                TerminalExecutableResolver.Find(separate, custom) is null,
                "Missing custom backend path should not fall back.");
            Console.WriteLine("PASS missing custom backend never falls back to PuTTY");

            separate.TerminalBackendPaths[custom.Id] = unsupportedPath;
            Assert(
                TerminalExecutableResolver.Find(separate, custom) is null,
                "A non-EXE custom backend path was accepted.");
            separate.TerminalBackendPaths[custom.Id] = temporaryDirectory;
            Assert(
                TerminalExecutableResolver.Find(separate, custom) is null,
                "A directory was accepted as a custom backend executable.");
            separate.TerminalBackendPaths[custom.Id] =
                Path.Combine(temporaryDirectory, "missing.exe");
            Assert(
                TerminalExecutableResolver.Find(separate, custom) is null,
                "A missing custom backend executable was accepted.");

            var invalidPuttySettings = new WorkspaceSettings
            {
                PuttyPath = unsupportedPath,
                TerminalBackendPaths = new Dictionary<string, string>
                {
                    [BuiltInTerminalBackends.PuttyBackendId] =
                        unsupportedPath,
                },
            };
            Assert(
                TerminalExecutableResolver.Find(
                    invalidPuttySettings,
                    putty) is null,
                "An invalid explicit PuTTY path silently fell back to another installation.");
            var originalExecutableSearchPath =
                Environment.GetEnvironmentVariable("PATH");
            try
            {
                Environment.SetEnvironmentVariable(
                    "PATH",
                    string.IsNullOrWhiteSpace(originalExecutableSearchPath)
                        ? temporaryDirectory
                        : $"{temporaryDirectory}{Path.PathSeparator}{originalExecutableSearchPath}");
                invalidPuttySettings.PuttyPath = string.Empty;
                invalidPuttySettings.TerminalBackendPaths.Clear();
                Assert(
                    TerminalExecutableResolver.Find(
                        invalidPuttySettings,
                        putty) is not null,
                    "An empty PuTTY path did not permit normal auto-discovery.");
            }
            finally
            {
                Environment.SetEnvironmentVariable(
                    "PATH",
                    originalExecutableSearchPath);
            }
            Console.WriteLine(
                "PASS explicit invalid PuTTY paths do not silently fall back");
            Console.WriteLine(
                "PASS terminal executable paths reject files, directories, and unsupported targets");
        }
        finally
        {
            Directory.Delete(temporaryDirectory, true);
        }
    }

    private static void RunWorkspaceLocationTests()
    {
        var baseDirectory = Path.Combine(
            Path.GetTempPath(),
            "nmtputty-location-tests",
            "app");
        var localApplicationData = Path.Combine(
            Path.GetTempPath(),
            "nmtputty-location-tests",
            "local");

        var installed = WorkspaceLocationPolicy.Resolve(
            [],
            baseDirectory,
            localApplicationData,
            portableMarkerExists: false);
        var longSwitch = WorkspaceLocationPolicy.Resolve(
            ["--portable"],
            baseDirectory,
            localApplicationData,
            portableMarkerExists: false);
        var compatibleSwitch = WorkspaceLocationPolicy.Resolve(
            ["/p"],
            baseDirectory,
            localApplicationData,
            portableMarkerExists: false);
        var marker = WorkspaceLocationPolicy.Resolve(
            ["--unrelated"],
            baseDirectory,
            localApplicationData,
            portableMarkerExists: true);

        var expectedPortablePath = Path.Combine(
            Path.GetFullPath(baseDirectory),
            WorkspaceLocationPolicy.PortableFileName);
        var expectedInstalledPath = Path.Combine(
            Path.GetFullPath(localApplicationData),
            "NMT PuTTY",
            WorkspaceLocationPolicy.InstalledFileName);
        Assert(
            !installed.IsPortable &&
            installed.FilePath == expectedInstalledPath,
            "Installed workspace location changed.");
        Assert(
            longSwitch.IsPortable &&
            longSwitch.FilePath == expectedPortablePath &&
            compatibleSwitch.IsPortable &&
            compatibleSwitch.FilePath == expectedPortablePath &&
            marker.IsPortable &&
            marker.FilePath == expectedPortablePath,
            "A portable selector did not use application-local storage.");
        Assert(
            !installed.FilePath.Equals(
                expectedPortablePath,
                StringComparison.OrdinalIgnoreCase),
            "Portable and installed workspace paths overlap.");
        Console.WriteLine(
            "PASS portable selectors remain isolated from installed-user storage");
    }

    private static void RunMtputtyConfigurationLocationTests()
    {
        var testRoot = Path.Combine(
            Path.GetTempPath(),
            "nmtputty-location-tests",
            Guid.NewGuid().ToString("N"));
        var roamingApplicationData = Path.Combine(testRoot, "roaming");
        var ttyPlusDirectory = Path.Combine(
            roamingApplicationData,
            MtputtyConfigurationLocationPolicy.VendorDirectoryName);
        var expectedFile = Path.Combine(
            ttyPlusDirectory,
            MtputtyConfigurationLocationPolicy.ConfigurationFileName);
        try
        {
            Directory.CreateDirectory(ttyPlusDirectory);
            File.WriteAllText(expectedFile, "<MTPutty />");
            var actual =
                MtputtyConfigurationLocationPolicy.ResolveDialogDefaults(
                    roamingApplicationData);
            Assert(
                actual.InitialDirectory == ttyPlusDirectory &&
                actual.FileName == expectedFile,
                "The MTPuTTY picker did not preselect the default roaming " +
                "configuration file.");
            Console.WriteLine(
                "PASS MTPuTTY import defaults to its roaming configuration file");
        }
        finally
        {
            if (Directory.Exists(testRoot))
            {
                Directory.Delete(testRoot, recursive: true);
            }
        }
    }

    private static void RunWindowsCredentialProviderTests()
    {
        const string canary = "nmtputty-vault-adapter-canary";
        var reference = new CredentialReference(Guid.NewGuid());
        var vault = new WindowsCredentialManagerProvider();
        Assert(
            vault.Descriptor.Id ==
                BuiltInCredentialProviderIds.WindowsCredentialManager &&
            vault.Descriptor.DisplayName == "Windows Credential Manager",
            "Windows Credential Manager provider metadata is invalid.");
        Assert(
            typeof(NmTputty.App.MainWindow).GetConstructor(
            [
                typeof(IWorkspaceStore),
                typeof(WorkspaceDocument),
                typeof(bool),
                typeof(CredentialProviderCatalog),
                typeof(AutomationDirectiveCatalog),
                typeof(TerminalBackendAdapterCatalog),
            ]) is not null,
            "The application composition root does not accept credential and " +
            "automation/terminal provider catalogs.");

        try
        {
            Assert(
                !vault.ExistsAsync(reference)
                    .AsTask()
                    .GetAwaiter()
                    .GetResult(),
                "A random credential target already existed.");

            using (var credential = new CredentialLease(canary.AsSpan()))
            {
                vault.StoreAsync(reference, credential)
                    .AsTask()
                    .GetAwaiter()
                    .GetResult();
            }

            Assert(
                vault.ExistsAsync(reference)
                    .AsTask()
                    .GetAwaiter()
                    .GetResult(),
                "Windows Credential Manager did not retain the test entry.");

            using var retrieved = vault.RetrieveAsync(reference)
                .AsTask()
                .GetAwaiter()
                .GetResult();
            Assert(
                retrieved is not null,
                "Windows Credential Manager did not return the test entry.");
            Span<char> copy = stackalloc char[canary.Length];
            retrieved!.CopyTo(copy);
            Assert(
                copy.SequenceEqual(canary.AsSpan()),
                "Windows Credential Manager changed the credential payload.");
            copy.Clear();

            Assert(
                vault.DeleteAsync(reference)
                    .AsTask()
                    .GetAwaiter()
                    .GetResult(),
                "Windows Credential Manager did not delete the test entry.");
            Assert(
                !vault.DeleteAsync(reference)
                    .AsTask()
                    .GetAwaiter()
                    .GetResult(),
                "Deleting an absent credential did not report false.");
            Console.WriteLine(
                "PASS Windows Credential Manager round-trips disposable credentials");
        }
        finally
        {
            vault.DeleteAsync(reference)
                .AsTask()
                .GetAwaiter()
                .GetResult();
        }
    }

    private static void RunCredentialProviderPresentationTests()
    {
        var descriptor = new CredentialProviderDescriptor(
            "custom.protected-store",
            "Custom protected store");
        var messages = new[]
        {
            CredentialProviderPresentation.CreateStoreOption(
                descriptor,
                profileIsSaved: true),
            CredentialProviderPresentation.CreateStoreOption(
                descriptor,
                profileIsSaved: false),
            CredentialProviderPresentation.CreateBulkUpdateDescription(
                descriptor),
            CredentialProviderPresentation.CreateSettingsDescription(
                descriptor),
            CredentialProviderPresentation.CreateForgetPrompt(
                descriptor,
                "Profile Alpha"),
            CredentialProviderPresentation.CreateUnavailableMessage(
                descriptor),
        };

        Assert(
            messages.All(message =>
                message.Contains(
                    descriptor.DisplayName,
                    StringComparison.Ordinal) &&
                !message.Contains(
                    "Windows Credential Manager",
                    StringComparison.Ordinal)),
            "Credential-provider presentation retained a hard-coded built-in " +
            "provider name.");
        Console.WriteLine(
            "PASS credential UI follows the composed provider metadata");
    }

    private static void RunWindowsCredentialBulkUpdateTests()
    {
        const string originalCanary = "nmtputty-original-vault-canary";
        const string replacementCanary = "nmtputty-bulk-vault-canary";
        var profileIds = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var references = profileIds
            .Select(profileId => new CredentialReference(profileId))
            .ToArray();
        var vault = new WindowsCredentialManagerProvider();

        try
        {
            using (var original =
                   new CredentialLease(originalCanary.AsSpan()))
            {
                vault.StoreAsync(references[0], original)
                    .AsTask()
                    .GetAwaiter()
                    .GetResult();
            }

            using var replacement =
                new CredentialLease(replacementCanary.AsSpan());
            var result = new CredentialBulkUpdateService(vault)
                .ReplaceAsync(profileIds, replacement)
                .GetAwaiter()
                .GetResult();
            Assert(
                result.Kind == CredentialBulkUpdateOutcomeKind.Completed &&
                result.UpdatedCount == profileIds.Length,
                "The Windows bulk credential update did not complete.");

            var copy = new char[replacementCanary.Length];
            try
            {
                foreach (var reference in references)
                {
                    using var retrieved = vault.RetrieveAsync(reference)
                        .AsTask()
                        .GetAwaiter()
                        .GetResult();
                    Assert(
                        retrieved is not null,
                        "A bulk-updated Windows credential was missing.");
                    retrieved!.CopyTo(copy);
                    Assert(
                        copy.AsSpan().SequenceEqual(
                            replacementCanary.AsSpan()),
                        "A bulk-updated Windows credential had the wrong payload.");
                    Array.Clear(copy, 0, copy.Length);
                }
            }
            finally
            {
                Array.Clear(copy, 0, copy.Length);
            }

            Console.WriteLine(
                "PASS Windows Credential Manager bulk-updates disposable targets");
        }
        finally
        {
            foreach (var reference in references)
            {
                vault.DeleteAsync(reference)
                    .AsTask()
                    .GetAwaiter()
                    .GetResult();
            }
        }
    }

    private static void RunTreeContextMenuSelectionTests()
    {
        var tree = new TreeView();
        var folderLabel = new TextBlock
        {
            Text = "Folder to delete",
        };
        var folder = new TreeViewItem
        {
            Header = folderLabel,
        };
        var server = new TreeViewItem
        {
            Header = "Previously selected server",
        };
        tree.Items.Add(folder);
        tree.Items.Add(server);
        var host = new Window
        {
            Content = tree,
            Width = 320,
            Height = 200,
            Left = -10_000,
            Top = -10_000,
            ShowActivated = false,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
        };
        try
        {
            host.Show();
            host.UpdateLayout();
            server.IsSelected = true;

            var selected = TreeContextMenuSelection.TrySelectItem(
                tree,
                folderLabel);

            Assert(
                selected &&
                folder.IsSelected &&
                !server.IsSelected,
                "Right-click targeting did not replace the previously " +
                "selected server with the clicked folder.");
            Assert(
                !TreeContextMenuSelection.TrySelectItem(
                    tree,
                    new object()) &&
                folder.IsSelected,
                "A context click outside the tree items changed selection.");

            var serverActions =
                TreeContextMenuSelection.GetActionState(
                    new TreeItemViewModel(new ConnectionProfile()));
            var folderActions =
                TreeContextMenuSelection.GetActionState(
                    new TreeItemViewModel(new ConnectionFolder()));
            Assert(
                serverActions is
                {
                    ShowServerProperties: true,
                    ShowFolderRename: false,
                } &&
                folderActions is
                {
                    ShowServerProperties: false,
                    ShowFolderRename: true,
                },
                "Tree context actions did not distinguish server properties " +
                "from folder rename.");
        }
        finally
        {
            host.Close();
        }

        Console.WriteLine(
            "PASS tree context commands target the right-clicked item and " +
            "expose type-specific properties actions");
    }

    private static void RunTreeItemViewModelTests()
    {
        var persistentFolder = new ConnectionFolder
        {
            Name = "Persistent",
            IsExpanded = false,
        };
        var persistent = new TreeItemViewModel(persistentFolder);
        persistent.IsExpanded = true;
        Assert(
            persistentFolder.IsExpanded,
            "An ordinary tree node did not persist expansion.");
        Console.WriteLine("PASS ordinary tree expansion updates the folder model");

        var selectionNotifications = 0;
        persistent.PropertyChanged += (_, eventArgs) =>
        {
            if (eventArgs.PropertyName == nameof(TreeItemViewModel.IsSelected))
            {
                selectionNotifications++;
            }
        };
        persistent.IsSelected = true;
        Assert(
            persistent.IsSelected &&
            selectionNotifications == 1,
            "Tree selection state could not be restored through its view model.");
        Console.WriteLine(
            "PASS tree selection state survives a projection rebuild");

        var dropIndicatorNotifications = 0;
        persistent.PropertyChanged += (_, eventArgs) =>
        {
            if (eventArgs.PropertyName ==
                nameof(TreeItemViewModel.DropIndicator))
            {
                dropIndicatorNotifications++;
            }
        };
        persistent.DropIndicator = TreeDropIndicator.Before;
        persistent.DropIndicator = TreeDropIndicator.None;
        Assert(
            persistent.DropIndicator == TreeDropIndicator.None &&
            dropIndicatorNotifications == 2,
            "Tree drag targets did not expose transient insertion feedback.");
        Console.WriteLine(
            "PASS tree drag targets expose transient insertion feedback");

        var filteredFolder = new ConnectionFolder
        {
            Name = "Filtered",
            IsExpanded = false,
        };
        var filtered = new TreeItemViewModel(
            filteredFolder,
            isExpanded: false,
            persistExpansion: false);
        filtered.IsExpanded = true;
        Assert(
            !filteredFolder.IsExpanded,
            "A filtered tree clone changed persistent expansion.");
        Console.WriteLine("PASS filtered tree expansion remains transient");

        var excludedProfile = new ConnectionProfile
        {
            Host = "batch.example.net",
            IncludeInBatch = false,
        };
        Assert(
            new TreeItemViewModel(excludedProfile)
                .Detail.Contains("batch off", StringComparison.Ordinal),
            "The tree did not identify a profile excluded from batch connect.");
        Console.WriteLine("PASS tree identifies profiles excluded from batch connect");

        var productionFolder = new ConnectionFolder
        {
            Name = "Production",
            IsExpanded = false,
        };
        var londonFolder = new ConnectionFolder
        {
            Name = "London",
            ParentId = productionFolder.Id,
            IsExpanded = false,
        };
        var rootGateway = new ConnectionProfile
        {
            Name = "Root Gateway",
            Host = "gateway.example.net",
            FolderId = londonFolder.Id,
        };
        var londonEdge = new ConnectionProfile
        {
            Name = "London Edge",
            Host = "edge.example.net",
            FolderId = londonFolder.Id,
        };
        var production = new TreeItemViewModel(productionFolder);
        var london = new TreeItemViewModel(londonFolder);
        london.Children.Add(new TreeItemViewModel(rootGateway));
        london.Children.Add(new TreeItemViewModel(londonEdge));
        production.Children.Add(london);

        var searchResult = TreeSearchFilter.Apply(
            production,
            " gateway ");
        Assert(
            searchResult is not null &&
            searchResult.SearchMatchKind ==
                TreeSearchMatchKind.Descendant &&
            searchResult.IsExpanded &&
            searchResult.Children.Count == 1,
            "Search did not retain and identify the matching ancestor.");
        var matchingFolder = searchResult!.Children[0];
        Assert(
            matchingFolder.SearchMatchKind ==
                TreeSearchMatchKind.Descendant &&
            matchingFolder.IsExpanded &&
            matchingFolder.Children.Count == 1,
            "Search did not identify the nested matching ancestor.");
        var matchingProfile = matchingFolder.Children[0];
        Assert(
            matchingProfile.Profile == rootGateway &&
            matchingProfile.SearchMatchKind ==
                TreeSearchMatchKind.Direct &&
            matchingProfile.AutomationHelpText.Contains(
                "Matches the current search.",
                StringComparison.Ordinal),
            "Search did not identify the direct profile match accessibly.");
        Assert(
            matchingFolder.AutomationHelpText.Contains(
                "Contains matching sessions.",
                StringComparison.Ordinal) &&
            !productionFolder.IsExpanded &&
            !londonFolder.IsExpanded,
            "Filtered search changed persistent expansion or omitted status.");
        Assert(
            ReferenceEquals(
                production,
                TreeSearchFilter.Apply(production, "   ")),
            "A blank search unnecessarily cloned the tree.");
        Console.WriteLine(
            "PASS tree search identifies direct matches and ancestor folders");
    }

    private static void RunAutomationCapabilityTests()
    {
        using var host = new RecordingTerminalHost();
        var coordinator = new TerminalLifecycleCoordinator(
            new NoOpLifecycleAdapter());
        var session = new TerminalSessionViewModel(
            new ConnectionProfile(),
            "Capabilities",
            host,
            coordinator);
        var backend = new TerminalBackendDescriptor(
            "text-only",
            "Text only",
            TerminalBackendCapability.SendText);
        var sink = new TerminalAutomationSink(
            System.Windows.Threading.Dispatcher.CurrentDispatcher,
            sessionId => sessionId == session.Id
                ? new TerminalAutomationEndpoint(session, backend)
                : null);
        var beforeStartTarget = new TerminalAutomationTarget(
            session.Id,
            session.OperationGeneration);
        var beforeStart = sink
            .SendTextAsync(
                beforeStartTarget,
                "too-early".AsMemory(),
                CancellationToken.None)
            .AsTask()
            .GetAwaiter()
            .GetResult();
        Assert(
            beforeStart ==
            TerminalAutomationDeliveryStatus.TargetUnavailable,
            "Automation was available before the lifecycle reached Running.");

        _ = coordinator.StartOwnedAsync().GetAwaiter().GetResult();
        Assert(
            session.OperationGeneration !=
            beforeStartTarget.OperationGeneration,
            "Starting a lifecycle operation did not advance automation generation.");
        var staleBeforeStart = sink
            .SendTextAsync(
                beforeStartTarget,
                "stale-start".AsMemory(),
                CancellationToken.None)
            .AsTask()
            .GetAwaiter()
            .GetResult();
        Assert(
            staleBeforeStart ==
            TerminalAutomationDeliveryStatus.GenerationMismatch,
            "A target captured before startup remained valid.");

        var target = new TerminalAutomationTarget(
            session.Id,
            session.OperationGeneration);

        backend = new TerminalBackendDescriptor(
            "launch-only",
            "Launch only",
            TerminalBackendCapability.Launch);
        var blockedText = sink
            .SendTextAsync(
                target,
                "blocked".AsMemory(),
                CancellationToken.None)
            .AsTask()
            .GetAwaiter()
            .GetResult();
        Assert(
            blockedText ==
            TerminalAutomationDeliveryStatus.TargetUnavailable,
            "A backend without text capability accepted text automation.");
        Assert(
            host.TextDeliveryCount == 0,
            "Blocked text automation reached the terminal host.");

        backend = new TerminalBackendDescriptor(
            "text-only",
            "Text only",
            TerminalBackendCapability.SendText);
        var deliveredText = sink
            .SendTextAsync(
                target,
                "allowed".AsMemory(),
                CancellationToken.None)
            .AsTask()
            .GetAwaiter()
            .GetResult();
        Assert(
            deliveredText == TerminalAutomationDeliveryStatus.Delivered,
            "A text-capable backend rejected text automation.");
        Assert(
            host.TextDeliveryCount == 1,
            "Text automation did not reach the capable terminal host.");

        var blockedKey = sink
            .SendKeyAsync(
                target,
                TerminalAutomationKey.Enter,
                CancellationToken.None)
            .AsTask()
            .GetAwaiter()
            .GetResult();
        Assert(
            blockedKey ==
            TerminalAutomationDeliveryStatus.TargetUnavailable,
            "A backend without special-key capability accepted a key.");
        Assert(
            host.KeyDeliveryCount == 0,
            "Blocked key automation reached the terminal host.");

        backend = new TerminalBackendDescriptor(
            "text-and-keys",
            "Text and keys",
            TerminalBackendCapability.SendText |
            TerminalBackendCapability.SendSpecialKey);
        var deliveredKey = sink
            .SendKeyAsync(
                target,
                TerminalAutomationKey.Enter,
                CancellationToken.None)
            .AsTask()
            .GetAwaiter()
            .GetResult();
        Assert(
            deliveredKey == TerminalAutomationDeliveryStatus.Delivered,
            "A key-capable backend rejected special-key automation.");
        Assert(
            host.KeyDeliveryCount == 1,
            "Key automation did not reach the capable terminal host.");

        coordinator.DisposeAsync().AsTask().GetAwaiter().GetResult();
        Console.WriteLine(
            "PASS automation delivery follows terminal backend capabilities");
    }

    private static void RunApplicationHotkeyRoutingTests()
    {
        var router = new ApplicationHotkeyRouter();
        router.UpdateBindings(
            new Dictionary<HotkeyAction, string>
            {
                [HotkeyAction.NextSession] = "Ctrl+Tab",
                [HotkeyAction.PreviousSession] = "Ctrl+Tab",
                [HotkeyAction.FocusTerminal] = "Ctrl+OemTilde",
                [HotkeyAction.CloseSession] = "A",
                [HotkeyAction.SendScript] = string.Empty,
            });

        var foreign = router.Route(
            HotkeyInputMessage.KeyDown,
            0x09,
            HotkeyModifiers.Control,
            ownsForegroundProcess: false,
            injected: false);
        Assert(
            !foreign.Consume && foreign.Action is null,
            "A foreign-process hotkey was consumed.");

        var injected = router.Route(
            HotkeyInputMessage.KeyDown,
            0x09,
            HotkeyModifiers.Control,
            ownsForegroundProcess: true,
            injected: true);
        Assert(
            !injected.Consume && injected.Action is null,
            "An injected hotkey was consumed.");

        var unmatched = router.Route(
            HotkeyInputMessage.KeyDown,
            0x09,
            HotkeyModifiers.Control | HotkeyModifiers.Shift,
            ownsForegroundProcess: true,
            injected: false);
        Assert(
            !unmatched.Consume && unmatched.Action is null,
            "A hotkey with extra modifiers was consumed.");

        var firstPress = router.Route(
            HotkeyInputMessage.KeyDown,
            0x09,
            HotkeyModifiers.Control,
            ownsForegroundProcess: true,
            injected: false);
        Assert(
            firstPress.Consume &&
            firstPress.Action == HotkeyAction.NextSession,
            "The first valid hotkey press was not routed.");

        var repeat = router.Route(
            HotkeyInputMessage.KeyDown,
            0x09,
            HotkeyModifiers.Control,
            ownsForegroundProcess: true,
            injected: false);
        Assert(
            repeat.Consume && repeat.Action is null,
            "A held hotkey repeated its action.");

        var injectedRelease = router.Route(
            HotkeyInputMessage.KeyUp,
            0x09,
            HotkeyModifiers.None,
            ownsForegroundProcess: false,
            injected: true);
        Assert(
            !injectedRelease.Consume,
            "An injected release altered the physical hotkey state.");

        var physicalRelease = router.Route(
            HotkeyInputMessage.KeyUp,
            0x09,
            HotkeyModifiers.None,
            ownsForegroundProcess: false,
            injected: false);
        Assert(
            physicalRelease.Consume && physicalRelease.Action is null,
            "The release for a consumed hotkey leaked to another window.");

        var secondPress = router.Route(
            HotkeyInputMessage.KeyDown,
            0x09,
            HotkeyModifiers.Control,
            ownsForegroundProcess: true,
            injected: false);
        Assert(
            secondPress.Consume &&
            secondPress.Action == HotkeyAction.NextSession,
            "A released hotkey could not be invoked again.");

        router.UpdateBindings(
            new Dictionary<HotkeyAction, string>
            {
                [HotkeyAction.FocusTerminal] = "Ctrl+OemTilde",
            });
        var staleRelease = router.Route(
            HotkeyInputMessage.KeyUp,
            0x09,
            HotkeyModifiers.None,
            ownsForegroundProcess: false,
            injected: false);
        Assert(
            !staleRelease.Consume,
            "Updating hotkeys retained a consumed-key state.");

        var focus = router.Route(
            HotkeyInputMessage.KeyDown,
            0xC0,
            HotkeyModifiers.Control,
            ownsForegroundProcess: true,
            injected: false);
        Assert(
            focus.Consume &&
            focus.Action == HotkeyAction.FocusTerminal,
            "The normalized terminal-focus hotkey was not routed.");

        router.UpdateBindings(new Dictionary<HotkeyAction, string> { [HotkeyAction.TerminalMenu] = "WinMenu" });
        var textMenu = router.Route(HotkeyInputMessage.KeyDown, 0x5D, HotkeyModifiers.None, true, false, _ => false);
        Assert(!textMenu.Consume && textMenu.Action is null, "Apps was stolen from application text controls.");
        var terminalMenu = router.Route(HotkeyInputMessage.KeyDown, 0x5D, HotkeyModifiers.None, true, false, _ => true);
        Assert(terminalMenu.Consume && terminalMenu.Action == HotkeyAction.TerminalMenu, "Apps did not route for a terminal.");
        Assert(HotkeyVirtualKeyMapper.TryGet("Apps", out var appsKey) && appsKey == 0x5D, "Apps virtual key mapping is missing.");

        Assert(
            HotkeyVirtualKeyMapper.TryGet("F24", out var functionKey) &&
            functionKey == 0x87 &&
            HotkeyVirtualKeyMapper.TryGet("9", out var digitKey) &&
            digitKey == 0x39 &&
            !HotkeyVirtualKeyMapper.TryGet("Unknown", out _),
            "The hotkey virtual-key map did not cover its bounded key set.");

        Assert(
            HotkeyForegroundScope.IsApplicationProcess(
                40,
                40,
                applicationIsActive: true) &&
            !HotkeyForegroundScope.IsApplicationProcess(
                40,
                40,
                applicationIsActive: false) &&
            HotkeyForegroundScope.IsTerminalProcess(
                41,
                41,
                terminalIsAttached: true,
                terminalIsRunning: true) &&
            !HotkeyForegroundScope.IsTerminalProcess(
                41,
                41,
                terminalIsAttached: false,
                terminalIsRunning: true) &&
            !HotkeyForegroundScope.IsTerminalProcess(
                41,
                41,
                terminalIsAttached: true,
                terminalIsRunning: false) &&
            !HotkeyForegroundScope.IsTerminalProcess(
                41,
                42,
                terminalIsAttached: true,
                terminalIsRunning: true),
            "Foreground scope accepted an inactive or unrelated process.");

        Console.WriteLine(
            "PASS hotkeys reject foreign/injected input and route one owned press event");
        Console.WriteLine(
            "PASS hotkey foreground scope requires an active app or live attached terminal");
    }

    private static void RunNativeSystemMenuResolverTests()
    {
        const uint menuString = 0x00000000;
        const uint menuGrayed = 0x00000001;
        var menu = CreatePopupMenu();
        Assert(menu != IntPtr.Zero, "Could not create the native menu fixture.");
        try
        {
            Assert(
                AppendMenu(
                    menu,
                    menuString,
                    new UIntPtr(0x1234),
                    "&Change   Settings...\tCtrl+S"),
                "Could not add the native settings command fixture.");
            Assert(
                AppendMenu(
                    menu,
                    menuString | menuGrayed,
                    new UIntPtr(0x5678),
                    "Disabled command"),
                "Could not add the disabled native command fixture.");
            Assert(
                NativeSystemMenuCommandResolver
                    .TryFindUniqueEnabledCommand(
                        menu,
                        "Change Settings",
                        out var command) &&
                command == 0x1234,
                "The native settings command was not resolved by normalized label.");
            Assert(
                !NativeSystemMenuCommandResolver
                    .TryFindUniqueEnabledCommand(
                        menu,
                        "Disabled command",
                        out _),
                "A disabled native command was accepted.");
            Assert(
                NativeSystemMenuCommandResolver.NormalizeLabel(
                    "  &Change Settings\u2026  ") ==
                    "Change Settings",
                "Native menu label normalization changed.");

            Assert(
                AppendMenu(
                    menu,
                    menuString,
                    new UIntPtr(0x9ABC),
                    "Change Settings"),
                "Could not add the duplicate native settings fixture.");
            Assert(
                !NativeSystemMenuCommandResolver
                    .TryFindUniqueEnabledCommand(
                        menu,
                        "Change Settings",
                        out _),
                "An ambiguous native settings command was accepted.");
        }
        finally
        {
            _ = DestroyMenu(menu);
        }

        Console.WriteLine(
            "PASS native settings command discovery is bounded, normalized, and unique");
    }

    private static void RunTabTitleStateTests()
    {
        using var host = new RecordingTerminalHost();
        var session = new TerminalSessionViewModel(
            new ConnectionProfile(),
            "Profile title",
            host,
            new TerminalLifecycleCoordinator(new NoOpLifecycleAdapter()));

        session.SetTerminalWindowTitle("Terminal title");
        Assert(
            session.Title == "Profile title" &&
            session.PreferredTitle == "Profile title" &&
            session.TerminalWindowTitle == "Terminal title",
            "A tracked terminal title did not remain separate from the display title.");

        session.SetPreferredTitle("Manual title");
        Assert(
            session.Title == "Manual title" &&
            session.PreferredTitle == "Manual title" &&
            session.TerminalWindowTitle == "Terminal title",
            "A manual title did not preserve the terminal window subtitle.");

        session.SetTerminalWindowTitle("Another terminal title");
        session.RestorePreferredTitle();
        Assert(
            session.Title == "Manual title" &&
            session.PreferredTitle == "Manual title" &&
            session.TerminalWindowTitle == "Another terminal title" &&
            session.TabAutomationHelpText.Contains(
                "Terminal window title: Another terminal title",
                StringComparison.Ordinal),
            "The live terminal subtitle did not survive display-title restoration.");
        Console.WriteLine(
            "PASS terminal window titles remain beneath persistent display titles");
    }

    private static void RunBroadcastSelectionStateTests()
    {
        using var host = new RecordingTerminalHost();
        var session = new TerminalSessionViewModel(
            new ConnectionProfile(),
            "Restored target",
            host,
            new TerminalLifecycleCoordinator(new NoOpLifecycleAdapter()),
            includeInBroadcast: false);

        Assert(
            !session.IncludeInBroadcast,
            "A restored script-target exclusion was not applied.");
        session.IncludeInBroadcast = true;
        Assert(
            session.IncludeInBroadcast,
            "A script-target checkbox change was not retained by the session.");
        Console.WriteLine(
            "PASS script broadcast selection restores on the session model");
    }

    private static void RunBroadcastSelectionPersistenceTests()
    {
        using var host = new RecordingTerminalHost();
        var session = new TerminalSessionViewModel(
            new ConnectionProfile(),
            "Persistence target",
            host,
            new TerminalLifecycleCoordinator(new NoOpLifecycleAdapter()));
        var persistence = new BroadcastSelectionPersistence();
        var captures = new List<bool>();

        var saved = persistence.ApplyAsync(
                session,
                include: false,
                () => captures.Add(session.IncludeInBroadcast),
                () => Task.FromResult(true))
            .GetAwaiter()
            .GetResult();
        Assert(
            saved &&
            !session.IncludeInBroadcast &&
            captures.SequenceEqual([false]),
            "A saved script-target change did not remain applied.");

        captures.Clear();
        var rejected = persistence.ApplyAsync(
                session,
                include: true,
                () => captures.Add(session.IncludeInBroadcast),
                () => Task.FromResult(false))
            .GetAwaiter()
            .GetResult();
        Assert(
            !rejected &&
            !session.IncludeInBroadcast &&
            captures.SequenceEqual([true, false]),
            "A failed script-target save did not restore the previous state.");

        captures.Clear();
        var exceptionObserved = false;
        try
        {
            persistence.ApplyAsync(
                    session,
                    include: true,
                    () => captures.Add(session.IncludeInBroadcast),
                    () => throw new InvalidOperationException(
                        "Synthetic save failure."))
                .GetAwaiter()
                .GetResult();
        }
        catch (InvalidOperationException exception) when (
            exception.Message == "Synthetic save failure.")
        {
            exceptionObserved = true;
        }

        Assert(
            exceptionObserved &&
            !session.IncludeInBroadcast &&
            captures.SequenceEqual([true, false]),
            "An exceptional script-target save did not roll back safely.");
        Console.WriteLine(
            "PASS script broadcast selection saves or rolls back atomically");
        using var secondHost = new RecordingTerminalHost();
        var second = new TerminalSessionViewModel(new ConnectionProfile(), "Other target", secondHost,
            new TerminalLifecycleCoordinator(new NoOpLifecycleAdapter()));
        var selection = new Dictionary<TerminalSessionViewModel, bool> { [session] = true, [second] = false };
        var saveCount = 0;
        var bulkFailed = persistence.ApplyManyAsync(selection, () => { }, () =>
        {
            saveCount++;
            Assert(session.IncludeInBroadcast && !second.IncludeInBroadcast,
                "Bulk selection was not captured as one state.");
            return Task.FromResult(false);
        }).GetAwaiter().GetResult();
        Assert(!bulkFailed && !session.IncludeInBroadcast && second.IncludeInBroadcast && saveCount == 1,
            "Failed bulk target selection did not restore every recipient in one transaction.");
        var bulkSaved = persistence.ApplyManyAsync(selection, () => { }, () => Task.FromResult(true))
            .GetAwaiter().GetResult();
        Assert(bulkSaved && session.IncludeInBroadcast && !second.IncludeInBroadcast,
            "Successful bulk target selection was lost.");
        Console.WriteLine("PASS bulk script-target selection saves once and restores every target on failure");
    }

    private static IntPtr HandleWindowMessage(
        IntPtr window,
        uint message,
        IntPtr wParam,
        IntPtr lParam)
    {
        if (message == WmChar)
        {
            ReceivedNativeMessages.Add(
                new ReceivedNativeMessage(
                    message,
                    unchecked((int)wParam.ToInt64())));
            ReceivedText.Append(unchecked((char)wParam.ToInt64()));
            return IntPtr.Zero;
        }

        if (message is WmKeyDown or WmKeyUp or WmImeChar)
        {
            ReceivedNativeMessages.Add(
                new ReceivedNativeMessage(
                    message,
                    unchecked((int)wParam.ToInt64())));
            ReceivedKeys.Add(new ReceivedKeyMessage(
                message,
                unchecked((int)wParam.ToInt64()),
                unchecked((uint)lParam.ToInt64())));
            return IntPtr.Zero;
        }

        return DefWindowProc(window, message, wParam, lParam);
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static void AssertThrows<TException>(
        Action action,
        string message)
        where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException)
        {
            return;
        }

        throw new InvalidOperationException(message);
    }

    private static T AwaitWithDispatcher<T>(Task<T> task)
    {
        ArgumentNullException.ThrowIfNull(task);
        if (task.IsCompleted)
        {
            return task.GetAwaiter().GetResult();
        }

        var dispatcher =
            System.Windows.Threading.Dispatcher.CurrentDispatcher;
        var frame = new System.Windows.Threading.DispatcherFrame();
        _ = task.ContinueWith(
            _ => dispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.Send,
                new Action(() => frame.Continue = false)),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        System.Windows.Threading.Dispatcher.PushFrame(frame);
        return task.GetAwaiter().GetResult();
    }

    private readonly record struct ReceivedKeyMessage(uint Message, int VirtualKey, uint Data);

    private readonly record struct ReceivedNativeMessage(
        uint Message,
        int Value);

    private sealed class NativeWindowAutomationSink(
        IReadOnlyDictionary<Guid, PuttyWindowMessenger> messengers)
        : ITerminalAutomationSink
    {
        private readonly IReadOnlyDictionary<Guid, PuttyWindowMessenger>
            _messengers = messengers ??
                throw new ArgumentNullException(nameof(messengers));

        public ValueTask<TerminalAutomationDeliveryStatus> SendTextAsync(
            TerminalAutomationTarget target,
            ReadOnlyMemory<char> text,
            CancellationToken cancellationToken)
        {
            if (!_messengers.TryGetValue(
                    target.SessionId,
                    out var messenger))
            {
                return ValueTask.FromResult(
                    TerminalAutomationDeliveryStatus.TargetUnavailable);
            }

            messenger.SendText(text.Span, cancellationToken);
            return ValueTask.FromResult(
                TerminalAutomationDeliveryStatus.Delivered);
        }

        public ValueTask<TerminalAutomationDeliveryStatus> SendKeyAsync(
            TerminalAutomationTarget target,
            TerminalAutomationKey key,
            CancellationToken cancellationToken)
        {
            if (!_messengers.TryGetValue(
                    target.SessionId,
                    out var messenger))
            {
                return ValueTask.FromResult(
                    TerminalAutomationDeliveryStatus.TargetUnavailable);
            }

            if (key != TerminalAutomationKey.Enter)
            {
                throw new NotSupportedException(
                    "The native isolation fixture only requires Enter.");
            }

            messenger.SendKey(key, cancellationToken);
            return ValueTask.FromResult(
                TerminalAutomationDeliveryStatus.Delivered);
        }
    }

    private sealed class ThreadedMessageWindow : IDisposable
    {
        private readonly bool _blockCharacters;
        private readonly int _expectedCharacterCount;
        private readonly string _className =
            $"NmtPuttyThreadedTransportTest-{Guid.NewGuid():N}";
        private readonly ManualResetEventSlim _release = new(false);
        private readonly object _receivedSync = new();
        private readonly List<char> _received = [];
        private readonly TaskCompletionSource<IntPtr> _ready =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Thread _thread;
        private readonly WindowProcedureCallback _windowProcedure;
        private IntPtr _instance;
        private IntPtr _window;
        private ushort _atom;
        private Exception? _threadFailure;
        private bool _disposed;

        public ThreadedMessageWindow(
            bool blockCharacters,
            int expectedCharacterCount)
        {
            if (expectedCharacterCount < 1)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(expectedCharacterCount));
            }

            _blockCharacters = blockCharacters;
            _expectedCharacterCount = expectedCharacterCount;
            _windowProcedure = HandleMessage;
            _thread = new Thread(ThreadMain)
            {
                IsBackground = true,
                Name = $"NMT PuTTY test HWND {Guid.NewGuid():N}",
            };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
            Handle = _ready.Task
                .WaitAsync(TimeSpan.FromSeconds(2))
                .GetAwaiter()
                .GetResult();
        }

        public IntPtr Handle { get; }

        public TaskCompletionSource MessageEntered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource MessageDelivered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string ReceivedText
        {
            get
            {
                lock (_receivedSync)
                {
                    return new string([.. _received]);
                }
            }
        }

        public void Release()
        {
            _release.Set();
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _release.Set();
            if (Handle != IntPtr.Zero)
            {
                _ = PostMessage(
                    Handle,
                    WmClose,
                    IntPtr.Zero,
                    IntPtr.Zero);
            }

            if (!_thread.Join(TimeSpan.FromSeconds(2)))
            {
                throw new TimeoutException(
                    "The threaded native-window fixture did not stop.");
            }

            _release.Dispose();
            GC.KeepAlive(_windowProcedure);
            if (_threadFailure is not null)
            {
                throw new InvalidOperationException(
                    "The threaded native-window fixture failed.",
                    _threadFailure);
            }
        }

        private void ThreadMain()
        {
            try
            {
                _instance = GetModuleHandle(null);
                var windowClass = new WindowClass
                {
                    Size = unchecked(
                        (uint)Marshal.SizeOf<WindowClass>()),
                    Instance = _instance,
                    WindowProcedure = _windowProcedure,
                    ClassName = _className,
                };
                _atom = RegisterClassEx(ref windowClass);
                if (_atom == 0)
                {
                    throw new Win32Exception(
                        Marshal.GetLastWin32Error(),
                        "Could not register a threaded test window.");
                }

                _window = CreateWindowEx(
                    0,
                    _className,
                    string.Empty,
                    0,
                    0,
                    0,
                    0,
                    0,
                    MessageOnlyWindow,
                    IntPtr.Zero,
                    _instance,
                    IntPtr.Zero);
                if (_window == IntPtr.Zero)
                {
                    throw new Win32Exception(
                        Marshal.GetLastWin32Error(),
                        "Could not create a threaded test window.");
                }

                _ready.TrySetResult(_window);
                while (true)
                {
                    var result = GetMessage(
                        out var message,
                        IntPtr.Zero,
                        0,
                        0);
                    if (result == 0)
                    {
                        break;
                    }

                    if (result < 0)
                    {
                        throw new Win32Exception(
                            Marshal.GetLastWin32Error(),
                            "The threaded test message loop failed.");
                    }

                    _ = TranslateMessage(ref message);
                    _ = DispatchMessage(ref message);
                }
            }
            catch (Exception exception)
            {
                _threadFailure = exception;
                _ready.TrySetException(exception);
            }
            finally
            {
                if (_window != IntPtr.Zero)
                {
                    _ = DestroyWindow(_window);
                    _window = IntPtr.Zero;
                }

                if (_atom != 0)
                {
                    _ = UnregisterClass(_className, _instance);
                }
            }
        }

        private IntPtr HandleMessage(
            IntPtr window,
            uint message,
            IntPtr wParam,
            IntPtr lParam)
        {
            if (message == WmChar)
            {
                MessageEntered.TrySetResult();
                if (_blockCharacters)
                {
                    _release.Wait();
                }

                var completed = false;
                lock (_receivedSync)
                {
                    _received.Add(
                        unchecked((char)wParam.ToInt64()));
                    completed =
                        _received.Count >= _expectedCharacterCount;
                }

                if (completed)
                {
                    MessageDelivered.TrySetResult();
                }

                return IntPtr.Zero;
            }

            if (message == WmClose)
            {
                _ = DestroyWindow(window);
                return IntPtr.Zero;
            }

            if (message == WmDestroy)
            {
                _window = IntPtr.Zero;
                PostQuitMessage(0);
                return IntPtr.Zero;
            }

            return DefWindowProc(
                window,
                message,
                wParam,
                lParam);
        }
    }

    internal sealed class RecordingTerminalBackendAdapter(
        TerminalBackendDescriptor descriptor,
        string suggestedExecutableFileName)
        : ITerminalBackendAdapter
    {
        private readonly TerminalBackendDescriptor _descriptor = descriptor;
        private readonly string _suggestedExecutableFileName =
            suggestedExecutableFileName;

        public TerminalBackendDescriptor Descriptor
        {
            get
            {
                DescriptorReadCount++;
                return _descriptor;
            }
        }

        public string SuggestedExecutableFileName
        {
            get
            {
                SuggestedExecutableReadCount++;
                return _suggestedExecutableFileName;
            }
        }

        public int DescriptorReadCount { get; private set; }

        public int SuggestedExecutableReadCount { get; private set; }

        public int PreviewCount { get; private set; }

        public int CreateCount { get; private set; }

        public string? LastExecutablePath { get; private set; }

        public ConnectionProfile? LastProfile { get; private set; }

        public ConnectionProfile? LastPreviewProfile { get; private set; }

        public string PreviewResult { get; init; } = "custom-preview";
        public string? LaunchExecutableOverride { get; init; }

        public string BuildLaunchPreview(ConnectionProfile profile)
        {
            ArgumentNullException.ThrowIfNull(profile);
            PreviewCount++;
            LastPreviewProfile = profile;
            return PreviewResult;
        }

        public ILifecycleTerminalHost CreateOwnedHost(
            string executablePath,
            ConnectionProfile profile)
        {
            CreateCount++;
            LastExecutablePath = executablePath;
            LastProfile = profile;
            return new PuttyHost(LaunchExecutableOverride ?? executablePath, []);
        }

        public ILifecycleTerminalHost AttachExisting(
            Process process,
            IntPtr windowHandle)
        {
            return PuttyHost.AttachExisting(
                process,
                windowHandle,
                _descriptor.WindowClassName);
        }
    }

    private sealed class RecordingWorkspaceStore : IWorkspaceStore
    {
        public string FilePath => "memory://app-adapter-tests";

        public int SaveCount { get; private set; }

        public Task<WorkspaceDocument> LoadAsync(
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new NotSupportedException();
        }

        public Task SaveAsync(
            WorkspaceDocument document,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(document);
            cancellationToken.ThrowIfCancellationRequested();
            SaveCount++;
            return Task.CompletedTask;
        }
    }

    internal sealed class RecordingTerminalHost : ITerminalHost
    {
        private readonly PuttyWindowMessenger? _messenger;

        public RecordingTerminalHost()
        {
        }

        public RecordingTerminalHost(IntPtr windowHandle)
        {
            _messenger = new PuttyWindowMessenger(windowHandle);
        }

        public event Action<ITerminalHost, string>? StatusChanged
        {
            add { }
            remove { }
        }

        public event Action<ITerminalHost>? Attached
        {
            add { }
            remove { }
        }

        public event Action<ITerminalHost>? ProcessExited
        {
            add { }
            remove { }
        }

        public event Action<ITerminalHost, string>? TerminalTitleChanged
        {
            add { }
            remove { }
        }

        public System.Windows.FrameworkElement View { get; } =
            new System.Windows.Controls.Border();

        public bool IsAttached => true;

        public bool IsDetached => false;

        public bool OwnsProcess => true;

        public int? ProcessId => null;

        public TerminalExitKind? LastExitKind => null;

        public int TextDeliveryCount { get; private set; }

        public int KeyDeliveryCount { get; private set; }

        public bool FocusTerminal()
        {
            return true;
        }

        public void SetTerminalVisible(bool visible)
        {
        }

        public void SetTitleTracking(bool enabled)
        {
        }

        public void SendText(string text)
        {
            SendText(text.AsSpan());
        }

        public void SendText(
            ReadOnlySpan<char> text,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            TextDeliveryCount++;
            _messenger?.SendText(text, cancellationToken);
        }

        public void SendKey(
            TerminalAutomationKey key,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            KeyDeliveryCount++;
            _messenger?.SendKey(key, cancellationToken);
        }

        public void ShowSystemMenu(NativeMenuAnchor? anchor = null)
        {
        }

        public void OpenSettings()
        {
        }

        public void Detach()
        {
        }

        public void CloseProcess()
        {
        }

        public void Dispose()
        {
        }
    }

    internal sealed class NoOpLifecycleAdapter : ITerminalLifecycleAdapter
    {
        public ValueTask StartProcessAsync(
            long operationGeneration,
            CancellationToken cancellationToken) =>
            ValueTask.CompletedTask;

        public ValueTask DiscoverWindowAsync(
            long operationGeneration,
            CancellationToken cancellationToken) =>
            ValueTask.CompletedTask;

        public ValueTask HostWindowAsync(
            long operationGeneration,
            TerminalHostOwnership ownership,
            CancellationToken cancellationToken) =>
            ValueTask.CompletedTask;

        public ValueTask DetachWindowAsync(
            long operationGeneration,
            CancellationToken cancellationToken) =>
            ValueTask.CompletedTask;

        public ValueTask CleanupAttemptAsync(
            long operationGeneration,
            TerminalHostOwnership ownership,
            CancellationToken cancellationToken) =>
            ValueTask.CompletedTask;

        public ValueTask CleanupSessionAsync(
            TerminalHostOwnership? ownership,
            CancellationToken cancellationToken) =>
            ValueTask.CompletedTask;
    }

    private delegate IntPtr WindowProcedureCallback(
        IntPtr window,
        uint message,
        IntPtr wParam,
        IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMessage
    {
        public IntPtr Window;
        public uint Message;
        public UIntPtr WParam;
        public IntPtr LParam;
        public uint Time;
        public NativePoint Point;
        public uint Private;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WindowClass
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

    [DllImport(
        "user32.dll",
        EntryPoint = "GetWindowLongW",
        SetLastError = true)]
    private static extern int GetWindowLong32(IntPtr window, int index);

    [DllImport(
        "user32.dll",
        EntryPoint = "GetWindowLongPtrW",
        SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr64(
        IntPtr window,
        int index);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? moduleName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassEx(ref WindowClass windowClass);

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

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr window);

    [DllImport("user32.dll")]
    private static extern uint GetGuiResources(
        IntPtr process,
        uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetMessage(
        out NativeMessage message,
        IntPtr window,
        uint minimumMessage,
        uint maximumMessage);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TranslateMessage(
        ref NativeMessage message);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessage(
        ref NativeMessage message);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(
        IntPtr window,
        uint message,
        IntPtr wParam,
        IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern void PostQuitMessage(int exitCode);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterClass(string className, IntPtr instance);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DefWindowProc(
        IntPtr window,
        uint message,
        IntPtr wParam,
        IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr CreatePopupMenu();

    [DllImport(
        "user32.dll",
        CharSet = CharSet.Unicode,
        SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AppendMenu(
        IntPtr menu,
        uint flags,
        UIntPtr item,
        string text);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyMenu(IntPtr menu);
}
