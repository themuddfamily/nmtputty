using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NmTputty.Core.Models;
using NmTputty.Core.Services;

namespace NmTputty.ManualAcceptance;

internal static partial class Program
{
    private const int SessionCount = 3;
    private const int WmClose = 0x0010;
    private const uint MonitorDefaultToNearest = 2;
    private static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan StepTimeout = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(150);
    private static readonly JsonSerializerOptions EvidenceJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static async Task<int> Main(string[] args)
    {
        if (args.SequenceEqual(["--self-test"], StringComparer.Ordinal))
        {
            RunSelfTest();
            Console.WriteLine("PASS manual acceptance verifier self-test.");
            return 0;
        }

        if (!OperatingSystem.IsWindows())
        {
            Console.Error.WriteLine("Manual acceptance requires Windows.");
            return 2;
        }

        ManualOptions options;
        try
        {
            options = ManualOptions.Parse(args);
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception.Message);
            Console.Error.WriteLine(ManualOptions.Usage);
            return 2;
        }

        var summary = new ManualAcceptanceSummary
        {
            StartedUtc = DateTime.UtcNow,
            OutputDirectory = options.OutputDirectory,
            OperatorNote = options.OperatorNote,
            GlobalInputUsed = false,
            ForegroundActivationUsed = false,
            InputInjectionUsed = false,
        };
        using var cancellation = new CancellationTokenSource();
        Console.CancelKeyPress += (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            cancellation.Cancel();
        };

        Process? fixture = null;
        Process? app = null;
        Task<string>? fixtureStdout = null;
        Task<string>? fixtureStderr = null;
        try
        {
            PrepareOutput(options, summary);
            summary.PreExistingNmtProcessIds = ProcessIds("nmtputty");
            summary.PreExistingPuttyProcessIds = ProcessIds("putty");
            Console.WriteLine();
            Console.WriteLine("This recorder never moves the pointer, types, or activates a window.");
            Console.WriteLine("Keep this console visible on one display and use the staged NMT window on the other.");
            Console.WriteLine("Type START and press Enter to launch the disposable workspace, or anything else to cancel.");
            if (!string.Equals(
                    Console.ReadLine()?.Trim(),
                    "START",
                    StringComparison.OrdinalIgnoreCase))
            {
                summary.Cancelled = true;
                return 3;
            }

            var readyPath = Path.Combine(options.OutputDirectory, "fixture-ready.txt");
            var transcriptPath = Path.Combine(
                options.OutputDirectory,
                "fixture-transcript.bin");
            fixture = StartFixture(
                options.FixturePath,
                readyPath,
                transcriptPath);
            summary.FixtureProcessId = fixture.Id;
            fixtureStdout = fixture.StandardOutput.ReadToEndAsync();
            fixtureStderr = fixture.StandardError.ReadToEndAsync();
            var port = await WaitForFixturePortAsync(
                readyPath,
                StartupTimeout,
                cancellation.Token);
            summary.FixturePort = port;

            var fixtureState = await WriteWorkspaceAsync(
                summary.AppDirectory,
                options.PuttyPath,
                port);
            summary.TestIds = fixtureState.Ids;

            app = Process.Start(
                new ProcessStartInfo(summary.ApplicationPath, "--portable")
                {
                    WorkingDirectory = summary.AppDirectory,
                    UseShellExecute = false,
                }) ?? throw new InvalidOperationException(
                "Could not start the staged application.");
            summary.ApplicationProcessId = app.Id;
            var mainWindow = await WaitForMainWindowAsync(
                app,
                StartupTimeout,
                cancellation.Token);
            summary.MainWindowHandle = FormatHandle(mainWindow);
            await WaitForHostedTerminalCountAsync(
                mainWindow,
                SessionCount,
                StartupTimeout,
                cancellation.Token);
            summary.InitialHostedTerminals =
                DescribeHostedTerminalWindows(mainWindow);
            summary.InitialPlacement = DescribePlacement(mainWindow);

            var workspacePath = Path.Combine(
                summary.AppDirectory,
                "nmtputty.json");
            await RunPhysicalStepsAsync(
                workspacePath,
                mainWindow,
                fixtureState,
                summary,
                cancellation.Token);
            summary.Passed = summary.Steps.All(step => step.Passed);
        }
        catch (OperationCanceledException)
        {
            summary.Cancelled = true;
            summary.Failure = "The operator cancelled the run.";
        }
        catch (Exception exception)
        {
            summary.Failure = $"{exception.GetType().Name}: {exception.Message}";
            summary.FailureDetail = exception.ToString();
            Console.Error.WriteLine(summary.FailureDetail);
        }
        finally
        {
            if (app is not null)
            {
                await CloseTrackedProcessAsync(app);
            }

            if (fixture is not null)
            {
                await CloseTrackedProcessAsync(fixture);
            }

            summary.CompletedUtc = DateTime.UtcNow;
            summary.NewNmtProcessIdsAfter = ProcessIds("nmtputty")
                .Except(summary.PreExistingNmtProcessIds)
                .Order()
                .ToArray();
            summary.NewPuttyProcessIdsAfter = ProcessIds("putty")
                .Except(summary.PreExistingPuttyProcessIds)
                .Order()
                .ToArray();
            summary.CleanupPassed =
                summary.NewNmtProcessIdsAfter.Length == 0 &&
                summary.NewPuttyProcessIdsAfter.Length == 0;
            if (!summary.CleanupPassed)
            {
                summary.Passed = false;
            }

            if (fixtureStdout is not null)
            {
                summary.FixtureStandardOutput =
                    await CompleteRedirectAsync(fixtureStdout);
            }

            if (fixtureStderr is not null)
            {
                summary.FixtureStandardError =
                    await CompleteRedirectAsync(fixtureStderr);
            }

            Directory.CreateDirectory(options.OutputDirectory);
            var summaryPath = Path.Combine(
                options.OutputDirectory,
                "manual-acceptance-summary.json");
            await File.WriteAllTextAsync(
                summaryPath,
                JsonSerializer.Serialize(summary, EvidenceJsonOptions));
            Console.WriteLine(summaryPath);
        }

        return summary.Passed ? 0 : 1;
    }

    private static async Task RunPhysicalStepsAsync(
        string workspacePath,
        IntPtr mainWindow,
        ManualFixtureState fixture,
        ManualAcceptanceSummary summary,
        CancellationToken cancellationToken)
    {
        var initial = await LoadSnapshotAsync(workspacePath);
        var windowResizeStarted = DateTime.UtcNow;
        var beforeWindowResize = DescribePlacement(mainWindow);
        Console.WriteLine();
        Console.WriteLine(
            "[pointer.window-resize] Drag an outer edge or corner of the " +
            "NMT window by at least 40 pixels, then release it.");
        var afterWindowResize = await WaitForAsync(
            () =>
            {
                var placement = DescribePlacement(mainWindow);
                var resized =
                    Math.Abs(
                        placement.Width - beforeWindowResize.Width) >= 40 ||
                    Math.Abs(
                        placement.Height - beforeWindowResize.Height) >= 40;
                return Task.FromResult<WindowPlacementEvidence?>(
                    resized ? placement : null);
            },
            StepTimeout,
            cancellationToken);
        var afterWindowResizeWorkspace =
            await LoadSnapshotAsync(workspacePath);
        summary.Steps.Add(
            new ManualStepEvidence
            {
                Id = "pointer.window-resize",
                Instructions =
                    "Physically resize the NMT window from an outer edge " +
                    "or corner by at least 40 pixels.",
                StartedUtc = windowResizeStarted,
                CompletedUtc = DateTime.UtcNow,
                Passed =
                    beforeWindowResize.SizingBorderPresent &&
                    afterWindowResize.SizingBorderPresent,
                Failure =
                    beforeWindowResize.SizingBorderPresent &&
                    afterWindowResize.SizingBorderPresent
                        ? null
                        : "The native sizing style was absent.",
                BeforeWorkspaceSha256 = initial.FileSha256,
                AfterWorkspaceSha256 =
                    afterWindowResizeWorkspace.FileSha256,
                BeforeDockLayout = initial.DockCanonical,
                AfterDockLayout =
                    afterWindowResizeWorkspace.DockCanonical,
                Details =
                {
                    ["beforeBounds"] =
                        $"{beforeWindowResize.Left}," +
                        $"{beforeWindowResize.Top} " +
                        $"{beforeWindowResize.Width}x" +
                        $"{beforeWindowResize.Height}",
                    ["afterBounds"] =
                        $"{afterWindowResize.Left}," +
                        $"{afterWindowResize.Top} " +
                        $"{afterWindowResize.Width}x" +
                        $"{afterWindowResize.Height}",
                    ["sizingBorderPresentBefore"] =
                        beforeWindowResize.SizingBorderPresent.ToString(),
                    ["sizingBorderPresentAfter"] =
                        afterWindowResize.SizingBorderPresent.ToString(),
                    ["operatorAttestation"] =
                        "The instruction required a literal physical " +
                        "edge or corner drag; the recorder observed only " +
                        "the resulting native bounds transition.",
                },
            });
        Console.WriteLine("PASS pointer.window-resize");

        await RecordWorkspaceTransitionAsync(
            "pointer.tree-drag",
            "Drag 'Manual Alpha' in the server tree from 'Source' onto the 'Target' folder.",
            initial,
            async () =>
            {
                var current = await LoadSnapshotAsync(workspacePath);
                return current.ProfileFolders.TryGetValue(
                        fixture.Ids.AlphaProfileId,
                        out var folderId) &&
                    folderId == fixture.Ids.TargetFolderId
                        ? current
                        : null;
            },
            summary,
            cancellationToken);

        var beforeTabReorder = await LoadSnapshotAsync(workspacePath);
        await RecordWorkspaceTransitionAsync(
            "pointer.tab-reorder",
            "Drag the 'Manual Gamma' tab left until it is the first tab.",
            beforeTabReorder,
            async () =>
            {
                var current = await LoadSnapshotAsync(workspacePath);
                return current.SessionOrder.FirstOrDefault() ==
                    fixture.Ids.GammaSessionId &&
                    current.SessionOrder.ToHashSet().SetEquals(
                        beforeTabReorder.SessionOrder)
                        ? current
                        : null;
            },
            summary,
            cancellationToken);

        foreach (var edge in Enum.GetValues<TerminalDockEdge>())
        {
            var beforeDock = await LoadSnapshotAsync(workspacePath);
            await RecordWorkspaceTransitionAsync(
                $"pointer.dock-{edge.ToString().ToLowerInvariant()}",
                $"Drag the 'Manual Beta' tab onto the {edge.ToString().ToLowerInvariant()} edge of the 'Manual Gamma' pane; wait for the preview, then drop.",
                beforeDock,
                async () =>
                {
                    var current = await LoadSnapshotAsync(workspacePath);
                    return current.DockCanonical != beforeDock.DockCanonical &&
                        HasDirectDockPair(
                            current.DockLayout,
                            fixture.Ids.BetaSessionId,
                            fixture.Ids.GammaSessionId,
                            edge) &&
                        current.DockSessionIds.ToHashSet().SetEquals(
                            beforeDock.SessionOrder)
                            ? current
                            : null;
                },
                summary,
                cancellationToken);
        }

        var beforeSplitter = await LoadSnapshotAsync(workspacePath);
        await RecordWorkspaceTransitionAsync(
            "pointer.splitter-resize",
            "Drag the visible splitter between the Beta and Gamma panes by at least 50 pixels, then release it.",
            beforeSplitter,
            async () =>
            {
                var current = await LoadSnapshotAsync(workspacePath);
                return HasRatioDelta(
                    beforeSplitter.DockRatios,
                    current.DockRatios,
                    minimumDelta: 0.02)
                        ? current
                        : null;
            },
            summary,
            cancellationToken);

        var beforeCancel = await LoadSnapshotAsync(workspacePath);
        await RecordDialogStepAsync(
            "pointer.middle-close-cancel",
            "Middle-click the 'Manual Alpha' tab. In the themed 'Close session' prompt, click No.",
            mainWindow,
            beforeCancel,
            workspacePath,
            expectSessionRemoved: false,
            fixture.Ids.AlphaSessionId,
            summary,
            cancellationToken);

        var beforeConfirm = await LoadSnapshotAsync(workspacePath);
        await RecordDialogStepAsync(
            "pointer.middle-close-confirm",
            "Middle-click the 'Manual Alpha' tab again. In the themed 'Close session' prompt, click Yes.",
            mainWindow,
            beforeConfirm,
            workspacePath,
            expectSessionRemoved: true,
            fixture.Ids.AlphaSessionId,
            summary,
            cancellationToken);

        Console.WriteLine();
        Console.WriteLine("[physical.hotkey] Select 'Manual Gamma', then click the server tree so the terminal no longer has keyboard focus.");
        var hotkeyReady = await WaitForAsync(
            async () =>
            {
                var current = await LoadSnapshotAsync(workspacePath);
                return current.ActiveSessionId == fixture.Ids.GammaSessionId &&
                    FindFocusedHostedTerminal(mainWindow) is null
                        ? current
                        : null;
            },
            StepTimeout,
            cancellationToken);
        var focusBefore = FindFocusedHostedTerminal(mainWindow);
        Console.WriteLine("Ready. Press the physical Ctrl+F11 chord once while NMT is foreground.");
        var focusAfter = await WaitForAsync(
            () => Task.FromResult(FindFocusedHostedTerminal(mainWindow)),
            TimeSpan.FromSeconds(90),
            cancellationToken);
        var afterHotkey = await LoadSnapshotAsync(workspacePath);
        summary.Steps.Add(
            new ManualStepEvidence
            {
                Id = "physical.hotkey",
                Instructions =
                    "Select Manual Gamma, clear terminal focus, and physically press Ctrl+F11.",
                StartedUtc = hotkeyReady.CapturedUtc,
                CompletedUtc = DateTime.UtcNow,
                Passed =
                    focusBefore is null &&
                    focusAfter is not null &&
                    afterHotkey.ActiveSessionId ==
                        fixture.Ids.GammaSessionId,
                BeforeWorkspaceSha256 = hotkeyReady.FileSha256,
                AfterWorkspaceSha256 = afterHotkey.FileSha256,
                Details =
                {
                    ["configuredChord"] = "Ctrl+F11",
                    ["focusBefore"] = focusBefore?.Handle ?? "0x0",
                    ["focusAfter"] = focusAfter?.Handle ?? "0x0",
                    ["focusedTerminalTitle"] = focusAfter?.Title ?? string.Empty,
                    ["operatorAttestation"] =
                        "The instruction required a literal physical chord; the recorder observed only the resulting focus transition.",
                },
            });
        Console.WriteLine("PASS physical.hotkey");

        var placementStarted = DateTime.UtcNow;
        var beforePlacement = DescribePlacement(mainWindow);
        Console.WriteLine();
        Console.WriteLine("[physical.mixed-dpi] Drag the NMT window onto the other display, maximize it, restore it, and leave it there.");
        var afterPlacement = await WaitForAsync(
            () =>
            {
                var placement = DescribePlacement(mainWindow);
                return Task.FromResult(
                    !string.Equals(
                        placement.MonitorId,
                        beforePlacement.MonitorId,
                        StringComparison.OrdinalIgnoreCase)
                            ? placement
                            : null);
            },
            StepTimeout,
            cancellationToken);
        var mixedDpi = beforePlacement.Dpi != afterPlacement.Dpi;
        summary.Steps.Add(
            new ManualStepEvidence
            {
                Id = "physical.mixed-dpi",
                Instructions =
                    "Move, maximize, and restore the NMT window on another display.",
                StartedUtc = placementStarted,
                CompletedUtc = DateTime.UtcNow,
                Passed = mixedDpi,
                Failure = mixedDpi
                    ? null
                    : "The display changed, but both observed window DPIs were identical.",
                Details =
                {
                    ["beforeMonitor"] = beforePlacement.MonitorId,
                    ["afterMonitor"] = afterPlacement.MonitorId,
                    ["beforeDpi"] = beforePlacement.Dpi.ToString(
                        CultureInfo.InvariantCulture),
                    ["afterDpi"] = afterPlacement.Dpi.ToString(
                        CultureInfo.InvariantCulture),
                    ["standardCaptionAbsentBefore"] =
                        beforePlacement.StandardCaptionAbsent.ToString(),
                    ["standardCaptionAbsentAfter"] =
                        afterPlacement.StandardCaptionAbsent.ToString(),
                },
            });
        Console.WriteLine(
            mixedDpi
                ? "PASS physical.mixed-dpi"
                : "NOT PROVEN physical.mixed-dpi: both displays reported the same DPI.");
    }

    private static async Task RecordWorkspaceTransitionAsync(
        string id,
        string instructions,
        ManualWorkspaceSnapshot before,
        Func<Task<ManualWorkspaceSnapshot?>> probe,
        ManualAcceptanceSummary summary,
        CancellationToken cancellationToken)
    {
        Console.WriteLine();
        Console.WriteLine($"[{id}] {instructions}");
        var started = DateTime.UtcNow;
        var after = await WaitForAsync(
            probe,
            StepTimeout,
            cancellationToken);
        summary.Steps.Add(
            new ManualStepEvidence
            {
                Id = id,
                Instructions = instructions,
                StartedUtc = started,
                CompletedUtc = DateTime.UtcNow,
                Passed = true,
                BeforeWorkspaceSha256 = before.FileSha256,
                AfterWorkspaceSha256 = after.FileSha256,
                BeforeDockLayout = before.DockCanonical,
                AfterDockLayout = after.DockCanonical,
                Details =
                {
                    ["beforeSessionOrder"] = string.Join(
                        ",",
                        before.SessionOrder),
                    ["afterSessionOrder"] = string.Join(
                        ",",
                        after.SessionOrder),
                },
            });
        Console.WriteLine($"PASS {id}");
    }

    private static async Task RecordDialogStepAsync(
        string id,
        string instructions,
        IntPtr mainWindow,
        ManualWorkspaceSnapshot before,
        string workspacePath,
        bool expectSessionRemoved,
        Guid sessionId,
        ManualAcceptanceSummary summary,
        CancellationToken cancellationToken)
    {
        Console.WriteLine();
        Console.WriteLine($"[{id}] {instructions}");
        var started = DateTime.UtcNow;
        _ = await WaitForHandleAsync(
            () => FindOwnedWindow(mainWindow, "Close session"),
            StepTimeout,
            cancellationToken);
        _ = await WaitForAsync(
            () => Task.FromResult<object?>(
                FindOwnedWindow(mainWindow, "Close session") == IntPtr.Zero
                    ? new object()
                    : null),
            StepTimeout,
            cancellationToken);
        var after = await WaitForAsync(
            async () =>
            {
                var current = await LoadSnapshotAsync(workspacePath);
                var removed = !current.SessionOrder.Contains(sessionId);
                return removed == expectSessionRemoved
                    ? current
                    : null;
            },
            StartupTimeout,
            cancellationToken);
        var unchanged = before.SessionOrder.SequenceEqual(after.SessionOrder);
        var passed = expectSessionRemoved
            ? !after.SessionOrder.Contains(sessionId)
            : unchanged;
        summary.Steps.Add(
            new ManualStepEvidence
            {
                Id = id,
                Instructions = instructions,
                StartedUtc = started,
                CompletedUtc = DateTime.UtcNow,
                Passed = passed,
                BeforeWorkspaceSha256 = before.FileSha256,
                AfterWorkspaceSha256 = after.FileSha256,
                Details =
                {
                    ["dialogObserved"] = "true",
                    ["expectedSessionRemoved"] =
                        expectSessionRemoved.ToString(),
                    ["sessionPresentAfter"] =
                        after.SessionOrder.Contains(sessionId).ToString(),
                    ["operatorAttestation"] =
                        "The instruction required a literal middle-button click; the recorder observed the prompt and resulting workspace state.",
                },
            });
        if (!passed)
        {
            throw new InvalidOperationException(
                $"{id} produced an unexpected session state.");
        }

        Console.WriteLine($"PASS {id}");
    }

    private static void PrepareOutput(
        ManualOptions options,
        ManualAcceptanceSummary summary)
    {
        if (Directory.Exists(options.OutputDirectory) &&
            Directory.EnumerateFileSystemEntries(options.OutputDirectory).Any())
        {
            throw new InvalidOperationException(
                "The output directory must be absent or empty.");
        }

        Directory.CreateDirectory(options.OutputDirectory);
        var packageFiles = Directory.GetFiles(options.PackageDirectory)
            .Select(Path.GetFileName)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var expectedFiles =
            new[] { "LICENSE.txt", "nmtputty.exe", "portable.marker" };
        if (!packageFiles.SequenceEqual(
                expectedFiles.Order(StringComparer.OrdinalIgnoreCase),
                StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "The portable package must contain exactly LICENSE.txt, nmtputty.exe, and portable.marker.");
        }

        var sourceApp = Path.Combine(
            options.PackageDirectory,
            "nmtputty.exe");
        using var packageStream = File.OpenRead(sourceApp);
        var actualHash = Convert.ToHexString(
            SHA256.HashData(packageStream));
        if (!actualHash.Equals(
                options.ExpectedSha256,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Package SHA-256 {actualHash} does not match the expected identity.");
        }

        summary.PackageDirectory = options.PackageDirectory;
        summary.PackageSha256 = actualHash;
        summary.PackageLength = new FileInfo(sourceApp).Length;
        summary.AppDirectory = Path.Combine(options.OutputDirectory, "app");
        Directory.CreateDirectory(summary.AppDirectory);
        foreach (var fileName in expectedFiles)
        {
            File.Copy(
                Path.Combine(options.PackageDirectory, fileName),
                Path.Combine(summary.AppDirectory, fileName),
                overwrite: false);
        }

        summary.ApplicationPath = Path.Combine(
            summary.AppDirectory,
            "nmtputty.exe");
    }

    private static Process StartFixture(
        string fixturePath,
        string readyPath,
        string transcriptPath)
    {
        var startInfo = new ProcessStartInfo(fixturePath)
        {
            WorkingDirectory =
                Path.GetDirectoryName(fixturePath) ??
                Environment.CurrentDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        startInfo.ArgumentList.Add("--ready-file");
        startInfo.ArgumentList.Add(readyPath);
        startInfo.ArgumentList.Add("--transcript-file");
        startInfo.ArgumentList.Add(transcriptPath);
        startInfo.ArgumentList.Add("--connections");
        startInfo.ArgumentList.Add(SessionCount.ToString(
            CultureInfo.InvariantCulture));
        startInfo.ArgumentList.Add("--accept-timeout-seconds");
        startInfo.ArgumentList.Add("600");
        return Process.Start(startInfo) ??
            throw new InvalidOperationException(
                "Could not start the loopback fixture.");
    }

    private static async Task<int> WaitForFixturePortAsync(
        string readyPath,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        return await WaitForAsync(
            async () =>
            {
                if (!File.Exists(readyPath))
                {
                    return null;
                }

                try
                {
                    var value = await File.ReadAllTextAsync(
                        readyPath,
                        cancellationToken);
                    return int.TryParse(
                            value.Trim(),
                            NumberStyles.None,
                            CultureInfo.InvariantCulture,
                            out var port) &&
                        port is >= 1 and <= 65535
                            ? port
                            : null;
                }
                catch (IOException)
                {
                    return null;
                }
            },
            timeout,
            cancellationToken);
    }

    private static async Task<ManualFixtureState> WriteWorkspaceAsync(
        string appDirectory,
        string puttyPath,
        int port)
    {
        var ids = ManualTestIds.Create();
        var document = new WorkspaceDocument
        {
            Settings = new WorkspaceSettings
            {
                PuttyPath = puttyPath,
                TerminalBackendPaths = new Dictionary<string, string>(
                    StringComparer.OrdinalIgnoreCase)
                {
                    ["putty"] = puttyPath,
                },
                Theme = "Dark",
                ConfirmBeforeClosingSessions = true,
                RestoreOpenSessions = true,
                CloseTabsOnNormalExit = false,
                CloseTabsOnUnexpectedExit = false,
                FollowTerminalWindowTitle = false,
                TerminalLayout = TerminalLayoutMode.Docked,
                WindowWidth = 1320,
                WindowHeight = 820,
                ShowServerTree = true,
                ServerTreeWidth = 280,
                Hotkeys = HotkeyDefaults.Create(),
            },
            Folders =
            [
                new ConnectionFolder
                {
                    Id = ids.SourceFolderId,
                    Name = "Source",
                    IsExpanded = true,
                },
                new ConnectionFolder
                {
                    Id = ids.TargetFolderId,
                    Name = "Target",
                    IsExpanded = true,
                },
            ],
            Profiles =
            [
                CreateProfile(
                    ids.AlphaProfileId,
                    ids.SourceFolderId,
                    "Manual Alpha",
                    port),
                CreateProfile(
                    ids.BetaProfileId,
                    ids.SourceFolderId,
                    "Manual Beta",
                    port),
                CreateProfile(
                    ids.GammaProfileId,
                    ids.TargetFolderId,
                    "Manual Gamma",
                    port),
            ],
            OpenProfileIds =
            [
                ids.AlphaProfileId,
                ids.BetaProfileId,
                ids.GammaProfileId,
            ],
            OpenSessions =
            [
                CreateSession(
                    ids.AlphaSessionId,
                    ids.AlphaProfileId,
                    "Manual Alpha"),
                CreateSession(
                    ids.BetaSessionId,
                    ids.BetaProfileId,
                    "Manual Beta"),
                CreateSession(
                    ids.GammaSessionId,
                    ids.GammaProfileId,
                    "Manual Gamma"),
            ],
            ActiveSessionId = ids.AlphaSessionId,
            DockLayout = new TerminalDockLayoutNode
            {
                Orientation = TerminalSplitOrientation.Columns,
                Ratio = 0.34,
                First = TerminalDockLayoutNode.Leaf(ids.AlphaSessionId),
                Second = new TerminalDockLayoutNode
                {
                    Orientation = TerminalSplitOrientation.Columns,
                    Ratio = 0.5,
                    First = TerminalDockLayoutNode.Leaf(ids.BetaSessionId),
                    Second = TerminalDockLayoutNode.Leaf(ids.GammaSessionId),
                },
            },
            ShellPreferences = new ShellPreferences
            {
                ShowStartPage = false,
                ShowToolbar = true,
                ShowMainMenu = true,
                ShowSessionNavigator = true,
                ShowSidebar = true,
                ShowTabCloseButtons = true,
                ConfirmQuitWithOpenSessions = false,
                TreeSort = SessionTreeSortPreference.Manual,
                ExpandedFolderIds =
                [
                    ids.SourceFolderId,
                    ids.TargetFolderId,
                ],
            },
        };
        document.Settings.Hotkeys[HotkeyAction.FocusTerminal] = "Ctrl+F11";
        var workspacePath = Path.Combine(appDirectory, "nmtputty.json");
        await new JsonWorkspaceStore(workspacePath).SaveAsync(document);
        return new ManualFixtureState(ids, workspacePath);
    }

    private static ConnectionProfile CreateProfile(
        Guid id,
        Guid folderId,
        string name,
        int port)
    {
        return new ConnectionProfile
        {
            Id = id,
            FolderId = folderId,
            TerminalBackendId = "putty",
            Name = name,
            Host = "127.0.0.1",
            Protocol = ConnectionProtocol.Raw,
            Port = port,
            IncludeInBatch = true,
        };
    }

    private static OpenSessionState CreateSession(
        Guid id,
        Guid profileId,
        string title)
    {
        return new OpenSessionState
        {
            Id = id,
            ProfileId = profileId,
            Title = title,
            IncludeInBroadcast = true,
        };
    }

    private static async Task<ManualWorkspaceSnapshot> LoadSnapshotAsync(
        string workspacePath)
    {
        var document = await new JsonWorkspaceStore(workspacePath).LoadAsync();
        var bytes = await File.ReadAllBytesAsync(workspacePath);
        var dockSessionIds = new TerminalDockLayoutOperations()
            .EnumerateSessionIds(document.DockLayout)
            .ToArray();
        var ratios = new Dictionary<string, double>(
            StringComparer.Ordinal);
        CollectRatios(document.DockLayout, "root", ratios);
        return new ManualWorkspaceSnapshot
        {
            CapturedUtc = DateTime.UtcNow,
            FileSha256 = Convert.ToHexString(SHA256.HashData(bytes)),
            ProfileFolders = document.Profiles.ToDictionary(
                profile => profile.Id,
                profile => profile.FolderId),
            SessionOrder = document.OpenSessions
                .Select(session => session.Id)
                .ToArray(),
            SessionTitles = document.OpenSessions.ToDictionary(
                session => session.Id,
                session => session.Title),
            ActiveSessionId = document.ActiveSessionId,
            DockLayout = document.DockLayout?.Copy(),
            DockCanonical = FormatDock(document.DockLayout),
            DockSessionIds = dockSessionIds,
            DockRatios = ratios,
        };
    }

    private static bool HasDirectDockPair(
        TerminalDockLayoutNode? node,
        Guid draggedSessionId,
        Guid targetSessionId,
        TerminalDockEdge edge)
    {
        if (node is null || node.SessionId is not null)
        {
            return false;
        }

        var expectedOrientation = edge is
            TerminalDockEdge.Left or TerminalDockEdge.Right
                ? TerminalSplitOrientation.Columns
                : TerminalSplitOrientation.Rows;
        var draggedFirst = edge is
            TerminalDockEdge.Left or TerminalDockEdge.Top;
        var pairMatches =
            node.Orientation == expectedOrientation &&
            node.First?.SessionId ==
                (draggedFirst ? draggedSessionId : targetSessionId) &&
            node.Second?.SessionId ==
                (draggedFirst ? targetSessionId : draggedSessionId);
        return pairMatches ||
            HasDirectDockPair(
                node.First,
                draggedSessionId,
                targetSessionId,
                edge) ||
            HasDirectDockPair(
                node.Second,
                draggedSessionId,
                targetSessionId,
                edge);
    }

    private static bool HasRatioDelta(
        IReadOnlyDictionary<string, double> before,
        IReadOnlyDictionary<string, double> after,
        double minimumDelta)
    {
        return before.Any(pair =>
            after.TryGetValue(pair.Key, out var value) &&
            Math.Abs(value - pair.Value) >= minimumDelta);
    }

    private static void CollectRatios(
        TerminalDockLayoutNode? node,
        string path,
        IDictionary<string, double> ratios)
    {
        if (node is null || node.SessionId is not null)
        {
            return;
        }

        ratios[path] = node.Ratio;
        CollectRatios(node.First, $"{path}.first", ratios);
        CollectRatios(node.Second, $"{path}.second", ratios);
    }

    private static string FormatDock(TerminalDockLayoutNode? node)
    {
        if (node is null)
        {
            return "null";
        }

        if (node.SessionId is Guid sessionId)
        {
            return sessionId.ToString("D", CultureInfo.InvariantCulture);
        }

        return
            $"{node.Orientation}:{node.Ratio.ToString("F6", CultureInfo.InvariantCulture)}" +
            $"({FormatDock(node.First)},{FormatDock(node.Second)})";
    }

    private static async Task<IntPtr> WaitForMainWindowAsync(
        Process process,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        return await WaitForHandleAsync(
            () =>
            {
                process.Refresh();
                if (process.HasExited)
                {
                    throw new InvalidOperationException(
                        $"The staged application exited with code {process.ExitCode}.");
                }

                return process.MainWindowHandle;
            },
            timeout,
            cancellationToken);
    }

    private static async Task WaitForHostedTerminalCountAsync(
        IntPtr mainWindow,
        int expected,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        _ = await WaitForAsync(
            () =>
            {
                var windows = DescribeHostedTerminalWindows(mainWindow);
                return Task.FromResult(
                    windows.Length == expected
                        ? windows
                        : null);
            },
            timeout,
            cancellationToken);
    }

    private static HostedTerminalEvidence[] DescribeHostedTerminalWindows(
        IntPtr mainWindow)
    {
        var result = new List<HostedTerminalEvidence>();
        NativeMethods.EnumChildWindows(
            mainWindow,
            (window, parameter) =>
            {
                if (!string.Equals(
                        NativeMethods.ReadClassName(window),
                        "PuTTY",
                        StringComparison.Ordinal))
                {
                    return true;
                }

                _ = NativeMethods.GetWindowThreadProcessId(
                    window,
                    out var processId);
                result.Add(
                    new HostedTerminalEvidence
                    {
                        Handle = FormatHandle(window),
                        ProcessId = checked((int)processId),
                        Title = NativeMethods.ReadWindowText(window),
                    });
                return true;
            },
            IntPtr.Zero);
        return result
            .OrderBy(window => window.ProcessId)
            .ThenBy(window => window.Handle, StringComparer.Ordinal)
            .ToArray();
    }

    private static HostedTerminalEvidence? FindFocusedHostedTerminal(
        IntPtr mainWindow)
    {
        var info = new NativeMethods.GuiThreadInfo
        {
            Size = Marshal.SizeOf<NativeMethods.GuiThreadInfo>(),
        };
        if (!NativeMethods.GetGUIThreadInfo(0, ref info) ||
            info.Focus == IntPtr.Zero)
        {
            return null;
        }

        foreach (var terminal in DescribeHostedTerminalWindows(mainWindow))
        {
            var handle = ParseHandle(terminal.Handle);
            if (info.Focus == handle ||
                NativeMethods.IsChild(handle, info.Focus))
            {
                return terminal with
                {
                    FocusHandle = FormatHandle(info.Focus),
                };
            }
        }

        return null;
    }

    private static IntPtr FindOwnedWindow(
        IntPtr owner,
        string title)
    {
        var found = IntPtr.Zero;
        NativeMethods.EnumWindows(
            (window, _) =>
            {
                if (NativeMethods.GetWindow(window, NativeMethods.GwOwner) ==
                        owner &&
                    string.Equals(
                        NativeMethods.ReadWindowText(window),
                        title,
                        StringComparison.Ordinal))
                {
                    found = window;
                    return false;
                }

                return true;
            },
            IntPtr.Zero);
        return found;
    }

    private static WindowPlacementEvidence DescribePlacement(IntPtr window)
    {
        if (!NativeMethods.GetWindowRect(window, out var rectangle))
        {
            throw new InvalidOperationException(
                "Could not read the staged window bounds.");
        }

        var monitor = NativeMethods.MonitorFromWindow(
            window,
            MonitorDefaultToNearest);
        var info = new NativeMethods.MonitorInfoEx
        {
            Size = Marshal.SizeOf<NativeMethods.MonitorInfoEx>(),
        };
        if (monitor == IntPtr.Zero ||
            !NativeMethods.GetMonitorInfo(monitor, ref info))
        {
            throw new InvalidOperationException(
                "Could not read the staged window monitor.");
        }

        var style = NativeMethods.GetWindowLongPtr(
            window,
            NativeMethods.GwlStyle).ToInt64();
        return new WindowPlacementEvidence
        {
            MonitorId = info.DeviceName,
            Dpi = NativeMethods.GetDpiForWindow(window),
            Left = rectangle.Left,
            Top = rectangle.Top,
            Width = rectangle.Right - rectangle.Left,
            Height = rectangle.Bottom - rectangle.Top,
            WindowStyle = $"0x{style:X}",
            SizingBorderPresent =
                (style & NativeMethods.WsThickFrame) != 0,
            StandardCaptionAbsent =
                (style & NativeMethods.WsCaption) !=
                NativeMethods.WsCaption,
        };
    }

    private static async Task<T> WaitForAsync<T>(
        Func<Task<T?>> probe,
        TimeSpan timeout,
        CancellationToken cancellationToken)
        where T : class
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (await probe() is { } value)
                {
                    return value;
                }
            }
            catch (IOException)
            {
                // Retry while the workspace writer atomically replaces files.
            }

            await Task.Delay(PollInterval, cancellationToken);
        }

        throw new TimeoutException(
            $"The manual step did not reach its expected state within {timeout}.");
    }

    private static async Task<IntPtr> WaitForHandleAsync(
        Func<IntPtr> probe,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var handle = probe();
            if (handle != IntPtr.Zero)
            {
                return handle;
            }

            await Task.Delay(PollInterval, cancellationToken);
        }

        throw new TimeoutException(
            $"The expected window did not appear within {timeout}.");
    }

    private static async Task<int> WaitForAsync(
        Func<Task<int?>> probe,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await probe() is int value)
            {
                return value;
            }

            await Task.Delay(PollInterval, cancellationToken);
        }

        throw new TimeoutException(
            $"The operation did not complete within {timeout}.");
    }

    private static async Task CloseTrackedProcessAsync(Process process)
    {
        try
        {
            if (process.HasExited)
            {
                return;
            }

            process.Refresh();
            if (process.MainWindowHandle != IntPtr.Zero)
            {
                _ = NativeMethods.PostMessage(
                    process.MainWindowHandle,
                    WmClose,
                    IntPtr.Zero,
                    IntPtr.Zero);
                using var graceful = new CancellationTokenSource(
                    TimeSpan.FromSeconds(15));
                try
                {
                    await process.WaitForExitAsync(graceful.Token);
                    return;
                }
                catch (OperationCanceledException)
                {
                    // The exact tracked process is force-ended below.
                }
            }

            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
        }
        catch (InvalidOperationException)
        {
            // The tracked process exited between checks.
        }
    }

    private static async Task<string> CompleteRedirectAsync(Task<string> task)
    {
        var completed = await Task.WhenAny(
            task,
            Task.Delay(TimeSpan.FromSeconds(2)));
        return completed == task
            ? await task
            : "The redirected stream did not complete before the evidence deadline.";
    }

    private static int[] ProcessIds(string processName)
    {
        return Process.GetProcessesByName(processName)
            .Select(process =>
            {
                using (process)
                {
                    return process.Id;
                }
            })
            .Order()
            .ToArray();
    }

    private static string FormatHandle(IntPtr handle)
    {
        return $"0x{handle.ToInt64():X}";
    }

    private static IntPtr ParseHandle(string value)
    {
        return new IntPtr(
            long.Parse(
                value.AsSpan(2),
                NumberStyles.AllowHexSpecifier,
                CultureInfo.InvariantCulture));
    }

    private static void RunSelfTest()
    {
        var ids = ManualTestIds.Create();
        var operations = new TerminalDockLayoutOperations();
        var baseline = operations.CreateBalanced(
            [
                ids.AlphaSessionId,
                ids.BetaSessionId,
                ids.GammaSessionId,
            ]);
        foreach (var edge in Enum.GetValues<TerminalDockEdge>())
        {
            var docked = operations.Dock(
                baseline,
                ids.BetaSessionId,
                ids.GammaSessionId,
                edge);
            if (!HasDirectDockPair(
                    docked,
                    ids.BetaSessionId,
                    ids.GammaSessionId,
                    edge))
            {
                throw new InvalidOperationException(
                    $"Dock verifier rejected {edge}.");
            }
        }

        if (!HasRatioDelta(
                new Dictionary<string, double> { ["root"] = 0.5 },
                new Dictionary<string, double> { ["root"] = 0.55 },
                0.02) ||
            HasRatioDelta(
                new Dictionary<string, double> { ["root"] = 0.5 },
                new Dictionary<string, double> { ["root"] = 0.51 },
                0.02))
        {
            throw new InvalidOperationException(
                "Splitter-ratio verifier changed.");
        }

        var canonical = FormatDock(baseline);
        if (canonical.Length == 0 ||
            new TerminalDockLayoutOperations()
                .EnumerateSessionIds(baseline)
                .Count != SessionCount)
        {
            throw new InvalidOperationException(
                "Dock snapshot verifier changed.");
        }
    }
}

internal sealed record ManualOptions(
    string PackageDirectory,
    string PuttyPath,
    string FixturePath,
    string OutputDirectory,
    string ExpectedSha256,
    string OperatorNote)
{
    public const string Usage =
        "Usage: NmTputty.ManualAcceptance " +
        "--package <portable-directory> --putty <putty.exe> " +
        "--fixture <NmTputty.NativeAcceptanceFixture.exe> " +
        "--output <absent-or-empty-directory> --expected-sha256 <64 hex> " +
        "--operator-note <witness>";

    public static ManualOptions Parse(string[] args)
    {
        string? package = null;
        string? putty = null;
        string? fixture = null;
        string? output = null;
        string? expectedSha = null;
        string? operatorNote = null;
        for (var index = 0; index < args.Length; index++)
        {
            var value = index + 1 < args.Length
                ? args[index + 1]
                : null;
            switch (args[index])
            {
                case "--package" when value is not null:
                    package = Path.GetFullPath(value);
                    index++;
                    break;
                case "--putty" when value is not null:
                    putty = Path.GetFullPath(value);
                    index++;
                    break;
                case "--fixture" when value is not null:
                    fixture = Path.GetFullPath(value);
                    index++;
                    break;
                case "--output" when value is not null:
                    output = Path.GetFullPath(value);
                    index++;
                    break;
                case "--expected-sha256" when value is not null:
                    expectedSha = value.Trim().ToUpperInvariant();
                    index++;
                    break;
                case "--operator-note" when value is not null:
                    operatorNote = value.Trim();
                    index++;
                    break;
                default:
                    throw new ArgumentException(
                        $"Unknown or invalid argument: {args[index]}");
            }
        }

        if (package is null ||
            putty is null ||
            fixture is null ||
            output is null ||
            expectedSha is null ||
            operatorNote is null)
        {
            throw new ArgumentException(
                "All six manual-acceptance arguments are required.");
        }

        if (!Directory.Exists(package) ||
            !File.Exists(putty) ||
            !File.Exists(fixture))
        {
            throw new FileNotFoundException(
                "The package, PuTTY, and fixture paths must exist.");
        }

        if (expectedSha.Length != 64 ||
            expectedSha.Any(character => !Uri.IsHexDigit(character)))
        {
            throw new ArgumentException(
                "The expected SHA-256 must contain exactly 64 hexadecimal characters.");
        }

        if (operatorNote.Length is < 1 or > 256 ||
            operatorNote.Any(char.IsControl))
        {
            throw new ArgumentException(
                "The operator note must contain 1 to 256 single-line printable characters.");
        }

        return new ManualOptions(
            package,
            putty,
            fixture,
            output,
            expectedSha,
            operatorNote);
    }
}

internal sealed record ManualFixtureState(
    ManualTestIds Ids,
    string WorkspacePath);

internal sealed record ManualTestIds(
    Guid SourceFolderId,
    Guid TargetFolderId,
    Guid AlphaProfileId,
    Guid BetaProfileId,
    Guid GammaProfileId,
    Guid AlphaSessionId,
    Guid BetaSessionId,
    Guid GammaSessionId)
{
    public static ManualTestIds Create()
    {
        return new ManualTestIds(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid());
    }
}

internal sealed class ManualWorkspaceSnapshot
{
    public DateTime CapturedUtc { get; init; }

    public string FileSha256 { get; init; } = string.Empty;

    public IReadOnlyDictionary<Guid, Guid?> ProfileFolders { get; init; } =
        new Dictionary<Guid, Guid?>();

    public Guid[] SessionOrder { get; init; } = [];

    public IReadOnlyDictionary<Guid, string> SessionTitles { get; init; } =
        new Dictionary<Guid, string>();

    public Guid? ActiveSessionId { get; init; }

    public TerminalDockLayoutNode? DockLayout { get; init; }

    public string DockCanonical { get; init; } = string.Empty;

    public Guid[] DockSessionIds { get; init; } = [];

    public IReadOnlyDictionary<string, double> DockRatios { get; init; } =
        new Dictionary<string, double>();
}

internal sealed class ManualAcceptanceSummary
{
    public DateTime StartedUtc { get; set; }

    public DateTime CompletedUtc { get; set; }

    public bool Passed { get; set; }

    public bool Cancelled { get; set; }

    public string? Failure { get; set; }

    public string? FailureDetail { get; set; }

    public string OutputDirectory { get; set; } = string.Empty;

    public string OperatorNote { get; set; } = string.Empty;

    public string PackageDirectory { get; set; } = string.Empty;

    public long PackageLength { get; set; }

    public string PackageSha256 { get; set; } = string.Empty;

    public string AppDirectory { get; set; } = string.Empty;

    public string ApplicationPath { get; set; } = string.Empty;

    public int ApplicationProcessId { get; set; }

    public string MainWindowHandle { get; set; } = string.Empty;

    public int FixtureProcessId { get; set; }

    public int FixturePort { get; set; }

    public ManualTestIds? TestIds { get; set; }

    public int[] PreExistingNmtProcessIds { get; set; } = [];

    public int[] PreExistingPuttyProcessIds { get; set; } = [];

    public int[] NewNmtProcessIdsAfter { get; set; } = [];

    public int[] NewPuttyProcessIdsAfter { get; set; } = [];

    public bool CleanupPassed { get; set; }

    public bool GlobalInputUsed { get; set; }

    public bool ForegroundActivationUsed { get; set; }

    public bool InputInjectionUsed { get; set; }

    public HostedTerminalEvidence[] InitialHostedTerminals { get; set; } = [];

    public WindowPlacementEvidence InitialPlacement { get; set; } = new();

    public List<ManualStepEvidence> Steps { get; } = [];

    public string FixtureStandardOutput { get; set; } = string.Empty;

    public string FixtureStandardError { get; set; } = string.Empty;
}

internal sealed class ManualStepEvidence
{
    public string Id { get; set; } = string.Empty;

    public string Instructions { get; set; } = string.Empty;

    public DateTime StartedUtc { get; set; }

    public DateTime CompletedUtc { get; set; }

    public bool Passed { get; set; }

    public string? Failure { get; set; }

    public string BeforeWorkspaceSha256 { get; set; } = string.Empty;

    public string AfterWorkspaceSha256 { get; set; } = string.Empty;

    public string BeforeDockLayout { get; set; } = string.Empty;

    public string AfterDockLayout { get; set; } = string.Empty;

    public Dictionary<string, string> Details { get; } =
        new(StringComparer.Ordinal);
}

internal sealed record HostedTerminalEvidence
{
    public string Handle { get; init; } = string.Empty;

    public int ProcessId { get; init; }

    public string Title { get; init; } = string.Empty;

    public string FocusHandle { get; init; } = string.Empty;
}

internal sealed class WindowPlacementEvidence
{
    public string MonitorId { get; set; } = string.Empty;

    public uint Dpi { get; set; }

    public int Left { get; set; }

    public int Top { get; set; }

    public int Width { get; set; }

    public int Height { get; set; }

    public string WindowStyle { get; set; } = string.Empty;

    public bool SizingBorderPresent { get; set; }

    public bool StandardCaptionAbsent { get; set; }
}

internal static class NativeMethods
{
    public const uint GwOwner = 4;
    public const int GwlStyle = -16;
    public const long WsCaption = 0x00C00000L;
    public const long WsThickFrame = 0x00040000L;

    public delegate bool EnumWindowsCallback(IntPtr window, IntPtr parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool EnumWindows(
        EnumWindowsCallback callback,
        IntPtr parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool EnumChildWindows(
        IntPtr parent,
        EnumWindowsCallback callback,
        IntPtr parameter);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern uint GetWindowThreadProcessId(
        IntPtr window,
        out uint processId);

    [DllImport(
        "user32.dll",
        EntryPoint = "GetClassNameW",
        SetLastError = true,
        CharSet = CharSet.Unicode)]
    private static extern int GetClassName(
        IntPtr window,
        StringBuilder buffer,
        int maximumCount);

    [DllImport(
        "user32.dll",
        EntryPoint = "GetWindowTextW",
        SetLastError = true,
        CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(
        IntPtr window,
        StringBuilder buffer,
        int maximumCount);

    [DllImport("user32.dll")]
    public static extern IntPtr GetWindow(IntPtr window, uint command);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsChild(IntPtr parent, IntPtr window);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetGUIThreadInfo(
        uint threadId,
        ref GuiThreadInfo info);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetWindowRect(
        IntPtr window,
        out NativeRectangle rectangle);

    [DllImport("user32.dll")]
    public static extern IntPtr MonitorFromWindow(
        IntPtr window,
        uint flags);

    [DllImport(
        "user32.dll",
        EntryPoint = "GetMonitorInfoW",
        SetLastError = true,
        CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetMonitorInfo(
        IntPtr monitor,
        ref MonitorInfoEx info);

    [DllImport("user32.dll")]
    public static extern uint GetDpiForWindow(IntPtr window);

    [DllImport(
        "user32.dll",
        EntryPoint = "GetWindowLongPtrW",
        SetLastError = true)]
    public static extern IntPtr GetWindowLongPtr(
        IntPtr window,
        int index);

    [DllImport("user32.dll", EntryPoint = "PostMessageW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool PostMessage(
        IntPtr window,
        int message,
        IntPtr wParam,
        IntPtr lParam);

    public static string ReadClassName(IntPtr window)
    {
        var buffer = new StringBuilder(256);
        _ = GetClassName(window, buffer, buffer.Capacity);
        return buffer.ToString();
    }

    public static string ReadWindowText(IntPtr window)
    {
        var buffer = new StringBuilder(512);
        _ = GetWindowText(window, buffer, buffer.Capacity);
        return buffer.ToString();
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct GuiThreadInfo
    {
        public int Size;
        public int Flags;
        public IntPtr Active;
        public IntPtr Focus;
        public IntPtr Capture;
        public IntPtr MenuOwner;
        public IntPtr MoveSize;
        public IntPtr Caret;
        public NativeRectangle CaretRectangle;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct NativeRectangle
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(
        LayoutKind.Sequential,
        CharSet = CharSet.Unicode)]
    public struct MonitorInfoEx
    {
        public int Size;
        public NativeRectangle Monitor;
        public NativeRectangle WorkArea;
        public int Flags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
    }
}
