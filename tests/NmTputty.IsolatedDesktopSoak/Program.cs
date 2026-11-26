using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Automation;
using NmTputty.Core.Models;
using NmTputty.Core.Services;

namespace NmTputty.IsolatedDesktopSoak;

internal static partial class Program
{
    private const int SessionCount = 3;
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan LaunchTimeout = TimeSpan.FromSeconds(30);
    private static readonly JsonSerializerOptions EvidenceJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static async Task<int> Main(string[] args)
    {
        if (!OperatingSystem.IsWindows())
        {
            Console.Error.WriteLine("The isolated desktop soak requires Windows.");
            return 2;
        }

        SoakOptions options;
        try
        {
            options = SoakOptions.Parse(args);
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception.Message);
            Console.Error.WriteLine(SoakOptions.Usage);
            return 2;
        }

        Directory.CreateDirectory(options.OutputDirectory);
        var summary = new SoakSummary
        {
            AcceptanceCase = string.Join(
                "/",
                new[]
                {
                    options.SplitterTransform ||
                    options.MultiMonitorPlacement
                        ? "D02"
                        : null,
                    options.SplitterTransform ? "D05" : null,
                    options.MultiMonitorPlacement ? "D09" : null,
                    options.SplitterTransform ? "E08" : null,
                    options.LayoutCycles > 0 ||
                    options.ReconnectCycles > 0
                        ? "H06"
                        : null,
                    options.TreeMove ? "B03" : null,
                    options.ThemeRestart ? "G06/G09" : null,
                    options.TabClose ? "G06" : null,
                    options.TabTones ? "G09" : null,
                    options.PuttyConfiguration ? "A05" : null,
                    options.TerminalSettings ? "A05" : null,
                    options.ResetLayout ? "D08" : null,
                    options.HotkeyFocus ? "E07/E08" : null,
                    options.ProfileCrud ? "B01" : null,
                    options.CommandPalette ? "G16" : null,
                    options.ToolbarActions ? "G17" : null,
                    options.ConnectionSources ? "G18" : null,
                    options.QuickConnect ? "B08" : null,
                    options.TabRename ? "E02" : null,
                    options.SessionRestore ? "D05/E06/F16" : null,
                    options.AutomationDelivery
                        ? options.DirectiveDeliveryOnly
                            ? "G20"
                            : "F01/F02/F03/F12"
                        : null,
                    options.OwnershipQuit ? "C07/C08/E03/H07" : null,
                    options.RetryExhaustion ? "C03/C05" : null,
                }.Where(value => value is not null)),
            Feature = string.Join(
                "; ",
                new[]
                {
                    options.LayoutCycles > 0 ||
                    options.ReconnectCycles > 0
                        ? "Isolated-desktop PuTTY reconnect, HwndHost, and dock soak"
                        : null,
                    options.SplitterTransform
                        ? "UI Automation Transform splitter resize, reversal, " +
                          "and restart persistence"
                        : null,
                    options.MultiMonitorPlacement
                        ? "native custom-frame placement across attached monitors"
                        : null,
                    options.TreeMove
                        ? "accessible cycle-safe server-tree reparent and restart persistence"
                        : null,
                    options.ThemeRestart
                        ? "checked theme selection, themed window capture, and restart persistence"
                        : null,
                    options.TabClose
                        ? "close-button visibility restart and persistent close-warning opt-out"
                        : null,
                    options.TabTones
                        ? "accessible active/inactive tab states across every theme"
                        : null,
                    options.PuttyConfiguration
                        ? "standalone PuTTY configuration launch and invalid-path repair"
                        : null,
                    options.TerminalSettings
                        ? "direct native terminal settings discovery and isolated UI Automation"
                        : null,
                    options.ResetLayout
                        ? "odd/even balanced dock reset, identity retention, and restart"
                        : null,
                    options.HotkeyFocus
                        ? "editable foreground-scoped hotkeys and cross-process terminal focus"
                        : null,
                    options.ProfileCrud
                        ? "accessible saved-profile create, edit, restart, and delete persistence"
                        : null,
                    options.CommandPalette
                        ? "bounded accessible command search and shared shell-action routing"
                        : null,
                    options.ToolbarActions
                        ? "bounded ordered toolbar commands, unavailable-ID preservation, shared routing, and restart persistence"
                        : null,
                    options.ConnectionSources
                        ? "bounded connection-source catalog and accessible built-in source composition"
                        : null,
                    options.QuickConnect
                        ? "accessible ephemeral Quick Connect and empty-workspace restart"
                        : null,
                    options.TabRename
                        ? "accessible independent tab rename and restart persistence"
                        : null,
                    options.SessionRestore
                        ? "stable session identity, title order, active selection, broadcast choice, and dock-layout restart"
                        : null,
                    options.AutomationDelivery
                        ? options.DirectiveDeliveryOnly
                            ? "selected and broadcast terminal directive delivery"
                            : "selected and broadcast terminal text plus the complete direct special-key matrix"
                        : null,
                    options.OwnershipQuit
                        ? "ownership-aware attach, detach, close, quit confirmation, and restart"
                        : null,
                    options.RetryExhaustion
                        ? "bounded automatic reconnect exhaustion, visible retryable failure, and explicit recovery"
                        : null,
                }.Where(value => value is not null)),
            StartedUtc = DateTime.UtcNow,
            DesktopName = $"NmtSoak-{Guid.NewGuid():N}",
            LayoutCycles = options.LayoutCycles,
            ReconnectCycles = options.ReconnectCycles,
            RatioRestarts = options.RatioRestarts,
            SplitterTransform = options.SplitterTransform,
            MultiMonitorPlacement = options.MultiMonitorPlacement,
            TreeMove = options.TreeMove,
            ThemeRestart = options.ThemeRestart,
            TabClose = options.TabClose,
            TabTones = options.TabTones,
            PuttyConfiguration = options.PuttyConfiguration,
            TerminalSettings = options.TerminalSettings,
            ResetLayout = options.ResetLayout,
            HotkeyFocus = options.HotkeyFocus,
            ProfileCrud = options.ProfileCrud,
            CommandPalette = options.CommandPalette,
            ToolbarActions = options.ToolbarActions,
            ConnectionSources = options.ConnectionSources,
            QuickConnect = options.QuickConnect,
            TabRename = options.TabRename,
            SessionRestore = options.SessionRestore,
            AutomationDelivery = options.AutomationDelivery,
            DirectiveDeliveryOnly = options.DirectiveDeliveryOnly,
            OwnershipQuit = options.OwnershipQuit,
            RetryExhaustion = options.RetryExhaustion,
            GlobalInputUsed = false,
            ForegroundActivationUsed = false,
            DesktopSwitchUsed = false,
            ControllerMetricsAreInformational = true,
            Environment = new EnvironmentEvidence
            {
                OperatingSystem = RuntimeInformation.OSDescription,
                OperatingSystemArchitecture =
                    RuntimeInformation.OSArchitecture.ToString(),
                ProcessArchitecture =
                    RuntimeInformation.ProcessArchitecture.ToString(),
                Framework = RuntimeInformation.FrameworkDescription,
            },
        };

        try
        {
            await RunAsync(options, summary);
            summary.Passed = true;
            Console.WriteLine(
                $"PASS {summary.LayoutRuns.Count} isolated layout runs and " +
                $"{summary.CompletedReconnectCycles} reconnect cycles.");
        }
        catch (Exception exception)
        {
            summary.Passed = false;
            summary.Failure = $"{exception.GetType().Name}: {exception.Message}";
            summary.FailureDetail = exception.ToString();
            Console.Error.WriteLine($"FAIL {summary.FailureDetail}");
        }
        finally
        {
            summary.CompletedUtc = DateTime.UtcNow;
            var summaryPath = Path.Combine(
                options.OutputDirectory,
                "acceptance-summary.json");
            await File.WriteAllTextAsync(
                summaryPath,
                JsonSerializer.Serialize(summary, EvidenceJsonOptions));
            Console.WriteLine(summaryPath);
        }

        return summary.Passed ? 0 : 1;
    }

    private static async Task RunAsync(SoakOptions options, SoakSummary summary)
    {
        EnsureEmptyOutputDirectory(options.OutputDirectory);
        ValidateInputFile(options.PuttyPath, "PuTTY");
        ValidateInputFile(options.FixturePath, "native acceptance fixture");
        if (options.RetryExhaustion)
        {
            ValidateInputFile(
                options.FailureFixturePath!,
                "native host failure fixture");
        }

        var packageFiles = Directory.GetFiles(options.PackageDirectory)
            .Select(Path.GetFileName)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var expectedFiles = new[]
        {
            "LICENSE.txt",
            "nmtputty.exe",
            "portable.marker",
        };
        if (!packageFiles.SequenceEqual(
                expectedFiles,
                StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "The portable package must contain exactly LICENSE.txt, " +
                "nmtputty.exe, and portable.marker.");
        }

        summary.PreExistingPuttyProcessIds = ProcessIds("putty");
        summary.PreExistingNmtProcessIds = ProcessIds("nmtputty");
        var harnessDesktop = NativeMethods.GetThreadDesktop(
            NativeMethods.GetCurrentThreadId());
        summary.HarnessMetricsBefore = CaptureCurrentProcessMetrics();

        var appDirectory = Path.Combine(options.OutputDirectory, "app");
        Directory.CreateDirectory(appDirectory);
        foreach (var fileName in expectedFiles)
        {
            File.Copy(
                Path.Combine(options.PackageDirectory, fileName),
                Path.Combine(appDirectory, fileName),
                overwrite: false);
        }

        var appPath = Path.Combine(appDirectory, "nmtputty.exe");
        summary.Package = new PackageEvidence
        {
            Version = Directory.GetParent(options.PackageDirectory)?.Name
                ?? string.Empty,
            ExecutableLength = new FileInfo(appPath).Length,
            ExecutableSha256 = await ComputeSha256Async(appPath),
            Inventory = expectedFiles,
        };
        var puttyVersion = FileVersionInfo.GetVersionInfo(options.PuttyPath);
        summary.Putty = new PuttyEvidence
        {
            ExecutableLength = new FileInfo(options.PuttyPath).Length,
            ExecutableSha256 = await ComputeSha256Async(options.PuttyPath),
            FileVersion = puttyVersion.FileVersion ?? string.Empty,
            ProductVersion = puttyVersion.ProductVersion ?? string.Empty,
        };

        var fixtureReadyPath = Path.Combine(
            options.OutputDirectory,
            "fixture-ready.txt");
        var fixtureTranscriptPath = Path.Combine(
            options.OutputDirectory,
            "fixture-transcript.bin");
        var totalConnections =
            (options.LayoutCycles * SessionCount) +
            options.ReconnectCycles +
            (options.SplitterTransform ? 2 * SessionCount : 0) +
            (options.TabClose ? 5 : 0) +
            (options.TabTones ? 2 : 0) +
            (options.TerminalSettings ? 2 : 0) +
            (options.ResetLayout ? 14 : 0) +
            (options.HotkeyFocus ? 4 : 0) +
            (options.QuickConnect ? 2 : 0) +
            (options.TabRename ? 4 : 0) +
            (options.SessionRestore ? 6 : 0) +
            (options.AutomationDelivery ? 4 : 0) +
            (options.OwnershipQuit ? 4 : 0);
        Process? fixture = null;
        Task<string>? fixtureOutputTask = null;
        Task<string>? fixtureErrorTask = null;
        ProcessIdentity? fixtureIdentity = null;
        var appIdentities = new Dictionary<int, ProcessIdentity>();
        var puttyIdentities = new Dictionary<int, ProcessIdentity>();
        var desktop = IntPtr.Zero;

        try
        {
            var port = 0;
            if (totalConnections > 0)
            {
                fixture = StartFixture(
                    options,
                    fixtureReadyPath,
                    fixtureTranscriptPath,
                    totalConnections);
                fixtureIdentity = ProcessIdentity.Capture(fixture);
                fixtureOutputTask = fixture.StandardOutput.ReadToEndAsync();
                fixtureErrorTask = fixture.StandardError.ReadToEndAsync();
                port = await WaitForFixturePortAsync(
                    fixture,
                    fixtureReadyPath,
                    LaunchTimeout);
                summary.Fixture = new FixtureEvidence
                {
                    ProcessId = fixture.Id,
                    Port = port,
                    ExpectedConnections = totalConnections,
                };
            }
            else
            {
                summary.Fixture = new FixtureEvidence
                {
                    ExpectedConnections = 0,
                    ExitCode = 0,
                };
            }

            desktop = NativeMethods.CreateDesktop(
                summary.DesktopName,
                IntPtr.Zero,
                IntPtr.Zero,
                0,
                NativeMethods.DesktopAllAccess,
                IntPtr.Zero);
            if (desktop == IntPtr.Zero)
            {
                throw new Win32Exception(
                    Marshal.GetLastWin32Error(),
                    "Could not create the isolated Windows desktop.");
            }

            var profileIds = Enumerable.Range(0, SessionCount)
                .Select(_ => Guid.NewGuid())
                .ToArray();
            var sessionIds = Enumerable.Range(0, SessionCount)
                .Select(_ => Guid.NewGuid())
                .ToArray();

            for (var layoutIndex = 0;
                 layoutIndex < options.LayoutCycles;
                 layoutIndex++)
            {
                var pairedRestarts =
                    options.RatioRestarts || options.SplitterTransform;
                var layoutKind = pairedRestarts
                    ? (layoutIndex / 2) % DockLayoutFactory.LayoutCount
                    : layoutIndex % DockLayoutFactory.LayoutCount;
                var isRestart = pairedRestarts &&
                                layoutIndex % 2 == 1;
                if (!isRestart)
                {
                    await WriteWorkspaceAsync(
                        appDirectory,
                        options.PuttyPath,
                        port,
                        profileIds,
                        sessionIds,
                        layoutKind);
                }

                var expectedRatios = isRestart
                    ? DockLayoutFactory.ReadRatios(
                        (await new JsonWorkspaceStore(
                                Path.Combine(appDirectory, "nmtputty.json"))
                            .LoadAsync()).DockLayout,
                        layoutKind)
                    : DockLayoutFactory.Ratios(layoutKind);
                var run = new LayoutRunEvidence
                {
                    Index = layoutIndex + 1,
                    Layout = DockLayoutFactory.Name(layoutKind),
                    IsRestart = isRestart,
                    ExpectedRootRatio = expectedRatios.Root,
                    ExpectedNestedRatio = expectedRatios.Nested,
                };
                summary.LayoutRuns.Add(run);

                var launched = NativeMethods.StartOnDesktop(
                    appPath,
                    appDirectory,
                    summary.DesktopName);
                using var app = Process.GetProcessById(launched.ProcessId);
                var appIdentity = ProcessIdentity.Capture(app);
                appIdentities[app.Id] = appIdentity;
                run.ApplicationProcessId = app.Id;

                var mainWindow = await WaitForMainWindowAsync(
                    desktop,
                    app,
                    LaunchTimeout);
                run.MainWindow = NativeWindowEvidence.From(
                    NativeMethods.DescribeWindow(mainWindow));

                run.FoundOnIsolatedDesktop =
                    NativeMethods.EnumerateDesktopWindows(desktop)
                        .Contains(mainWindow);
                run.FoundOnHarnessDesktop =
                    NativeMethods.EnumerateDesktopWindows(harnessDesktop)
                        .Contains(mainWindow);
                if (!run.FoundOnIsolatedDesktop || run.FoundOnHarnessDesktop)
                {
                    throw new InvalidOperationException(
                        "The application window was not isolated from the " +
                        "harness desktop.");
                }

                var discovered = await WaitForHostedPuttyAsync(
                    app,
                    mainWindow,
                    SessionCount,
                    LaunchTimeout);
                var ordered = discovered
                    .OrderBy(window =>
                        ParseFixtureConnectionIndex(window.Title))
                    .ThenBy(window => window.ProcessId)
                    .ToArray();
                var slotPids = ordered
                    .Select(window => window.ProcessId)
                    .ToArray();
                foreach (var processId in slotPids)
                {
                    using var process = Process.GetProcessById(processId);
                    puttyIdentities[processId] =
                        ProcessIdentity.Capture(process);
                }

                var initial = await WaitForRenderedLayoutAsync(
                    app,
                    mainWindow,
                    slotPids,
                    layoutKind,
                    LaunchTimeout,
                    expectedRatios);
                run.InitialHostedWindows = initial
                    .Select(NativeWindowEvidence.From)
                    .ToArray();
                run.RenderedRatios = ValidateRenderedLayout(
                    mainWindow,
                    initial,
                    slotPids,
                    layoutKind,
                    expectedRatios);
                run.MetricsAfterInitialRender = CaptureMetrics(app);

                if (options.SplitterTransform && !isRestart)
                {
                    run.SplitterTransform = await ExerciseDockSplittersAsync(
                        app,
                        mainWindow,
                        appDirectory,
                        slotPids,
                        layoutKind,
                        run.RenderedRatios,
                        LaunchTimeout);
                    run.MetricsAfterSplitterTransform =
                        CaptureMetrics(app);
                }

                var reconnectsThisRun = CyclesForRun(
                    options.ReconnectCycles,
                    options.LayoutCycles,
                    layoutIndex);
                for (var reconnectIndex = 0;
                     reconnectIndex < reconnectsThisRun;
                     reconnectIndex++)
                {
                    var before = CaptureMetrics(app);
                    var currentWindows = await WaitForHostedPuttyAsync(
                        app,
                        mainWindow,
                        SessionCount,
                        LaunchTimeout,
                        windows => slotPids.All(processId =>
                            windows.Any(window =>
                                window.ProcessId == processId)));
                    var victim = RequireSingleWindow(
                        currentWindows,
                        window => window.ProcessId == slotPids[0],
                        "current reconnect target");
                    var victimIdentity = puttyIdentities[victim.ProcessId];

                    KillOwnedProcess(victimIdentity, entireProcessTree: true);
                    await WaitForConditionAsync(
                        () => !ProcessIdentity.IsAlive(victimIdentity),
                        LaunchTimeout,
                        "The selected owned PuTTY process did not exit.");
                    await WaitForConditionAsync(
                        () => !NativeMethods.IsWindow(victim.Handle),
                        LaunchTimeout,
                        "The selected PuTTY HWND survived process exit.");

                    var otherPids = slotPids.Skip(1).ToHashSet();
                    var replacementWindows = await WaitForHostedPuttyAsync(
                        app,
                        mainWindow,
                        SessionCount,
                        LaunchTimeout,
                        windows =>
                            windows.All(window =>
                                window.ProcessId != victim.ProcessId) &&
                            otherPids.All(processId =>
                                windows.Any(window =>
                                    window.ProcessId == processId)));
                    var replacement = RequireSingleWindow(
                        replacementWindows,
                        window => !otherPids.Contains(window.ProcessId),
                        "new reconnect process");
                    using (var replacementProcess =
                           Process.GetProcessById(replacement.ProcessId))
                    {
                        puttyIdentities[replacement.ProcessId] =
                            ProcessIdentity.Capture(replacementProcess);
                    }

                    slotPids[0] = replacement.ProcessId;
                    replacementWindows = await WaitForRenderedLayoutAsync(
                        app,
                        mainWindow,
                        slotPids,
                        layoutKind,
                        LaunchTimeout,
                        run.SplitterTransform?.AfterNested ??
                        expectedRatios);
                    replacement = RequireSingleWindow(
                        replacementWindows,
                        window => window.ProcessId == slotPids[0],
                        "rendered reconnect process");
                    await Task.Delay(TimeSpan.FromMilliseconds(1200));
                    var after = CaptureMetrics(app);
                    run.Reconnects.Add(new ReconnectEvidence
                    {
                        Index = summary.CompletedReconnectCycles + 1,
                        ReplacedProcessId = victim.ProcessId,
                        ReplacementProcessId = replacement.ProcessId,
                        DestroyedWindowHandle =
                            NativeMethods.FormatHandle(victim.Handle),
                        DestroyedWindowInvalidated = true,
                        ReplacementWindow =
                            NativeWindowEvidence.From(replacement),
                        MetricsBefore = before,
                        MetricsAfter = after,
                    });
                    summary.CompletedReconnectCycles++;
                }

                run.MetricsBeforeClose = CaptureMetrics(app);
                AssertBoundedMetricDrift(
                    run.MetricsAfterSplitterTransform ??
                    run.MetricsAfterInitialRender,
                    run.MetricsBeforeClose,
                    run.Reconnects);

                var finalWindows = NativeMethods.FindHostedPuttyWindows(
                    mainWindow,
                    app.Id);
                var finalIdentities = finalWindows
                    .Select(window => puttyIdentities[window.ProcessId])
                    .ToArray();
                var finalHandles = finalWindows
                    .Select(window => window.Handle)
                    .ToArray();

                if (!NativeMethods.PostMessage(
                        mainWindow,
                        NativeMethods.WmClose,
                        IntPtr.Zero,
                        IntPtr.Zero))
                {
                    throw new Win32Exception(
                        Marshal.GetLastWin32Error(),
                        "Could not post WM_CLOSE to the isolated application.");
                }

                var exitedNormally = await WaitForExitAsync(
                    app,
                    TimeSpan.FromSeconds(30));
                run.ApplicationExitedNormally = exitedNormally;
                run.ApplicationExitCode = exitedNormally
                    ? app.ExitCode
                    : null;
                if (!exitedNormally || app.ExitCode != 0)
                {
                    throw new InvalidOperationException(
                        "The isolated application did not close normally.");
                }

                await WaitForConditionAsync(
                    () => finalIdentities.All(identity =>
                        !ProcessIdentity.IsAlive(identity)),
                    LaunchTimeout,
                    "An owned PuTTY process survived application shutdown.");
                await WaitForConditionAsync(
                    () => finalHandles.All(handle =>
                        !NativeMethods.IsWindow(handle)),
                    LaunchTimeout,
                    "An embedded PuTTY HWND survived application shutdown.");
                run.FinalHostedWindowsInvalidated = finalHandles.Length;
                var persisted = await new JsonWorkspaceStore(
                        Path.Combine(appDirectory, "nmtputty.json"))
                    .LoadAsync();
                run.PersistedRatios = DockLayoutFactory.ReadRatios(
                    persisted.DockLayout,
                    layoutKind);
                var expectedPersistedRatios =
                    run.SplitterTransform?.PersistedAfterNested ??
                    expectedRatios;
                ValidateRatio(
                    run.PersistedRatios.Root,
                    expectedPersistedRatios.Root,
                    0.0000001,
                    "persisted root");
                ValidateRatio(
                    run.PersistedRatios.Nested,
                    expectedPersistedRatios.Nested,
                    0.0000001,
                    "persisted nested");
                appIdentities.Remove(app.Id);
            }

            if (options.SplitterTransform)
            {
                foreach (var layout in new[]
                         {
                             TerminalLayoutMode.Columns,
                             TerminalLayoutMode.Rows,
                         })
                {
                    summary.TiledLayoutRuns.Add(
                        await ExerciseTiledStartupLayoutAsync(
                            desktop,
                            summary.DesktopName,
                            appPath,
                            appDirectory,
                            layout,
                            appIdentities,
                            puttyIdentities));
                }

                await SetWorkspaceLayoutAsync(
                    appDirectory,
                    TerminalLayoutMode.Docked,
                    resetPaneWeights: false);
            }

            if (options.MultiMonitorPlacement)
            {
                summary.WindowPlacement =
                    await ExerciseMultiMonitorPlacementAsync(
                        desktop,
                        harnessDesktop,
                        summary.DesktopName,
                        appPath,
                        appDirectory,
                        appIdentities);
            }

            if (options.TreeMove)
            {
                summary.TreeMoveEvidence = await ExerciseTreeMoveAsync(
                    desktop,
                    summary.DesktopName,
                    appPath,
                    appDirectory,
                    appIdentities);
            }

            if (options.ThemeRestart)
            {
                summary.ThemeRestartEvidence =
                    await ExerciseThemeRestartAsync(
                        harnessDesktop,
                        appPath,
                        appDirectory,
                        options.OutputDirectory,
                        appIdentities);
            }

            if (options.TabClose)
            {
                summary.TabCloseEvidence =
                    await ExerciseTabCloseAsync(
                        harnessDesktop,
                        appPath,
                        appDirectory,
                        options.OutputDirectory,
                        options.PuttyPath,
                        port,
                        appIdentities,
                        puttyIdentities);
            }

            if (options.TabTones)
            {
                summary.TabToneEvidence =
                    await ExerciseTabTonesAsync(
                        harnessDesktop,
                        appPath,
                        appDirectory,
                        options.OutputDirectory,
                        options.PuttyPath,
                        port,
                        appIdentities,
                        puttyIdentities);
            }

            if (options.PuttyConfiguration)
            {
                summary.PuttyConfigurationEvidence =
                    await ExercisePuttyConfigurationAsync(
                        harnessDesktop,
                        appPath,
                        appDirectory,
                        options.OutputDirectory,
                        options.PuttyPath,
                        appIdentities,
                        puttyIdentities);
            }

            if (options.TerminalSettings)
            {
                summary.TerminalSettingsEvidence =
                    await ExerciseTerminalSettingsAsync(
                        desktop,
                        harnessDesktop,
                        summary.DesktopName,
                        appPath,
                        appDirectory,
                        options.PuttyPath,
                        port,
                        appIdentities,
                        puttyIdentities);
            }

            if (options.ResetLayout)
            {
                summary.ResetLayoutEvidence =
                    await ExerciseResetLayoutAsync(
                        harnessDesktop,
                        appPath,
                        appDirectory,
                        options.OutputDirectory,
                        options.PuttyPath,
                        port,
                        appIdentities,
                        puttyIdentities);
            }

            if (options.HotkeyFocus)
            {
                summary.HotkeyFocusEvidence =
                    await ExerciseHotkeyFocusAsync(
                        desktop,
                        harnessDesktop,
                        summary.DesktopName,
                        appPath,
                        appDirectory,
                        options.PuttyPath,
                        port,
                        appIdentities,
                        puttyIdentities);
            }

            if (options.ProfileCrud)
            {
                summary.ProfileCrudEvidence =
                    await ExerciseProfileCrudAsync(
                        desktop,
                        harnessDesktop,
                        summary.DesktopName,
                        appPath,
                        appDirectory,
                        options.PuttyPath,
                        appIdentities);
            }

            if (options.CommandPalette)
            {
                summary.CommandPaletteEvidence =
                    await ExerciseCommandPaletteAsync(
                        desktop,
                        harnessDesktop,
                        summary.DesktopName,
                        appPath,
                        appDirectory,
                        options.OutputDirectory,
                        options.PuttyPath,
                        appIdentities);
            }

            if (options.ToolbarActions)
            {
                summary.ToolbarActionsEvidence =
                    await ExerciseToolbarActionsAsync(
                        desktop,
                        harnessDesktop,
                        summary.DesktopName,
                        appPath,
                        appDirectory,
                        options.PuttyPath,
                        appIdentities);
            }

            if (options.ConnectionSources)
            {
                summary.ConnectionSourcesEvidence =
                    await ExerciseConnectionSourcesAsync(
                        desktop,
                        harnessDesktop,
                        summary.DesktopName,
                        appPath,
                        appDirectory,
                        options.PuttyPath,
                        appIdentities);
            }

            if (options.QuickConnect)
            {
                summary.QuickConnectEvidence =
                    await ExerciseQuickConnectAsync(
                        desktop,
                        harnessDesktop,
                        summary.DesktopName,
                        appPath,
                        appDirectory,
                        options.PuttyPath,
                        port,
                        appIdentities,
                        puttyIdentities);
            }

            if (options.TabRename)
            {
                summary.TabRenameEvidence =
                    await ExerciseTabRenameAsync(
                        desktop,
                        harnessDesktop,
                        summary.DesktopName,
                        appPath,
                        appDirectory,
                        options.PuttyPath,
                        port,
                        appIdentities,
                        puttyIdentities);
            }

            if (options.SessionRestore)
            {
                summary.SessionRestoreEvidence =
                    await ExerciseSessionRestoreAsync(
                        desktop,
                        harnessDesktop,
                        summary.DesktopName,
                        appPath,
                        appDirectory,
                        options.PuttyPath,
                        port,
                        appIdentities,
                        puttyIdentities);
            }

            if (options.AutomationDelivery)
            {
                summary.AutomationDeliveryEvidence =
                    await ExerciseAutomationDeliveryAsync(
                        desktop,
                        harnessDesktop,
                        summary.DesktopName,
                        appPath,
                        appDirectory,
                        options.PuttyPath,
                        port,
                        fixtureTranscriptPath,
                        totalConnections -
                        (options.OwnershipQuit ? 4 : 0) -
                        3,
                        options.DirectiveDeliveryOnly,
                        appIdentities,
                        puttyIdentities);
            }

            if (options.OwnershipQuit)
            {
                summary.OwnershipQuitEvidence =
                    await ExerciseOwnershipQuitAsync(
                        desktop,
                        harnessDesktop,
                        summary.DesktopName,
                        appPath,
                        appDirectory,
                        options.PuttyPath,
                        port,
                        fixtureTranscriptPath,
                        totalConnections - 3,
                        appIdentities,
                        puttyIdentities);
            }

            if (options.RetryExhaustion)
            {
                summary.RetryExhaustionEvidence =
                    await ExerciseRetryExhaustionAsync(
                        desktop,
                        harnessDesktop,
                        summary.DesktopName,
                        appPath,
                        appDirectory,
                        options.FailureFixturePath!,
                        appIdentities,
                        puttyIdentities);
            }

            if (summary.CompletedReconnectCycles != options.ReconnectCycles)
            {
                throw new InvalidOperationException(
                    "The harness did not execute the requested reconnect count.");
            }

            if (fixture is not null &&
                !await WaitForExitAsync(fixture, TimeSpan.FromSeconds(30)))
            {
                throw new InvalidOperationException(
                    "The loopback fixture did not finish after all clients closed.");
            }

            if (fixture is not null)
            {
                summary.Fixture.ExitCode = fixture.ExitCode;
                summary.Fixture.StandardOutput = await fixtureOutputTask!;
                summary.Fixture.StandardError = await fixtureErrorTask!;
                await File.WriteAllTextAsync(
                    Path.Combine(options.OutputDirectory, "fixture-stdout.txt"),
                    summary.Fixture.StandardOutput);
                await File.WriteAllTextAsync(
                    Path.Combine(options.OutputDirectory, "fixture-stderr.txt"),
                    summary.Fixture.StandardError);
                if (fixture.ExitCode != 0)
                {
                    throw new InvalidOperationException(
                        $"The loopback fixture exited with code {fixture.ExitCode}.");
                }

                fixtureIdentity = null;
                fixture.Dispose();
                fixture = null;
            }
        }
        finally
        {
            foreach (var identity in appIdentities.Values)
            {
                KillOwnedProcess(identity, entireProcessTree: true);
            }

            foreach (var identity in puttyIdentities.Values)
            {
                KillOwnedProcess(identity, entireProcessTree: true);
            }

            if (fixtureIdentity is not null)
            {
                KillOwnedProcess(fixtureIdentity, entireProcessTree: true);
            }

            if (fixture is not null)
            {
                if (fixtureOutputTask is not null &&
                    fixtureOutputTask.IsCompletedSuccessfully)
                {
                    summary.Fixture.StandardOutput =
                        await fixtureOutputTask;
                }

                if (fixtureErrorTask is not null &&
                    fixtureErrorTask.IsCompletedSuccessfully)
                {
                    summary.Fixture.StandardError =
                        await fixtureErrorTask;
                }

                fixture.Dispose();
            }

            if (desktop != IntPtr.Zero &&
                !NativeMethods.CloseDesktop(desktop))
            {
                summary.DesktopCloseError = Marshal.GetLastWin32Error();
            }

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            summary.HarnessMetricsAfter = CaptureCurrentProcessMetrics();
            summary.PuttyProcessIdsAfter = ProcessIds("putty");
            summary.NmtProcessIdsAfter = ProcessIds("nmtputty");
            summary.NewPuttyProcessIdsAfter = summary.PuttyProcessIdsAfter
                .Except(summary.PreExistingPuttyProcessIds)
                .Order()
                .ToArray();
            summary.NewNmtProcessIdsAfter = summary.NmtProcessIdsAfter
                .Except(summary.PreExistingNmtProcessIds)
                .Order()
                .ToArray();
        }

        if (summary.NewPuttyProcessIdsAfter.Length != 0 ||
            summary.NewNmtProcessIdsAfter.Length != 0)
        {
            throw new InvalidOperationException(
                "The isolated soak left an application or PuTTY process behind.");
        }

    }

    private static void EnsureEmptyOutputDirectory(string outputDirectory)
    {
        if (Directory.EnumerateFileSystemEntries(outputDirectory).Any())
        {
            throw new InvalidOperationException(
                "The output directory must be empty so evidence cannot be " +
                "mixed with an earlier run.");
        }
    }

    private static void ValidateInputFile(string path, string description)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException(
                $"The {description} executable was not found.",
                path);
        }
    }

    private static Process StartFixture(
        SoakOptions options,
        string readyPath,
        string transcriptPath,
        int totalConnections)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = options.FixturePath,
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
        startInfo.ArgumentList.Add(
            totalConnections.ToString(CultureInfo.InvariantCulture));
        startInfo.ArgumentList.Add("--accept-timeout-seconds");
        startInfo.ArgumentList.Add("600");
        return Process.Start(startInfo)
            ?? throw new InvalidOperationException(
                "Windows did not start the native acceptance fixture.");
    }

    private static async Task<int> WaitForFixturePortAsync(
        Process fixture,
        string readyPath,
        TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (fixture.HasExited)
            {
                throw new InvalidOperationException(
                    "The loopback fixture exited before becoming ready.");
            }

            if (File.Exists(readyPath))
            {
                string text;
                try { text = await File.ReadAllTextAsync(readyPath); }
                catch (IOException) { await Task.Delay(PollInterval); continue; }
                if (int.TryParse(
                        text,
                        NumberStyles.None,
                        CultureInfo.InvariantCulture,
                        out var port) &&
                    port is >= 1 and <= 65535)
                {
                    return port;
                }
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException("The loopback fixture did not become ready.");
    }

    private static async Task WriteWorkspaceAsync(
        string appDirectory,
        string puttyPath,
        int port,
        IReadOnlyList<Guid> profileIds,
        IReadOnlyList<Guid> sessionIds,
        int layoutKind)
    {
        var profiles = Enumerable.Range(0, SessionCount)
            .Select(index => new ConnectionProfile
            {
                Id = profileIds[index],
                Name = $"Isolated soak {index + 1}",
                Host = "127.0.0.1",
                Protocol = ConnectionProtocol.Raw,
                Port = port,
                AutoReconnect = true,
            })
            .ToList();
        var sessions = Enumerable.Range(0, SessionCount)
            .Select(index => new OpenSessionState
            {
                Id = sessionIds[index],
                ProfileId = profileIds[index],
                Title = $"Isolated soak {index + 1}",
                IncludeInBroadcast = true,
            })
            .ToList();
        var document = new WorkspaceDocument
        {
            Settings = new WorkspaceSettings
            {
                PuttyPath = puttyPath,
                Theme = "Dark",
                ConfirmBeforeClosingSessions = false,
                RestoreOpenSessions = true,
                CloseTabsOnNormalExit = false,
                CloseTabsOnUnexpectedExit = false,
                ReconnectMaxAttempts = 20,
                ReconnectInitialDelaySeconds = 0.25,
                TerminalLayout = TerminalLayoutMode.Docked,
                WindowWidth = 1280,
                WindowHeight = 800,
                ShowServerTree = false,
            },
            Profiles = profiles,
            OpenProfileIds = profileIds.ToList(),
            OpenSessions = sessions,
            ActiveSessionId = sessionIds[0],
            DockLayout = DockLayoutFactory.Create(layoutKind, sessionIds),
            ShellPreferences = new ShellPreferences
            {
                ShowStartPage = false,
                ShowToolbar = false,
                ShowMainMenu = true,
                ShowSessionNavigator = true,
                ShowSidebar = false,
                ConfirmQuitWithOpenSessions = false,
            },
        };

        await new JsonWorkspaceStore(
                Path.Combine(appDirectory, "nmtputty.json"))
            .SaveAsync(document);
    }

    private static async Task<IntPtr> WaitForMainWindowAsync(
        IntPtr desktop,
        Process app,
        TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (app.HasExited)
            {
                throw new InvalidOperationException(
                    $"The isolated application exited with code {app.ExitCode} " +
                    "before its main window appeared.");
            }

            var candidate = NativeMethods.EnumerateDesktopWindows(desktop)
                .Select(NativeMethods.DescribeWindow)
                .FirstOrDefault(window =>
                    window.ProcessId == app.Id &&
                    window.Visible &&
                    !string.IsNullOrWhiteSpace(window.Title));
            if (candidate is not null)
            {
                return candidate.Handle;
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            "The application main window did not appear on the isolated desktop.");
    }

    private static async Task<TiledLayoutRunEvidence>
        ExerciseTiledStartupLayoutAsync(
            IntPtr desktop,
            string desktopName,
            string appPath,
            string appDirectory,
            TerminalLayoutMode layout,
            IDictionary<int, ProcessIdentity> appIdentities,
            IDictionary<int, ProcessIdentity> puttyIdentities)
    {
        await SetWorkspaceLayoutAsync(
            appDirectory,
            layout,
            resetPaneWeights: true);
        var run = new TiledLayoutRunEvidence
        {
            Layout = layout.ToString(),
        };
        var launched = NativeMethods.StartOnDesktop(
            appPath,
            appDirectory,
            desktopName);
        using var app = Process.GetProcessById(launched.ProcessId);
        appIdentities[app.Id] = ProcessIdentity.Capture(app);
        run.ApplicationProcessId = app.Id;

        var mainWindow = await WaitForMainWindowAsync(
            desktop,
            app,
            LaunchTimeout);
        run.MainWindow = NativeWindowEvidence.From(
            NativeMethods.DescribeWindow(mainWindow));
        run.FoundOnIsolatedDesktop =
            NativeMethods.EnumerateDesktopWindows(desktop)
                .Contains(mainWindow);
        if (!run.FoundOnIsolatedDesktop)
        {
            throw new InvalidOperationException(
                "The tiled-layout application window was not found on its " +
                "isolated desktop.");
        }

        var discovered = await WaitForHostedPuttyAsync(
            app,
            mainWindow,
            SessionCount,
            LaunchTimeout);
        var ordered = discovered
            .OrderBy(window => ParseFixtureConnectionIndex(window.Title))
            .ThenBy(window => window.ProcessId)
            .ToArray();
        var slotPids = ordered
            .Select(window => window.ProcessId)
            .ToArray();
        foreach (var processId in slotPids)
        {
            using var process = Process.GetProcessById(processId);
            puttyIdentities[processId] = ProcessIdentity.Capture(process);
        }

        var initiallyTiled = await WaitForVisibleTiledWindowsAsync(
            app,
            mainWindow,
            slotPids,
            LaunchTimeout);
        run.InitialHostedWindows = initiallyTiled
            .Select(NativeWindowEvidence.From)
            .ToArray();
        run.Transform = await ExerciseTiledSplitterTransformAsync(
            app,
            mainWindow,
            Path.Combine(appDirectory, "nmtputty.json"),
            slotPids,
            layout,
            LaunchTimeout);

        var finalWindows = NativeMethods.FindHostedPuttyWindows(
            mainWindow,
            app.Id);
        var finalIdentities = finalWindows
            .Select(window => puttyIdentities[window.ProcessId])
            .ToArray();
        var finalHandles = finalWindows
            .Select(window => window.Handle)
            .ToArray();
        if (!NativeMethods.PostMessage(
                mainWindow,
                NativeMethods.WmClose,
                IntPtr.Zero,
                IntPtr.Zero))
        {
            throw new Win32Exception(
                Marshal.GetLastWin32Error(),
                "Could not close the tiled-layout application.");
        }

        run.ApplicationExitedNormally = await WaitForExitAsync(
            app,
            TimeSpan.FromSeconds(30));
        run.ApplicationExitCode = run.ApplicationExitedNormally
            ? app.ExitCode
            : null;
        if (!run.ApplicationExitedNormally || app.ExitCode != 0)
        {
            throw new InvalidOperationException(
                "The tiled-layout application did not close normally.");
        }

        await WaitForConditionAsync(
            () => finalIdentities.All(identity =>
                !ProcessIdentity.IsAlive(identity)),
            LaunchTimeout,
            "A tiled-layout PuTTY process survived application shutdown.");
        await WaitForConditionAsync(
            () => finalHandles.All(handle =>
                !NativeMethods.IsWindow(handle)),
            LaunchTimeout,
            "A tiled-layout PuTTY HWND survived application shutdown.");
        run.FinalHostedWindowsInvalidated = finalHandles.Length;
        appIdentities.Remove(app.Id);
        return run;
    }

    private static async Task SetWorkspaceLayoutAsync(
        string appDirectory,
        TerminalLayoutMode layout,
        bool resetPaneWeights)
    {
        var store = new JsonWorkspaceStore(
            Path.Combine(appDirectory, "nmtputty.json"));
        var document = await store.LoadAsync();
        document.Settings.TerminalLayout = layout;
        if (resetPaneWeights)
        {
            document.Settings.TerminalPaneLayouts.Remove(layout);
        }

        await store.SaveAsync(document);
    }

    private static async Task<TreeMoveEvidence> ExerciseTreeMoveAsync(
        IntPtr desktop,
        string desktopName,
        string appPath,
        string appDirectory,
        IDictionary<int, ProcessIdentity> appIdentities)
    {
        var currentFolderId = Guid.NewGuid();
        var movingFolderId = Guid.NewGuid();
        var childFolderId = Guid.NewGuid();
        var targetFolderId = Guid.NewGuid();
        var nestedTargetFolderId = Guid.NewGuid();
        var profileId = Guid.NewGuid();
        await WriteTreeMoveWorkspaceAsync(
            appDirectory,
            currentFolderId,
            movingFolderId,
            childFolderId,
            targetFolderId,
            nestedTargetFolderId,
            profileId);

        var workspacePath = Path.Combine(
            appDirectory,
            "nmtputty.json");
        var evidence = new TreeMoveEvidence
        {
            ProfileId = profileId,
            MovingFolderId = movingFolderId,
            TargetFolderId = targetFolderId,
            NestedTargetFolderId = nestedTargetFolderId,
        };

        evidence.Runs.Add(
            await RunTreeMoveApplicationAsync(
                desktop,
                desktopName,
                appPath,
                appDirectory,
                appIdentities,
                "accessible moves",
                async (_, mainWindow, _) =>
                {
                    await SelectAutomationTreeItemAsync(
                        mainWindow,
                        "Move Alpha",
                        LaunchTimeout);
                    var profileDialog = await OpenTreeMoveDialogAsync(
                        desktop,
                        mainWindow,
                        LaunchTimeout);
                    evidence.ProfileDestinations =
                        await ReadAutomationListItemsAsync(
                            profileDialog,
                            LaunchTimeout);
                    RequireDestinationSet(
                        evidence.ProfileDestinations,
                        required:
                        [
                            "Top level",
                            "Target",
                            "Target / Nested",
                        ],
                        rejected:
                        [
                            "Current",
                        ],
                        "profile move");
                    await ChooseTreeMoveDestinationAsync(
                        profileDialog,
                        "Target / Nested",
                        LaunchTimeout);
                    await WaitForConditionAsync(
                        () => !NativeMethods.IsWindow(profileDialog),
                        LaunchTimeout,
                        "The profile Move dialog did not close.");
                    await WaitForTreeParentsAsync(
                        workspacePath,
                        profileId,
                        nestedTargetFolderId,
                        movingFolderId,
                        currentFolderId,
                        LaunchTimeout);

                    var selectedProfile =
                        await WaitForAutomationElementAsync(
                            mainWindow,
                            "Move Alpha",
                            ControlType.TreeItem,
                            LaunchTimeout,
                            IsAutomationSelectionItemSelected);
                    evidence.ProfileSelectionRestored = true;
                    evidence.ProfileUiParent =
                        FindAutomationParentTreeItemName(selectedProfile);
                    if (evidence.ProfileUiParent != "Nested")
                    {
                        throw new InvalidOperationException(
                            "The moved profile was not rendered beneath its " +
                            "selected nested destination.");
                    }

                    await SelectAutomationTreeItemAsync(
                        mainWindow,
                        "Moving Folder",
                        LaunchTimeout);
                    var folderDialog = await OpenTreeMoveDialogAsync(
                        desktop,
                        mainWindow,
                        LaunchTimeout);
                    evidence.FolderDestinations =
                        await ReadAutomationListItemsAsync(
                            folderDialog,
                            LaunchTimeout);
                    RequireDestinationSet(
                        evidence.FolderDestinations,
                        required:
                        [
                            "Top level",
                            "Target",
                            "Target / Nested",
                        ],
                        rejected:
                        [
                            "Current",
                            "Current / Moving Folder",
                            "Current / Moving Folder / Child",
                        ],
                        "folder move");
                    await ChooseTreeMoveDestinationAsync(
                        folderDialog,
                        "Target",
                        LaunchTimeout);
                    await WaitForConditionAsync(
                        () => !NativeMethods.IsWindow(folderDialog),
                        LaunchTimeout,
                        "The folder Move dialog did not close.");
                    await WaitForTreeParentsAsync(
                        workspacePath,
                        profileId,
                        nestedTargetFolderId,
                        movingFolderId,
                        targetFolderId,
                        LaunchTimeout);

                    var selectedFolder =
                        await WaitForAutomationElementAsync(
                            mainWindow,
                            "Moving Folder",
                            ControlType.TreeItem,
                            LaunchTimeout,
                            IsAutomationSelectionItemSelected);
                    evidence.FolderSelectionRestored = true;
                    evidence.FolderUiParent =
                        FindAutomationParentTreeItemName(selectedFolder);
                    if (evidence.FolderUiParent != "Target")
                    {
                        throw new InvalidOperationException(
                            "The moved folder was not rendered beneath its " +
                            "selected destination.");
                    }
                }));

        var persisted = await new JsonWorkspaceStore(workspacePath).LoadAsync();
        evidence.PersistedProfileFolderId = persisted.Profiles
            .Single(profile => profile.Id == profileId)
            .FolderId;
        evidence.PersistedMovingFolderParentId = persisted.Folders
            .Single(folder => folder.Id == movingFolderId)
            .ParentId;

        evidence.Runs.Add(
            await RunTreeMoveApplicationAsync(
                desktop,
                desktopName,
                appPath,
                appDirectory,
                appIdentities,
                "restart persistence",
                async (_, mainWindow, _) =>
                {
                    var profile = await WaitForAutomationElementAsync(
                        mainWindow,
                        "Move Alpha",
                        ControlType.TreeItem,
                        LaunchTimeout);
                    var movingFolder =
                        await WaitForAutomationElementAsync(
                            mainWindow,
                            "Moving Folder",
                            ControlType.TreeItem,
                            LaunchTimeout);
                    if (FindAutomationParentTreeItemName(profile) != "Nested" ||
                        FindAutomationParentTreeItemName(movingFolder) != "Target")
                    {
                        throw new InvalidOperationException(
                            "The persisted tree hierarchy was not reproduced " +
                            "after restart.");
                    }

                    SelectAutomationElement(profile);
                    var dialog = await OpenTreeMoveDialogAsync(
                        desktop,
                        mainWindow,
                        LaunchTimeout);
                    evidence.RestartDestinations =
                        await ReadAutomationListItemsAsync(
                            dialog,
                            LaunchTimeout);
                    if (evidence.RestartDestinations.Contains(
                            "Target / Nested",
                            StringComparer.Ordinal))
                    {
                        throw new InvalidOperationException(
                            "The restarted Move dialog offered the profile's " +
                            "current destination.");
                    }

                    var cancel = await WaitForAutomationElementAsync(
                        dialog,
                        "Cancel move",
                        ControlType.Button,
                        LaunchTimeout);
                    InvokeAutomationElement(cancel);
                    await WaitForConditionAsync(
                        () => !NativeMethods.IsWindow(dialog),
                        LaunchTimeout,
                        "The restarted Move dialog did not cancel.");
                }));

        return evidence;
    }

    private static async Task WriteTreeMoveWorkspaceAsync(
        string appDirectory,
        Guid currentFolderId,
        Guid movingFolderId,
        Guid childFolderId,
        Guid targetFolderId,
        Guid nestedTargetFolderId,
        Guid profileId)
    {
        var folders = new List<ConnectionFolder>
        {
            new()
            {
                Id = currentFolderId,
                Name = "Current",
                IsExpanded = true,
            },
            new()
            {
                Id = movingFolderId,
                ParentId = currentFolderId,
                Name = "Moving Folder",
                IsExpanded = true,
            },
            new()
            {
                Id = childFolderId,
                ParentId = movingFolderId,
                Name = "Child",
                IsExpanded = true,
            },
            new()
            {
                Id = targetFolderId,
                Name = "Target",
                IsExpanded = true,
            },
            new()
            {
                Id = nestedTargetFolderId,
                ParentId = targetFolderId,
                Name = "Nested",
                IsExpanded = true,
            },
        };
        var document = new WorkspaceDocument
        {
            Settings = new WorkspaceSettings
            {
                Theme = "Dark",
                RestoreOpenSessions = false,
                WindowWidth = 1240,
                WindowHeight = 780,
                ShowServerTree = true,
            },
            Folders = folders,
            Profiles =
            [
                new ConnectionProfile
                {
                    Id = profileId,
                    FolderId = currentFolderId,
                    Name = "Move Alpha",
                    Host = "move-alpha.example.test",
                },
            ],
            ShellPreferences = new ShellPreferences
            {
                ShowStartPage = false,
                ShowToolbar = true,
                ShowMainMenu = true,
                ShowSidebar = true,
                ExpandedFolderIds = folders
                    .Select(folder => folder.Id)
                    .ToArray(),
            },
        };

        await new JsonWorkspaceStore(
                Path.Combine(appDirectory, "nmtputty.json"))
            .SaveAsync(document);
    }

    private static async Task<TreeMoveApplicationRunEvidence>
        RunTreeMoveApplicationAsync(
            IntPtr desktop,
            string desktopName,
            string appPath,
            string appDirectory,
            IDictionary<int, ProcessIdentity> appIdentities,
            string stage,
            Func<Process, IntPtr, TreeMoveApplicationRunEvidence, Task>
                exercise)
    {
        var run = new TreeMoveApplicationRunEvidence
        {
            Stage = stage,
        };
        var launched = NativeMethods.StartOnDesktop(
            appPath,
            appDirectory,
            desktopName);
        using var app = Process.GetProcessById(launched.ProcessId);
        appIdentities[app.Id] = ProcessIdentity.Capture(app);
        run.ApplicationProcessId = app.Id;
        var mainWindow = await WaitForMainWindowAsync(
            desktop,
            app,
            LaunchTimeout);
        run.MainWindowHandle = NativeMethods.FormatHandle(mainWindow);
        run.FoundOnIsolatedDesktop =
            NativeMethods.EnumerateDesktopWindows(desktop)
                .Contains(mainWindow);
        if (!run.FoundOnIsolatedDesktop)
        {
            throw new InvalidOperationException(
                "The tree-move application was not isolated.");
        }

        await exercise(app, mainWindow, run);
        if (!NativeMethods.PostMessage(
                mainWindow,
                NativeMethods.WmClose,
                IntPtr.Zero,
                IntPtr.Zero))
        {
            throw new Win32Exception(
                Marshal.GetLastWin32Error(),
                "Could not close the tree-move application.");
        }

        run.ApplicationExitedNormally = await WaitForExitAsync(
            app,
            TimeSpan.FromSeconds(30));
        run.ApplicationExitCode = run.ApplicationExitedNormally
            ? app.ExitCode
            : null;
        if (!run.ApplicationExitedNormally || app.ExitCode != 0)
        {
            throw new InvalidOperationException(
                "The tree-move application did not close normally.");
        }

        await WaitForConditionAsync(
            () => !NativeMethods.IsWindow(mainWindow),
            LaunchTimeout,
            "The tree-move main HWND survived application exit.");
        run.MainWindowInvalidated = true;
        appIdentities.Remove(app.Id);
        return run;
    }

    private static async Task<IntPtr> OpenTreeMoveDialogAsync(
        IntPtr desktop,
        IntPtr mainWindow,
        TimeSpan timeout)
    {
        // The permanent sidebar Move button was removed; Move to folder… is
        // reached through the Server menu (also the tree context menu and
        // the command palette).
        var serverMenu = await WaitForAutomationElementByIdAsync(
            mainWindow,
            "ServerMenu",
            ControlType.MenuItem,
            timeout);
        ExpandMenu(serverMenu, "Server");
        var openItem = await WaitForAutomationElementAsync(
            mainWindow,
            "Move selected tree item to folder",
            ControlType.MenuItem,
            timeout,
            element => element.Current.IsEnabled);
        InvokeAutomationElement(openItem);

        var processId = NativeMethods.DescribeWindow(mainWindow).ProcessId;
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            var dialog = NativeMethods.EnumerateDesktopWindows(desktop)
                .Select(NativeMethods.DescribeWindow)
                .FirstOrDefault(window =>
                    window.ProcessId == processId &&
                    window.Handle != mainWindow &&
                    window.Visible &&
                    window.Title == "Move server tree item");
            if (dialog is not null)
            {
                return dialog.Handle;
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            "The accessible Move dialog did not appear.");
    }

    private static async Task SelectAutomationTreeItemAsync(
        IntPtr mainWindow,
        string name,
        TimeSpan timeout)
    {
        var item = await WaitForAutomationElementAsync(
            mainWindow,
            name,
            ControlType.TreeItem,
            timeout);
        SelectAutomationElement(item);
        _ = await WaitForAutomationElementAsync(
            mainWindow,
            name,
            ControlType.TreeItem,
            timeout,
            IsAutomationSelectionItemSelected);
    }

    private static void SelectAutomationElement(AutomationElement element)
    {
        if (!element.TryGetCurrentPattern(
                SelectionItemPattern.Pattern,
                out var patternObject) ||
            patternObject is not SelectionItemPattern pattern)
        {
            throw new InvalidOperationException(
                $"'{element.Current.Name}' does not expose SelectionItem.");
        }

        pattern.Select();
    }

    private static bool IsAutomationSelectionItemSelected(
        AutomationElement element)
    {
        return element.TryGetCurrentPattern(
                   SelectionItemPattern.Pattern,
                   out var patternObject) &&
               patternObject is SelectionItemPattern pattern &&
               pattern.Current.IsSelected;
    }

    private static void InvokeAutomationElement(AutomationElement element)
        => RunBoundedAutomationCall(() =>
        {
            if (!element.TryGetCurrentPattern(InvokePattern.Pattern, out var patternObject) || patternObject is not InvokePattern pattern)
                throw new InvalidOperationException("The selected control does not expose Invoke.");
            pattern.Invoke();
        });

    private static void RunBoundedAutomationCall(Action action)
    {
        var desktop = NativeMethods.GetThreadDesktop(NativeMethods.GetCurrentThreadId());
        Exception? failure = null;
        var worker = new Thread(() =>
        {
            try
            {
                if (!NativeMethods.SetThreadDesktop(desktop))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not bind the invoke worker to the isolated desktop.");
                action();
            }
            catch (Exception exception) { failure = exception; }
        })
        { IsBackground = true };
        worker.SetApartmentState(ApartmentState.MTA);
        worker.Start();
        if (!worker.Join(TimeSpan.FromSeconds(15)))
            throw new TimeoutException("The isolated UI Automation call did not finish within 15 seconds.");
        if (failure is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();

    }

    private static async Task<string[]> ReadAutomationListItemsAsync(
        IntPtr window,
        TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                var root = AutomationElement.FromHandle(window);
                var items = root.FindAll(
                    TreeScope.Descendants,
                    new PropertyCondition(
                        AutomationElement.ControlTypeProperty,
                        ControlType.ListItem));
                var names = Enumerable.Range(0, items.Count)
                    .Select(index => items[index].Current.Name)
                    .Where(name => !string.IsNullOrWhiteSpace(name))
                    .ToArray();
                if (names.Length > 0)
                {
                    return names;
                }
            }
            catch (ElementNotAvailableException)
            {
                // The dialog is still creating its accessible list peers.
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            "The Move dialog did not expose any destination list items.");
    }

    private static async Task ChooseTreeMoveDestinationAsync(
        IntPtr dialog,
        string destination,
        TimeSpan timeout)
    {
        var item = await WaitForAutomationElementAsync(
            dialog,
            destination,
            ControlType.ListItem,
            timeout);
        SelectAutomationElement(item);
        var move = await WaitForAutomationElementAsync(
            dialog,
            "Move item to selected folder",
            ControlType.Button,
            timeout,
            element => element.Current.IsEnabled);
        InvokeAutomationElement(move);
    }

    private static void RequireDestinationSet(
        IReadOnlyCollection<string> actual,
        IReadOnlyCollection<string> required,
        IReadOnlyCollection<string> rejected,
        string description)
    {
        var missing = required
            .Where(value => !actual.Contains(
                value,
                StringComparer.Ordinal))
            .ToArray();
        var invalid = rejected
            .Where(value => actual.Contains(
                value,
                StringComparer.Ordinal))
            .ToArray();
        if (missing.Length != 0 || invalid.Length != 0)
        {
            throw new InvalidOperationException(
                $"The {description} destinations were incorrect. Missing: " +
                $"[{string.Join(", ", missing)}]. Invalid: " +
                $"[{string.Join(", ", invalid)}]. Actual: " +
                $"[{string.Join(", ", actual)}].");
        }
    }

    private static string FindAutomationParentTreeItemName(
        AutomationElement element)
    {
        var parent = TreeWalker.ControlViewWalker.GetParent(element);
        while (parent is not null)
        {
            if (parent.Current.ControlType == ControlType.TreeItem)
            {
                return parent.Current.Name;
            }

            parent = TreeWalker.ControlViewWalker.GetParent(parent);
        }

        return string.Empty;
    }

    private static async Task WaitForTreeParentsAsync(
        string workspacePath,
        Guid profileId,
        Guid expectedProfileFolderId,
        Guid movingFolderId,
        Guid expectedMovingFolderParentId,
        TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                var document =
                    await new JsonWorkspaceStore(workspacePath).LoadAsync();
                if (document.Profiles.Single(profile =>
                        profile.Id == profileId).FolderId ==
                    expectedProfileFolderId &&
                    document.Folders.Single(folder =>
                        folder.Id == movingFolderId).ParentId ==
                    expectedMovingFolderParentId)
                {
                    return;
                }
            }
            catch (IOException)
            {
                // Retry while the workspace's atomic replacement completes.
            }
            catch (JsonException)
            {
                // Retry a transient read during replacement.
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            "The selected server-tree parents were not persisted.");
    }

    private static async Task<MultiMonitorPlacementEvidence>
        ExerciseMultiMonitorPlacementAsync(
            IntPtr desktop,
            IntPtr harnessDesktop,
            string desktopName,
            string appPath,
            string appDirectory,
            IDictionary<int, ProcessIdentity> appIdentities)
    {
        var monitors = NativeMethods.EnumerateMonitors();
        if (monitors.Length < 2)
        {
            throw new InvalidOperationException(
                "Multi-monitor placement acceptance requires at least two " +
                "attached monitors.");
        }

        var targetMonitor = monitors
            .Where(monitor => !monitor.IsPrimary)
            .OrderByDescending(monitor =>
                (long)monitor.WorkArea.Width * monitor.WorkArea.Height)
            .First();
        var targetWidth = Math.Min(
            1100,
            targetMonitor.WorkArea.Width - 160);
        var targetHeight = Math.Min(
            700,
            targetMonitor.WorkArea.Height - 160);
        if (targetWidth < 840 || targetHeight < 520)
        {
            throw new InvalidOperationException(
                "The secondary monitor work area is too small for the " +
                "application's minimum custom-frame size.");
        }

        var targetNormal = new NativeRect(
            targetMonitor.WorkArea.Left + 80,
            targetMonitor.WorkArea.Top + 80,
            targetMonitor.WorkArea.Left + 80 + targetWidth,
            targetMonitor.WorkArea.Top + 80 + targetHeight);
        await SeedEmptyPlacementWorkspaceAsync(
            appDirectory,
            targetNormal);
        var evidence = new MultiMonitorPlacementEvidence
        {
            TargetMonitor = MonitorEvidence.From(targetMonitor),
            TargetNormalBounds = NativeRectangleEvidence.From(targetNormal),
            AttachedMonitors = monitors
                .Select(MonitorEvidence.From)
                .ToArray(),
        };

        evidence.Runs.Add(
            await RunPlacementApplicationAsync(
                desktop,
                harnessDesktop,
                desktopName,
                appPath,
                appDirectory,
                appIdentities,
                "legacy-to-native migration",
                async (app, mainWindow, run) =>
                {
                    run.Observations.Add(
                        await WaitForWindowPlacementAsync(
                            app,
                            mainWindow,
                            targetNormal,
                            targetMonitor.DeviceName,
                            maximized: false,
                            "legacy normal placement",
                            LaunchTimeout));
                }));
        evidence.PersistedAfterMigration =
            await ReadAndValidateSavedPlacementAsync(
                appDirectory,
                targetNormal,
                targetMonitor.DeviceName,
                maximized: false);

        evidence.Runs.Add(
            await RunPlacementApplicationAsync(
                desktop,
                harnessDesktop,
                desktopName,
                appPath,
                appDirectory,
                appIdentities,
                "normal maximize restore",
                async (app, mainWindow, run) =>
                {
                    run.Observations.Add(
                        await WaitForWindowPlacementAsync(
                            app,
                            mainWindow,
                            targetNormal,
                            targetMonitor.DeviceName,
                            maximized: false,
                            "native normal restart",
                            LaunchTimeout));
                    NativeMethods.SetShowState(
                        mainWindow,
                        NativeMethods.SwMaximize);
                    run.Observations.Add(
                        await WaitForWindowPlacementAsync(
                            app,
                            mainWindow,
                            targetMonitor.WorkArea,
                            targetMonitor.DeviceName,
                            maximized: true,
                            "secondary work-area maximize",
                            LaunchTimeout));
                    NativeMethods.SetShowState(
                        mainWindow,
                        NativeMethods.SwRestore);
                    run.Observations.Add(
                        await WaitForWindowPlacementAsync(
                            app,
                            mainWindow,
                            targetNormal,
                            targetMonitor.DeviceName,
                            maximized: false,
                            "secondary normal restore",
                            LaunchTimeout));
                }));
        evidence.PersistedAfterRestore =
            await ReadAndValidateSavedPlacementAsync(
                appDirectory,
                targetNormal,
                targetMonitor.DeviceName,
                maximized: false);

        evidence.Runs.Add(
            await RunPlacementApplicationAsync(
                desktop,
                harnessDesktop,
                desktopName,
                appPath,
                appDirectory,
                appIdentities,
                "persist maximized state",
                async (app, mainWindow, run) =>
                {
                    run.Observations.Add(
                        await WaitForWindowPlacementAsync(
                            app,
                            mainWindow,
                            targetNormal,
                            targetMonitor.DeviceName,
                            maximized: false,
                            "normal before maximized close",
                            LaunchTimeout));
                    NativeMethods.SetShowState(
                        mainWindow,
                        NativeMethods.SwMaximize);
                    run.Observations.Add(
                        await WaitForWindowPlacementAsync(
                            app,
                            mainWindow,
                            targetMonitor.WorkArea,
                            targetMonitor.DeviceName,
                            maximized: true,
                            "maximized before close",
                            LaunchTimeout));
                }));
        evidence.PersistedMaximized =
            await ReadAndValidateSavedPlacementAsync(
                appDirectory,
                targetNormal,
                targetMonitor.DeviceName,
                maximized: true);

        evidence.Runs.Add(
            await RunPlacementApplicationAsync(
                desktop,
                harnessDesktop,
                desktopName,
                appPath,
                appDirectory,
                appIdentities,
                "maximized restart and restore",
                async (app, mainWindow, run) =>
                {
                    run.Observations.Add(
                        await WaitForWindowPlacementAsync(
                            app,
                            mainWindow,
                            targetMonitor.WorkArea,
                            targetMonitor.DeviceName,
                            maximized: true,
                            "maximized restart",
                            LaunchTimeout));
                    NativeMethods.SetShowState(
                        mainWindow,
                        NativeMethods.SwRestore);
                    run.Observations.Add(
                        await WaitForWindowPlacementAsync(
                            app,
                            mainWindow,
                            targetNormal,
                            targetMonitor.DeviceName,
                            maximized: false,
                            "restored restart",
                            LaunchTimeout));
                }));
        evidence.PersistedAfterFinalRestore =
            await ReadAndValidateSavedPlacementAsync(
                appDirectory,
                targetNormal,
                targetMonitor.DeviceName,
                maximized: false);

        const string removedMonitorId = @"\\.\REMOVED-NMT";
        var removedMonitorSeed = new SavedWindowPlacement
        {
            Left = 100_000,
            Top = 100_000,
            Width = targetNormal.Width,
            Height = targetNormal.Height,
            MonitorId = removedMonitorId,
        };
        evidence.RemovedMonitorSeed =
            SavedPlacementEvidence.From(removedMonitorSeed);
        await SeedRemovedMonitorPlacementAsync(
            appDirectory,
            removedMonitorSeed);
        WindowPlacementObservationEvidence? repairedObservation = null;
        evidence.Runs.Add(
            await RunPlacementApplicationAsync(
                desktop,
                harnessDesktop,
                desktopName,
                appPath,
                appDirectory,
                appIdentities,
                "removed monitor repair",
                async (app, mainWindow, run) =>
                {
                    repairedObservation =
                        await WaitForVisibleMonitorPlacementAsync(
                            app,
                            mainWindow,
                            monitors,
                            removedMonitorId,
                            LaunchTimeout);
                    run.Observations.Add(repairedObservation);
                }));
        if (repairedObservation is null)
        {
            throw new InvalidOperationException(
                "The removed-monitor repair produced no placement evidence.");
        }

        evidence.PersistedAfterRemovedMonitorRepair =
            await ReadAndValidateSavedPlacementAsync(
                appDirectory,
                new NativeRect(
                    repairedObservation.Bounds.Left,
                    repairedObservation.Bounds.Top,
                    repairedObservation.Bounds.Right,
                    repairedObservation.Bounds.Bottom),
                repairedObservation.MonitorId,
                maximized: false);
        return evidence;
    }

    private static async Task SeedEmptyPlacementWorkspaceAsync(
        string appDirectory,
        NativeRect targetNormal)
    {
        var store = new JsonWorkspaceStore(
            Path.Combine(appDirectory, "nmtputty.json"));
        var document = await store.LoadAsync();
        document.Profiles.Clear();
        document.Folders.Clear();
        document.OpenProfileIds.Clear();
        document.OpenSessions.Clear();
        document.ActiveSessionId = null;
        document.DockLayout = null;
        document.Settings.RestoreOpenSessions = false;
        document.Settings.IsWindowMaximized = false;
        document.Settings.WindowLeft = targetNormal.Left;
        document.Settings.WindowTop = targetNormal.Top;
        document.Settings.WindowWidth = targetNormal.Width;
        document.Settings.WindowHeight = targetNormal.Height;
        document.ShellPreferences =
            ShellPreferencesNormalizer.Normalize(
                document.ShellPreferences with
                {
                    ShowStartPage = true,
                    ShowToolbar = true,
                    ShowMainMenu = true,
                    ShowSessionNavigator = true,
                    ShowSidebar = true,
                    ConfirmQuitWithOpenSessions = false,
                    WindowPlacement = null,
                });
        await store.SaveAsync(document);
    }

    private static async Task SeedRemovedMonitorPlacementAsync(
        string appDirectory,
        SavedWindowPlacement placement)
    {
        var store = new JsonWorkspaceStore(
            Path.Combine(appDirectory, "nmtputty.json"));
        var document = await store.LoadAsync();
        document.ShellPreferences =
            ShellPreferencesNormalizer.Normalize(
                document.ShellPreferences with
                {
                    WindowPlacement = placement,
                });
        await store.SaveAsync(document);
    }

    private static async Task<PlacementApplicationRunEvidence>
        RunPlacementApplicationAsync(
            IntPtr desktop,
            IntPtr harnessDesktop,
            string desktopName,
            string appPath,
            string appDirectory,
            IDictionary<int, ProcessIdentity> appIdentities,
            string stage,
            Func<
                Process,
                IntPtr,
                PlacementApplicationRunEvidence,
                Task> exercise)
    {
        var launched = NativeMethods.StartOnDesktop(
            appPath,
            appDirectory,
            desktopName);
        using var app = Process.GetProcessById(launched.ProcessId);
        appIdentities[app.Id] = ProcessIdentity.Capture(app);
        var run = new PlacementApplicationRunEvidence
        {
            Stage = stage,
            ApplicationProcessId = app.Id,
        };
        var mainWindow = await WaitForMainWindowAsync(
            desktop,
            app,
            LaunchTimeout);
        run.MainWindowHandle = NativeMethods.FormatHandle(mainWindow);
        run.FoundOnIsolatedDesktop =
            NativeMethods.EnumerateDesktopWindows(desktop)
                .Contains(mainWindow);
        run.FoundOnHarnessDesktop =
            NativeMethods.EnumerateDesktopWindows(harnessDesktop)
                .Contains(mainWindow);
        if (!run.FoundOnIsolatedDesktop || run.FoundOnHarnessDesktop)
        {
            throw new InvalidOperationException(
                "The placement application was not isolated from the " +
                "harness desktop.");
        }

        await exercise(app, mainWindow, run);
        if (!NativeMethods.PostMessage(
                mainWindow,
                NativeMethods.WmClose,
                IntPtr.Zero,
                IntPtr.Zero))
        {
            throw new Win32Exception(
                Marshal.GetLastWin32Error(),
                "Could not close the placement application.");
        }

        run.ApplicationExitedNormally = await WaitForExitAsync(
            app,
            TimeSpan.FromSeconds(30));
        run.ApplicationExitCode = run.ApplicationExitedNormally
            ? app.ExitCode
            : null;
        if (!run.ApplicationExitedNormally || app.ExitCode != 0)
        {
            throw new InvalidOperationException(
                "The placement application did not close normally.");
        }

        await WaitForConditionAsync(
            () => !NativeMethods.IsWindow(mainWindow),
            LaunchTimeout,
            "The placement application HWND survived normal shutdown.");
        run.MainWindowInvalidated = true;
        appIdentities.Remove(app.Id);
        return run;
    }

    private static async Task<WindowPlacementObservationEvidence>
        WaitForWindowPlacementAsync(
            Process app,
            IntPtr mainWindow,
            NativeRect expectedBounds,
            string expectedMonitor,
            bool maximized,
            string stage,
            TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        NativeWindowSnapshot? lastWindow = null;
        MonitorSnapshot? lastMonitor = null;
        while (DateTime.UtcNow < deadline)
        {
            if (app.HasExited)
            {
                throw new InvalidOperationException(
                    "The application exited while waiting for window " +
                    "placement.");
            }

            lastWindow = NativeMethods.DescribeWindow(mainWindow);
            lastMonitor = NativeMethods.DescribeMonitorForWindow(mainWindow);
            if (BoundsMatch(
                    expectedBounds,
                    lastWindow.Bounds,
                    tolerance: 3) &&
                string.Equals(
                    expectedMonitor,
                    lastMonitor.DeviceName,
                    StringComparison.OrdinalIgnoreCase) &&
                NativeMethods.IsMaximized(mainWindow) == maximized)
            {
                if ((lastWindow.Style & NativeMethods.WsCaption) != 0)
                {
                    throw new InvalidOperationException(
                        "The custom frame regained a standard Windows caption.");
                }

                return new WindowPlacementObservationEvidence
                {
                    Stage = stage,
                    Bounds =
                        NativeRectangleEvidence.From(lastWindow.Bounds),
                    MonitorId = lastMonitor.DeviceName,
                    WindowDpi = NativeMethods.WindowDpi(mainWindow),
                    IsMaximized = maximized,
                    WindowStyle = $"0x{lastWindow.Style:X}",
                    StandardCaptionAbsent = true,
                };
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            $"{stage} did not reach {FormatRect(expectedBounds)} on " +
            $"{expectedMonitor}. Last window: " +
            $"{FormatRect(lastWindow?.Bounds)}, monitor " +
            $"{lastMonitor?.DeviceName}, maximized " +
            $"{NativeMethods.IsMaximized(mainWindow)}.");
    }

    private static async Task<WindowPlacementObservationEvidence>
        WaitForVisibleMonitorPlacementAsync(
            Process app,
            IntPtr mainWindow,
            IReadOnlyList<MonitorSnapshot> monitors,
            string removedMonitorId,
            TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        NativeWindowSnapshot? lastWindow = null;
        MonitorSnapshot? lastMonitor = null;
        while (DateTime.UtcNow < deadline)
        {
            if (app.HasExited)
            {
                throw new InvalidOperationException(
                    "The application exited during removed-monitor repair.");
            }

            lastWindow = NativeMethods.DescribeWindow(mainWindow);
            lastMonitor = NativeMethods.DescribeMonitorForWindow(mainWindow);
            if (monitors.Any(monitor =>
                    monitor.WorkArea.Contains(lastWindow.Bounds)) &&
                !string.Equals(
                    removedMonitorId,
                    lastMonitor.DeviceName,
                    StringComparison.OrdinalIgnoreCase) &&
                !NativeMethods.IsMaximized(mainWindow))
            {
                if ((lastWindow.Style & NativeMethods.WsCaption) != 0)
                {
                    throw new InvalidOperationException(
                        "The repaired custom frame regained a standard caption.");
                }

                return new WindowPlacementObservationEvidence
                {
                    Stage = "removed monitor repaired to attached work area",
                    Bounds =
                        NativeRectangleEvidence.From(lastWindow.Bounds),
                    MonitorId = lastMonitor.DeviceName,
                    WindowDpi = NativeMethods.WindowDpi(mainWindow),
                    IsMaximized = false,
                    WindowStyle = $"0x{lastWindow.Style:X}",
                    StandardCaptionAbsent = true,
                };
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            "Windows did not repair the removed-monitor placement into an " +
            $"attached work area. Last window: " +
            $"{FormatRect(lastWindow?.Bounds)}, monitor " +
            $"{lastMonitor?.DeviceName}.");
    }

    private static async Task<SavedPlacementEvidence>
        ReadAndValidateSavedPlacementAsync(
            string appDirectory,
            NativeRect expectedBounds,
            string expectedMonitor,
            bool maximized)
    {
        var document = await new JsonWorkspaceStore(
                Path.Combine(appDirectory, "nmtputty.json"))
            .LoadAsync();
        var placement = document.ShellPreferences.WindowPlacement ??
            throw new InvalidOperationException(
                "The native window placement was not persisted.");
        var actualBounds = new NativeRect(
            checked((int)Math.Round(placement.Left)),
            checked((int)Math.Round(placement.Top)),
            checked((int)Math.Round(placement.Left + placement.Width)),
            checked((int)Math.Round(placement.Top + placement.Height)));
        if (!BoundsMatch(expectedBounds, actualBounds, tolerance: 3) ||
            !string.Equals(
                expectedMonitor,
                placement.MonitorId,
                StringComparison.OrdinalIgnoreCase) ||
            placement.IsMaximized != maximized)
        {
            throw new InvalidOperationException(
                "The saved native placement did not match the expected " +
                "monitor, bounds, or show state.");
        }

        return SavedPlacementEvidence.From(placement);
    }

    private static bool BoundsMatch(
        NativeRect expected,
        NativeRect actual,
        int tolerance)
    {
        return Math.Abs(expected.Left - actual.Left) <= tolerance &&
               Math.Abs(expected.Top - actual.Top) <= tolerance &&
               Math.Abs(expected.Right - actual.Right) <= tolerance &&
               Math.Abs(expected.Bottom - actual.Bottom) <= tolerance;
    }

    private static string FormatRect(NativeRect? rectangle)
    {
        return rectangle is { } value
            ? $"{value.Left},{value.Top} {value.Width}x{value.Height}"
            : "<none>";
    }

    private static async Task<SplitterTransformEvidence>
        ExerciseDockSplittersAsync(
            Process app,
            IntPtr mainWindow,
            string appDirectory,
            IReadOnlyList<int> slotPids,
            int layoutKind,
            DockRatioEvidence initialRatios,
            TimeSpan timeout)
    {
        var evidence = new SplitterTransformEvidence
        {
            RootOrientation = layoutKind is 0 or 1
                ? "Columns"
                : "Rows",
            NestedOrientation = layoutKind is 0 or 1
                ? "Rows"
                : "Columns",
            Before = initialRatios,
            AutomationTransformPattern = true,
        };

        var splitters = FindAutomationDockSplitters(
            mainWindow,
            layoutKind);
        evidence.RootStart =
            NativePointEvidence.From(splitters.RootCenter);
        evidence.NestedStart =
            NativePointEvidence.From(splitters.NestedCenter);

        var rootDelta = layoutKind is 0 or 1
            ? new NativePoint(44, 0)
            : new NativePoint(0, 44);
        MoveAutomationSplitter(splitters.Root, rootDelta);
        evidence.TransformMoves++;
        var duringReversal = await WaitForDockRatiosAsync(
            app,
            mainWindow,
            slotPids,
            layoutKind,
            ratios =>
                Math.Abs(ratios.Root - initialRatios.Root) >= 0.025,
            timeout,
            "The root splitter did not move during the reversal probe.");
        evidence.DuringReversal = duringReversal.Ratios;
        MoveAutomationSplitter(
            splitters.Root,
            new NativePoint(-rootDelta.X, -rootDelta.Y));
        evidence.TransformMoves++;
        var afterReversal = await WaitForDockRatiosAsync(
            app,
            mainWindow,
            slotPids,
            layoutKind,
            ratios =>
                Math.Abs(ratios.Root - initialRatios.Root) <= 0.015 &&
                Math.Abs(ratios.Nested - initialRatios.Nested) <= 0.015,
            timeout,
            "Reversing the root splitter did not restore its geometry.");
        evidence.AfterReversal = afterReversal.Ratios;
        evidence.ReversalRestored = true;

        var workspacePath = Path.Combine(appDirectory, "nmtputty.json");
        await Task.Delay(TimeSpan.FromMilliseconds(750));
        var persistedAfterReversal =
            DockLayoutFactory.ReadRatios(
                (await new JsonWorkspaceStore(workspacePath).LoadAsync())
                    .DockLayout,
                layoutKind);
        var seededRatios = DockLayoutFactory.Ratios(layoutKind);
        ValidateRatio(
            persistedAfterReversal.Root,
            seededRatios.Root,
            0.002,
            "reversed root persistence");
        ValidateRatio(
            persistedAfterReversal.Nested,
            seededRatios.Nested,
            0.002,
            "reversed nested persistence");
        evidence.PersistedAfterReversal =
            persistedAfterReversal;

        splitters = FindAutomationDockSplitters(
            mainWindow,
            layoutKind);
        var rootCommitDelta = layoutKind is 0 or 1
            ? new NativePoint(68, 0)
            : new NativePoint(0, 68);
        MoveAutomationSplitter(splitters.Root, rootCommitDelta);
        evidence.TransformMoves++;
        var afterRoot = await WaitForDockRatiosAsync(
            app,
            mainWindow,
            slotPids,
            layoutKind,
            ratios =>
                ratios.Root - initialRatios.Root >= 0.04 &&
                Math.Abs(ratios.Nested - initialRatios.Nested) <= 0.025,
            timeout,
            "The committed root splitter gesture did not resize only " +
            "the root branch.");
        evidence.AfterRoot = afterRoot.Ratios;
        evidence.RootRenderedDelta =
            afterRoot.Ratios.Root - initialRatios.Root;

        splitters = FindAutomationDockSplitters(
            mainWindow,
            layoutKind);
        evidence.NestedStartAfterRoot =
            NativePointEvidence.From(splitters.NestedCenter);
        var nestedCommitDelta = layoutKind is 0 or 1
            ? new NativePoint(0, 52)
            : new NativePoint(52, 0);
        MoveAutomationSplitter(splitters.Nested, nestedCommitDelta);
        evidence.TransformMoves++;
        var afterNested = await WaitForDockRatiosAsync(
            app,
            mainWindow,
            slotPids,
            layoutKind,
            ratios =>
                Math.Abs(ratios.Root - afterRoot.Ratios.Root) <= 0.025 &&
                ratios.Nested - afterRoot.Ratios.Nested >= 0.04,
            timeout,
            "The committed nested splitter gesture did not resize only " +
            "the nested branch.");
        evidence.AfterNested = afterNested.Ratios;
        evidence.NestedRenderedDelta =
            afterNested.Ratios.Nested - afterRoot.Ratios.Nested;
        evidence.PersistedAfterNested =
            await WaitForPersistedDockRatiosAsync(
                workspacePath,
                layoutKind,
                afterNested.Ratios,
                timeout);
        return evidence;
    }

    private static async Task<DockRatioObservation> WaitForDockRatiosAsync(
        Process app,
        IntPtr mainWindow,
        IReadOnlyList<int> slotPids,
        int layoutKind,
        Func<DockRatioEvidence, bool> condition,
        TimeSpan timeout,
        string failureMessage)
    {
        var deadline = DateTime.UtcNow + timeout;
        DockRatioEvidence? last = null;
        while (DateTime.UtcNow < deadline)
        {
            if (app.HasExited)
            {
                throw new InvalidOperationException(
                    "The application exited during a splitter gesture.");
            }

            var windows = NativeMethods.FindHostedPuttyWindows(
                mainWindow,
                app.Id);
            if (windows.Length == SessionCount)
            {
                try
                {
                    last = ValidateRenderedLayout(
                        mainWindow,
                        windows,
                        slotPids,
                        layoutKind);
                    if (condition(last))
                    {
                        return new DockRatioObservation(windows, last);
                    }
                }
                catch (InvalidOperationException)
                {
                    // Native children can briefly cross an old/new layout
                    // boundary while WPF applies the GridSplitter delta.
                }
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            $"{failureMessage} Last ratios: " +
            $"{last?.Root:F4}/{last?.Nested:F4}.");
    }

    private static async Task<DockRatioEvidence>
        WaitForPersistedDockRatiosAsync(
            string workspacePath,
            int layoutKind,
            DockRatioEvidence renderedRatios,
            TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        DockRatioEvidence? last = null;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                last = DockLayoutFactory.ReadRatios(
                    (await new JsonWorkspaceStore(workspacePath).LoadAsync())
                        .DockLayout,
                    layoutKind);
                if (Math.Abs(last.Root - renderedRatios.Root) <= 0.025 &&
                    Math.Abs(last.Nested - renderedRatios.Nested) <= 0.025)
                {
                    return last;
                }
            }
            catch (IOException)
            {
                // An atomic workspace replacement may still be completing.
            }
            catch (JsonException)
            {
                // Retry if the filesystem briefly exposes an incomplete read.
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            "The splitter ratios were not persisted. Last ratios: " +
            $"{last?.Root:F4}/{last?.Nested:F4}.");
    }

    private static AutomationDockSplitters FindAutomationDockSplitters(
        IntPtr mainWindow,
        int layoutKind)
    {
        var root = AutomationElement.FromHandle(mainWindow);
        var splitters = root.FindAll(
            TreeScope.Descendants,
            new AndCondition(
                new PropertyCondition(
                    AutomationElement.NameProperty,
                    "Resize docked terminal panes"),
                new PropertyCondition(
                    AutomationElement.ClassNameProperty,
                    "GridSplitter")));
        if (splitters.Count != 2)
        {
            throw new InvalidOperationException(
                $"Expected two accessible dock splitters, found " +
                $"{splitters.Count}.");
        }

        AutomationElement? vertical = null;
        AutomationElement? horizontal = null;
        for (var index = 0; index < splitters.Count; index++)
        {
            var splitter = splitters[index];
            var bounds = splitter.Current.BoundingRectangle;
            if (bounds.Width <= 8 && bounds.Height > 8)
            {
                vertical = splitter;
            }
            else if (bounds.Height <= 8 && bounds.Width > 8)
            {
                horizontal = splitter;
            }
        }

        if (vertical is null || horizontal is null)
        {
            throw new InvalidOperationException(
                "The accessible dock splitters did not expose one vertical " +
                "and one horizontal five-pixel target.");
        }

        var rootSplitter = layoutKind is 0 or 1
            ? vertical
            : horizontal;
        var nestedSplitter = layoutKind is 0 or 1
            ? horizontal
            : vertical;
        return new AutomationDockSplitters(
            rootSplitter,
            nestedSplitter,
            Center(rootSplitter.Current.BoundingRectangle),
            Center(nestedSplitter.Current.BoundingRectangle));
    }

    private static NativePoint Center(System.Windows.Rect rectangle)
    {
        return new NativePoint(
            checked((int)Math.Round(
                rectangle.X + (rectangle.Width / 2))),
            checked((int)Math.Round(
                rectangle.Y + (rectangle.Height / 2))));
    }

    private static void MoveAutomationSplitter(
        AutomationElement splitter,
        NativePoint delta)
    {
        if (!splitter.TryGetCurrentPattern(
                TransformPattern.Pattern,
                out var patternObject) ||
            patternObject is not TransformPattern pattern ||
            !pattern.Current.CanMove)
        {
            throw new InvalidOperationException(
                "The GridSplitter does not expose a movable Transform pattern.");
        }

        pattern.Move(delta.X, delta.Y);
    }

    private static async Task<TiledSplitterTransformEvidence>
        ExerciseTiledSplitterTransformAsync(
            Process app,
            IntPtr mainWindow,
            string workspacePath,
            IReadOnlyList<int> slotPids,
            TerminalLayoutMode layout,
            TimeSpan timeout)
    {
        var splitterName = layout switch
        {
            TerminalLayoutMode.Columns =>
                "Resize terminal columns 1 and 2",
            TerminalLayoutMode.Rows =>
                "Resize terminal rows 1 and 2",
            _ => throw new ArgumentOutOfRangeException(nameof(layout)),
        };
        await WaitForWorkspaceLayoutAsync(
            workspacePath,
            layout,
            timeout);
        var beforeWindows = await WaitForVisibleTiledWindowsAsync(
            app,
            mainWindow,
            slotPids,
            timeout);
        var splitter = await WaitForAutomationElementAsync(
            mainWindow,
            splitterName,
            ControlType.Thumb,
            timeout);
        var beforeBounds = splitter.Current.BoundingRectangle;
        var delta = layout == TerminalLayoutMode.Columns
            ? new NativePoint(48, 0)
            : new NativePoint(0, 48);
        MoveAutomationSplitter(splitter, delta);

        var afterSplitter = await WaitForAutomationElementAsync(
            mainWindow,
            splitterName,
            ControlType.Thumb,
            timeout,
            element =>
            {
                var bounds = element.Current.BoundingRectangle;
                return layout == TerminalLayoutMode.Columns
                    ? bounds.X - beforeBounds.X >= 35
                    : bounds.Y - beforeBounds.Y >= 35;
            });
        var afterBounds = afterSplitter.Current.BoundingRectangle;
        var weights = await WaitForPersistedPaneWeightsAsync(
            workspacePath,
            layout,
            timeout);
        var afterWindows = await WaitForVisibleTiledWindowsAsync(
            app,
            mainWindow,
            slotPids,
            timeout);
        var beforeHandles = beforeWindows
            .Select(window => window.Handle)
            .OrderBy(handle => handle.ToInt64())
            .ToArray();
        var afterHandles = afterWindows
            .Select(window => window.Handle)
            .OrderBy(handle => handle.ToInt64())
            .ToArray();
        if (!beforeHandles.SequenceEqual(afterHandles))
        {
            throw new InvalidOperationException(
                $"{layout} splitter resizing replaced a hosted PuTTY HWND.");
        }

        return new TiledSplitterTransformEvidence
        {
            Layout = layout.ToString(),
            SplitterName = splitterName,
            Before = NativePointEvidence.From(Center(beforeBounds)),
            After = NativePointEvidence.From(Center(afterBounds)),
            PersistedWeights = weights,
            HostedWindowHandles = afterHandles
                .Select(NativeMethods.FormatHandle)
                .ToArray(),
        };
    }

    private static async Task<AutomationElement>
        WaitForAutomationElementAsync(
            IntPtr mainWindow,
            string name,
            ControlType controlType,
            TimeSpan timeout,
            Func<AutomationElement, bool>? additionalCondition = null)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                var root = AutomationElement.FromHandle(mainWindow);
                var matches = root.FindAll(
                    TreeScope.Descendants,
                    new AndCondition(
                        new PropertyCondition(
                            AutomationElement.NameProperty,
                            name),
                        new PropertyCondition(
                            AutomationElement.ControlTypeProperty,
                            controlType)));
                for (var index = 0; index < matches.Count; index++)
                {
                    var match = matches[index];
                    if (additionalCondition?.Invoke(match) ?? true)
                    {
                        return match;
                    }
                }
            }
            catch (ElementNotAvailableException)
            {
                // The menu or splitter was being rebuilt; retry its new peer.
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            $"The accessible element '{name}' did not appear.");
    }


    private static async Task WaitForWorkspaceLayoutAsync(
        string workspacePath,
        TerminalLayoutMode expected,
        TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                var document = await new JsonWorkspaceStore(workspacePath)
                    .LoadAsync();
                if (document.Settings.TerminalLayout == expected)
                {
                    return;
                }
            }
            catch (IOException)
            {
                // Retry an atomic workspace replacement.
            }
            catch (JsonException)
            {
                // Retry an incomplete read.
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            $"The workspace did not persist {expected} layout mode.");
    }

    private static async Task<double[]> WaitForPersistedPaneWeightsAsync(
        string workspacePath,
        TerminalLayoutMode layout,
        TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                var document = await new JsonWorkspaceStore(workspacePath)
                    .LoadAsync();
                if (document.Settings.TerminalPaneLayouts.TryGetValue(
                        layout,
                        out var paneLayout))
                {
                    var weights = layout == TerminalLayoutMode.Columns
                        ? paneLayout.ColumnWeights
                        : paneLayout.RowWeights;
                    if (weights.Count == SessionCount &&
                        weights.All(weight => weight > 0) &&
                        Math.Abs(weights.Sum() - 1) <= 0.0001 &&
                        Math.Abs(weights[0] - weights[1]) >= 0.02)
                    {
                        return [.. weights];
                    }
                }
            }
            catch (IOException)
            {
                // Retry an atomic workspace replacement.
            }
            catch (JsonException)
            {
                // Retry an incomplete read.
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            $"{layout} pane weights were not persisted.");
    }

    private static async Task<NativeWindowSnapshot[]>
        WaitForVisibleTiledWindowsAsync(
            Process app,
            IntPtr mainWindow,
            IReadOnlyList<int> slotPids,
            TimeSpan timeout)
    {
        var windows = await WaitForHostedPuttyAsync(
            app,
            mainWindow,
            SessionCount,
            timeout,
            candidates =>
                candidates.All(window => window.Visible) &&
                slotPids.All(processId =>
                    candidates.Any(window =>
                        window.ProcessId == processId)));
        for (var first = 0; first < windows.Length; first++)
        {
            for (var second = first + 1;
                 second < windows.Length;
                 second++)
            {
                if (windows[first].ClientBounds.IntersectionArea(
                        windows[second].ClientBounds) != 0)
                {
                    throw new InvalidOperationException(
                        "Tiled terminal panes overlap.");
                }
            }
        }

        return windows;
    }

    private static async Task<NativeWindowSnapshot[]> WaitForHostedPuttyAsync(
        Process app,
        IntPtr mainWindow,
        int expectedCount,
        TimeSpan timeout,
        Func<NativeWindowSnapshot[], bool>? additionalCondition = null)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (app.HasExited)
            {
                throw new InvalidOperationException(
                    "The application exited while waiting for embedded PuTTY.");
            }

            var windows = NativeMethods.FindHostedPuttyWindows(
                mainWindow,
                app.Id);
            if (windows.Length == expectedCount &&
                (additionalCondition?.Invoke(windows) ?? true))
            {
                return windows;
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            $"Expected {expectedCount} embedded PuTTY windows.");
    }

    private static async Task<NativeWindowSnapshot[]> WaitForRenderedLayoutAsync(
        Process app,
        IntPtr mainWindow,
        IReadOnlyList<int> slotPids,
        int layoutKind,
        TimeSpan timeout,
        DockRatioEvidence expectedRatios)
    {
        var deadline = DateTime.UtcNow + timeout;
        string? lastFailure = null;
        while (DateTime.UtcNow < deadline)
        {
            if (app.HasExited)
            {
                throw new InvalidOperationException(
                    "The application exited while waiting for its dock layout.");
            }

            var windows = NativeMethods.FindHostedPuttyWindows(
                mainWindow,
                app.Id);
            if (windows.Length == SessionCount)
            {
                try
                {
                    ValidateRenderedLayout(
                        mainWindow,
                        windows,
                        slotPids,
                        layoutKind,
                        expectedRatios);
                    return windows;
                }
                catch (InvalidOperationException exception)
                {
                    lastFailure = exception.Message;
                }
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            "The persisted dock geometry was not rendered. " + lastFailure);
    }

    private static DockRatioEvidence ValidateRenderedLayout(
        IntPtr mainWindow,
        IReadOnlyList<NativeWindowSnapshot> windows,
        IReadOnlyList<int> slotPids,
        int layoutKind,
        DockRatioEvidence? expectedRatios = null)
    {
        if (windows.Count != SessionCount ||
            slotPids.Count != SessionCount)
        {
            throw new InvalidOperationException(
                "Rendered layout validation requires three sessions.");
        }

        var main = NativeMethods.DescribeWindow(mainWindow);
        var byPid = windows.ToDictionary(window => window.ProcessId);
        var slots = slotPids.Select(processId =>
            byPid.TryGetValue(processId, out var window)
                ? window
                : throw new InvalidOperationException(
                    "A session slot lost its hosted PuTTY window."))
            .ToArray();
        foreach (var window in slots)
        {
            if (!window.Visible ||
                (window.Style & NativeMethods.WsChild) != 0 ||
                window.Root != mainWindow ||
                window.ClientBounds.Width < 100 ||
                window.ClientBounds.Height < 80 ||
                !main.ClientBounds.Contains(window.ClientBounds))
            {
                throw new InvalidOperationException(
                    "An embedded PuTTY window has invalid style, root, " +
                    "visibility, or rendered bounds.");
            }
        }

        for (var first = 0; first < slots.Length; first++)
        {
            for (var second = first + 1; second < slots.Length; second++)
            {
                if (slots[first].ClientBounds.IntersectionArea(
                        slots[second].ClientBounds) != 0)
                {
                    throw new InvalidOperationException(
                        "Rendered PuTTY panes overlap.");
                }
            }
        }

        var firstRect = slots[0].ClientBounds;
        var secondRect = slots[1].ClientBounds;
        var thirdRect = slots[2].ClientBounds;
        const int edgeTolerance = 4;
        var valid = layoutKind switch
        {
            0 =>
                firstRect.Right <= secondRect.Left + edgeTolerance &&
                firstRect.Right <= thirdRect.Left + edgeTolerance &&
                secondRect.Bottom <= thirdRect.Top + edgeTolerance,
            1 =>
                firstRect.Left >= secondRect.Right - edgeTolerance &&
                firstRect.Left >= thirdRect.Right - edgeTolerance &&
                secondRect.Bottom <= thirdRect.Top + edgeTolerance,
            2 =>
                firstRect.Bottom <= secondRect.Top + edgeTolerance &&
                firstRect.Bottom <= thirdRect.Top + edgeTolerance &&
                secondRect.Right <= thirdRect.Left + edgeTolerance,
            3 =>
                firstRect.Top >= secondRect.Bottom - edgeTolerance &&
                firstRect.Top >= thirdRect.Bottom - edgeTolerance &&
                secondRect.Right <= thirdRect.Left + edgeTolerance,
            _ => throw new ArgumentOutOfRangeException(nameof(layoutKind)),
        };
        if (!valid)
        {
            throw new InvalidOperationException(
                $"The rendered geometry does not match " +
                $"{DockLayoutFactory.Name(layoutKind)}.");
        }

        var renderedRatios = layoutKind switch
        {
            0 => new DockRatioEvidence(
                Share(firstRect.Width, Mean(secondRect.Width, thirdRect.Width)),
                Share(secondRect.Height, thirdRect.Height)),
            1 => new DockRatioEvidence(
                Share(Mean(secondRect.Width, thirdRect.Width), firstRect.Width),
                Share(secondRect.Height, thirdRect.Height)),
            2 => new DockRatioEvidence(
                Share(firstRect.Height, Mean(secondRect.Height, thirdRect.Height)),
                Share(secondRect.Width, thirdRect.Width)),
            3 => new DockRatioEvidence(
                Share(Mean(secondRect.Height, thirdRect.Height), firstRect.Height),
                Share(secondRect.Width, thirdRect.Width)),
            _ => throw new ArgumentOutOfRangeException(nameof(layoutKind)),
        };
        if (expectedRatios is not null)
        {
            ValidateRatio(
                renderedRatios.Root,
                expectedRatios.Root,
                0.04,
                "rendered root");
            ValidateRatio(
                renderedRatios.Nested,
                expectedRatios.Nested,
                0.04,
                "rendered nested");
        }

        return renderedRatios;
    }

    private static double Mean(int first, int second)
    {
        return (first + second) / 2.0;
    }

    private static double Share(double first, double second)
    {
        var total = first + second;
        if (total <= 0)
        {
            throw new InvalidOperationException(
                "Rendered dock branches have no measurable extent.");
        }

        return first / total;
    }

    private static void ValidateRatio(
        double actual,
        double expected,
        double tolerance,
        string description)
    {
        if (!double.IsFinite(actual) ||
            Math.Abs(actual - expected) > tolerance)
        {
            throw new InvalidOperationException(
                $"The {description} ratio was {actual:F4}; expected " +
                $"{expected:F4} ± {tolerance:F4}.");
        }
    }

    private static int CyclesForRun(
        int totalCycles,
        int totalRuns,
        int zeroBasedRun)
    {
        return (totalCycles / totalRuns) +
               (zeroBasedRun < totalCycles % totalRuns ? 1 : 0);
    }

    private static NativeWindowSnapshot RequireSingleWindow(
        IReadOnlyList<NativeWindowSnapshot> windows,
        Func<NativeWindowSnapshot, bool> predicate,
        string description)
    {
        var matches = windows.Where(predicate).ToArray();
        if (matches.Length == 1)
        {
            return matches[0];
        }

        throw new InvalidOperationException(
            $"Expected one {description}, found {matches.Length}. " +
            $"Observed PuTTY PIDs: " +
            $"{string.Join(", ", windows.Select(window => window.ProcessId))}.");
    }

    private static int ParseFixtureConnectionIndex(string windowTitle)
    {
        const string prefix = "NMT Acceptance Terminal ";
        if (windowTitle.StartsWith(prefix, StringComparison.Ordinal) &&
            int.TryParse(
                windowTitle.AsSpan(prefix.Length),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var connectionIndex) &&
            connectionIndex > 0)
        {
            return connectionIndex;
        }

        throw new InvalidOperationException(
            $"Unexpected acceptance-fixture window title: '{windowTitle}'.");
    }

    private static async Task WaitForConditionAsync(
        Func<bool> condition,
        TimeSpan timeout,
        string failure)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(failure);
    }

    private static async Task<bool> WaitForExitAsync(
        Process process,
        TimeSpan timeout)
    {
        if (process.HasExited)
        {
            return true;
        }

        using var cancellation = new CancellationTokenSource(timeout);
        try
        {
            await process.WaitForExitAsync(cancellation.Token);
            return true;
        }
        catch (OperationCanceledException)
        {
            return process.HasExited;
        }
    }

    private static void KillOwnedProcess(
        ProcessIdentity identity,
        bool entireProcessTree)
    {
        if (!ProcessIdentity.TryOpenSame(identity, out var process))
        {
            return;
        }

        using (process)
        {
            try
            {
                process.Kill(entireProcessTree);
                process.WaitForExit(10_000);
            }
            catch (InvalidOperationException) when (process.HasExited)
            {
                // It exited between identity validation and termination.
            }
        }
    }

    private static ProcessMetrics CaptureMetrics(Process process)
    {
        process.Refresh();
        return new ProcessMetrics
        {
            Handles = process.HandleCount,
            Threads = process.Threads.Count,
            UserObjects = NativeMethods.GetGuiResources(
                process.Handle,
                NativeMethods.GrUserObjects),
            GdiObjects = NativeMethods.GetGuiResources(
                process.Handle,
                NativeMethods.GrGdiObjects),
        };
    }

    private static ProcessMetrics CaptureCurrentProcessMetrics()
    {
        using var process = Process.GetCurrentProcess();
        return CaptureMetrics(process);
    }

    private static void AssertBoundedMetricDrift(
        ProcessMetrics baseline,
        ProcessMetrics final,
        IReadOnlyList<ReconnectEvidence> reconnects)
    {
        var settledHandles = reconnects
            .Skip(Math.Min(2, reconnects.Count))
            .Select(reconnect => reconnect.MetricsAfter.Handles)
            .ToArray();
        var settledHandleDrift = settledHandles.Length == 0
            ? 0
            : settledHandles[^1] - settledHandles[0];
        if (final.Handles - baseline.Handles > 8 ||
            final.Threads - baseline.Threads > 2 ||
            final.UserObjects - baseline.UserObjects > 4 ||
            final.GdiObjects - baseline.GdiObjects > 4 ||
            settledHandleDrift > 2)
        {
            throw new InvalidOperationException(
                "Application resource metrics exceeded the bounded reconnect " +
                "drift allowance.");
        }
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

    private static async Task<string> ComputeSha256Async(string path)
    {
        await using var stream = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(stream);
        return Convert.ToHexString(hash);
    }
}

internal sealed record SoakOptions(
    string PackageDirectory,
    string PuttyPath,
    string FixturePath,
    string? FailureFixturePath,
    string OutputDirectory,
    int LayoutCycles,
    int ReconnectCycles,
    bool RatioRestarts,
    bool SplitterTransform,
    bool MultiMonitorPlacement,
    bool TreeMove,
    bool ThemeRestart,
    bool TabClose,
    bool TabTones,
    bool PuttyConfiguration,
    bool TerminalSettings,
    bool ResetLayout,
    bool HotkeyFocus,
    bool ProfileCrud,
    bool CommandPalette,
    bool ToolbarActions,
    bool ConnectionSources,
    bool QuickConnect,
    bool TabRename,
    bool SessionRestore,
    bool AutomationDelivery,
    bool DirectiveDeliveryOnly,
    bool OwnershipQuit,
    bool RetryExhaustion)
{
    public const string Usage =
        "Usage: NmTputty.IsolatedDesktopSoak " +
        "--package <portable-directory> --putty <putty.exe> " +
        "--fixture <NmTputty.NativeAcceptanceFixture.exe> " +
        "[--failure-fixture <NmTputty.NativeHostFailureFixture.exe>] " +
        "--output <empty-directory> [--layout-cycles 4] " +
        "[--reconnect-cycles 12] [--ratio-restarts] " +
        "[--splitter-transform] [--multi-monitor-placement] [--tree-move] " +
        "[--theme-restart] [--tab-close] [--tab-tones] " +
        "[--putty-configuration] [--terminal-settings] " +
        "[--reset-layout] [--hotkey-focus] [--profile-crud] " +
        "[--command-palette] [--toolbar-actions] [--connection-sources] " +
        "[--quick-connect] [--tab-rename] " +
        "[--session-restore] [--automation-delivery] " +
        "[--directive-delivery-only] [--ownership-quit] " +
        "[--retry-exhaustion]";

    public static SoakOptions Parse(string[] args)
    {
        string? package = null;
        string? putty = null;
        string? fixture = null;
        string? failureFixture = null;
        string? output = null;
        var layoutCycles = 4;
        var reconnectCycles = 12;
        var ratioRestarts = false;
        var splitterTransform = false;
        var multiMonitorPlacement = false;
        var treeMove = false;
        var themeRestart = false;
        var tabClose = false;
        var tabTones = false;
        var puttyConfiguration = false;
        var terminalSettings = false;
        var resetLayout = false;
        var hotkeyFocus = false;
        var profileCrud = false;
        var commandPalette = false;
        var toolbarActions = false;
        var connectionSources = false;
        var quickConnect = false;
        var tabRename = false;
        var sessionRestore = false;
        var automationDelivery = false;
        var directiveDeliveryOnly = false;
        var ownershipQuit = false;
        var retryExhaustion = false;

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
                case "--failure-fixture" when value is not null:
                    failureFixture = Path.GetFullPath(value);
                    index++;
                    break;
                case "--output" when value is not null:
                    output = Path.GetFullPath(value);
                    index++;
                    break;
                case "--layout-cycles" when
                    int.TryParse(
                        value,
                        NumberStyles.None,
                        CultureInfo.InvariantCulture,
                        out var parsedLayouts) &&
                    parsedLayouts is >= 0 and <= 32:
                    layoutCycles = parsedLayouts;
                    index++;
                    break;
                case "--reconnect-cycles" when
                    int.TryParse(
                        value,
                        NumberStyles.None,
                        CultureInfo.InvariantCulture,
                        out var parsedReconnects) &&
                    parsedReconnects is >= 0 and <= 64:
                    reconnectCycles = parsedReconnects;
                    index++;
                    break;
                case "--ratio-restarts":
                    ratioRestarts = true;
                    break;
                case "--splitter-transform":
                    splitterTransform = true;
                    break;
                case "--multi-monitor-placement":
                    multiMonitorPlacement = true;
                    break;
                case "--tree-move":
                    treeMove = true;
                    break;
                case "--theme-restart":
                    themeRestart = true;
                    break;
                case "--tab-close":
                    tabClose = true;
                    break;
                case "--tab-tones":
                    tabTones = true;
                    break;
                case "--putty-configuration":
                    puttyConfiguration = true;
                    break;
                case "--terminal-settings":
                    terminalSettings = true;
                    break;
                case "--reset-layout":
                    resetLayout = true;
                    break;
                case "--hotkey-focus":
                    hotkeyFocus = true;
                    break;
                case "--profile-crud":
                    profileCrud = true;
                    break;
                case "--command-palette":
                    commandPalette = true;
                    break;
                case "--toolbar-actions":
                    toolbarActions = true;
                    break;
                case "--connection-sources":
                    connectionSources = true;
                    break;
                case "--quick-connect":
                    quickConnect = true;
                    break;
                case "--tab-rename":
                    tabRename = true;
                    break;
                case "--session-restore":
                    sessionRestore = true;
                    break;
                case "--automation-delivery":
                    automationDelivery = true;
                    break;
                case "--directive-delivery-only":
                    automationDelivery = true;
                    directiveDeliveryOnly = true;
                    break;
                case "--ownership-quit":
                    ownershipQuit = true;
                    break;
                case "--retry-exhaustion":
                    retryExhaustion = true;
                    break;
                default:
                    throw new ArgumentException(
                        $"Unknown or invalid argument: {args[index]}");
            }
        }

        if (package is null ||
            putty is null ||
            fixture is null ||
            output is null)
        {
            throw new ArgumentException("Four path arguments are required.");
        }

        if (!Directory.Exists(package))
        {
            throw new DirectoryNotFoundException(
                $"Portable package directory not found: {package}");
        }

        if (retryExhaustion && failureFixture is null)
        {
            throw new ArgumentException(
                "Retry exhaustion requires --failure-fixture.");
        }

        var totalConnections =
            (layoutCycles * ProgramSessionCount) +
            reconnectCycles +
            (splitterTransform ? 2 * ProgramSessionCount : 0) +
            (tabClose ? 5 : 0) +
            (tabTones ? 2 : 0) +
            (terminalSettings ? 2 : 0) +
            (resetLayout ? 14 : 0) +
            (hotkeyFocus ? 4 : 0) +
            (quickConnect ? 2 : 0) +
            (tabRename ? 4 : 0) +
            (sessionRestore ? 6 : 0) +
            (automationDelivery ? 2 : 0) +
            (ownershipQuit ? 4 : 0);
        if (ratioRestarts && splitterTransform)
        {
            throw new ArgumentException(
                "Ratio-restart and splitter-transform modes are separate " +
                "acceptance runs.");
        }

        if (layoutCycles == 0 && reconnectCycles != 0)
        {
            throw new ArgumentException(
                "Reconnect cycles require at least one layout cycle.");
        }

        if ((ratioRestarts || splitterTransform) &&
            (layoutCycles < 8 || layoutCycles % 8 != 0))
        {
            throw new ArgumentOutOfRangeException(
                nameof(args),
                "Restart modes require a layout-cycle count divisible by 8 " +
                "so every edge has an initial run and a restart.");
        }

        if (totalConnections > 128)
        {
            throw new ArgumentOutOfRangeException(
                nameof(args),
                "The requested run exceeds the fixture's 128-connection bound.");
        }

        return new SoakOptions(
            package,
            putty,
            fixture,
            failureFixture,
            output,
            layoutCycles,
            reconnectCycles,
            ratioRestarts,
            splitterTransform,
            multiMonitorPlacement,
            treeMove,
            themeRestart,
            tabClose,
            tabTones,
            puttyConfiguration,
            terminalSettings,
            resetLayout,
            hotkeyFocus,
            profileCrud,
            commandPalette,
            toolbarActions,
            connectionSources,
            quickConnect,
            tabRename,
            sessionRestore,
            automationDelivery,
            directiveDeliveryOnly,
            ownershipQuit,
            retryExhaustion);
    }

    private const int ProgramSessionCount = 3;
}

internal static class DockLayoutFactory
{
    public const int LayoutCount = 4;

    public static string Name(int layoutKind)
    {
        return layoutKind switch
        {
            0 => "left-with-right-rows",
            1 => "right-with-left-rows",
            2 => "top-with-bottom-columns",
            3 => "bottom-with-top-columns",
            _ => throw new ArgumentOutOfRangeException(nameof(layoutKind)),
        };
    }

    public static TerminalDockLayoutNode Create(
        int layoutKind,
        IReadOnlyList<Guid> sessionIds)
    {
        if (sessionIds.Count != 3)
        {
            throw new ArgumentException(
                "Three sessions are required.",
                nameof(sessionIds));
        }

        var session0 = TerminalDockLayoutNode.Leaf(sessionIds[0]);
        var session1 = TerminalDockLayoutNode.Leaf(sessionIds[1]);
        var session2 = TerminalDockLayoutNode.Leaf(sessionIds[2]);
        var ratios = Ratios(layoutKind);
        return layoutKind switch
        {
            0 => Split(
                TerminalSplitOrientation.Columns,
                session0,
                Split(
                    TerminalSplitOrientation.Rows,
                    session1,
                    session2,
                    ratios.Nested),
                ratios.Root),
            1 => Split(
                TerminalSplitOrientation.Columns,
                Split(
                    TerminalSplitOrientation.Rows,
                    session1,
                    session2,
                    ratios.Nested),
                session0,
                ratios.Root),
            2 => Split(
                TerminalSplitOrientation.Rows,
                session0,
                Split(
                    TerminalSplitOrientation.Columns,
                    session1,
                    session2,
                    ratios.Nested),
                ratios.Root),
            3 => Split(
                TerminalSplitOrientation.Rows,
                Split(
                    TerminalSplitOrientation.Columns,
                    session1,
                    session2,
                    ratios.Nested),
                session0,
                ratios.Root),
            _ => throw new ArgumentOutOfRangeException(nameof(layoutKind)),
        };
    }

    public static DockRatioEvidence Ratios(int layoutKind)
    {
        return layoutKind switch
        {
            0 => new DockRatioEvidence(0.34, 0.68),
            1 => new DockRatioEvidence(0.66, 0.32),
            2 => new DockRatioEvidence(0.38, 0.64),
            3 => new DockRatioEvidence(0.62, 0.36),
            _ => throw new ArgumentOutOfRangeException(nameof(layoutKind)),
        };
    }

    public static DockRatioEvidence ReadRatios(
        TerminalDockLayoutNode? root,
        int layoutKind)
    {
        if (root is null ||
            root.SessionId is not null ||
            root.First is null ||
            root.Second is null)
        {
            throw new InvalidOperationException(
                "The persisted dock layout has no root split.");
        }

        var nested = layoutKind is 0 or 2
            ? root.Second
            : root.First;
        if (nested.SessionId is not null ||
            nested.First is null ||
            nested.Second is null)
        {
            throw new InvalidOperationException(
                "The persisted dock layout has no nested split.");
        }

        return new DockRatioEvidence(root.Ratio, nested.Ratio);
    }

    private static TerminalDockLayoutNode Split(
        TerminalSplitOrientation orientation,
        TerminalDockLayoutNode first,
        TerminalDockLayoutNode second,
        double ratio)
    {
        return new TerminalDockLayoutNode
        {
            Orientation = orientation,
            Ratio = ratio,
            First = first,
            Second = second,
        };
    }
}

internal sealed class SoakSummary
{
    public string AcceptanceCase { get; set; } = string.Empty;

    public string Feature { get; set; } = string.Empty;

    public bool Passed { get; set; }

    public string? Failure { get; set; }

    public string? FailureDetail { get; set; }

    public DateTime StartedUtc { get; set; }

    public DateTime CompletedUtc { get; set; }

    public string DesktopName { get; set; } = string.Empty;

    public int LayoutCycles { get; set; }

    public int ReconnectCycles { get; set; }

    public int CompletedReconnectCycles { get; set; }

    public bool RatioRestarts { get; set; }

    public bool SplitterTransform { get; set; }

    public bool MultiMonitorPlacement { get; set; }

    public bool TreeMove { get; set; }

    public bool ThemeRestart { get; set; }

    public bool TabClose { get; set; }

    public bool TabTones { get; set; }

    public bool PuttyConfiguration { get; set; }

    public bool TerminalSettings { get; set; }

    public bool ResetLayout { get; set; }

    public bool HotkeyFocus { get; set; }

    public bool ProfileCrud { get; set; }

    public bool CommandPalette { get; set; }

    public bool ToolbarActions { get; set; }

    public bool ConnectionSources { get; set; }

    public bool QuickConnect { get; set; }

    public bool TabRename { get; set; }

    public bool SessionRestore { get; set; }

    public bool AutomationDelivery { get; set; }

    public bool DirectiveDeliveryOnly { get; set; }

    public bool OwnershipQuit { get; set; }

    public bool RetryExhaustion { get; set; }

    public bool GlobalInputUsed { get; set; }

    public bool ForegroundActivationUsed { get; set; }

    public bool DesktopSwitchUsed { get; set; }

    public bool ControllerMetricsAreInformational { get; set; }

    public int? DesktopCloseError { get; set; }

    public int[] PreExistingPuttyProcessIds { get; set; } = [];

    public int[] PreExistingNmtProcessIds { get; set; } = [];

    public int[] PuttyProcessIdsAfter { get; set; } = [];

    public int[] NmtProcessIdsAfter { get; set; } = [];

    public int[] NewPuttyProcessIdsAfter { get; set; } = [];

    public int[] NewNmtProcessIdsAfter { get; set; } = [];

    public ProcessMetrics HarnessMetricsBefore { get; set; } = new();

    public ProcessMetrics HarnessMetricsAfter { get; set; } = new();

    public PackageEvidence Package { get; set; } = new();

    public PuttyEvidence Putty { get; set; } = new();

    public EnvironmentEvidence Environment { get; set; } = new();

    public FixtureEvidence Fixture { get; set; } = new();

    public List<LayoutRunEvidence> LayoutRuns { get; } = [];

    public List<TiledLayoutRunEvidence> TiledLayoutRuns { get; } = [];

    public MultiMonitorPlacementEvidence? WindowPlacement { get; set; }

    public TreeMoveEvidence? TreeMoveEvidence { get; set; }

    public ThemeRestartEvidence? ThemeRestartEvidence { get; set; }

    public TabCloseEvidence? TabCloseEvidence { get; set; }

    public TabToneEvidence? TabToneEvidence { get; set; }

    public PuttyConfigurationEvidence? PuttyConfigurationEvidence
    {
        get;
        set;
    }

    public TerminalSettingsEvidence? TerminalSettingsEvidence
    {
        get;
        set;
    }

    public ResetLayoutEvidence? ResetLayoutEvidence { get; set; }

    public HotkeyFocusEvidence? HotkeyFocusEvidence { get; set; }

    public ProfileCrudEvidence? ProfileCrudEvidence { get; set; }

    public CommandPaletteEvidence? CommandPaletteEvidence { get; set; }

    public ToolbarActionsEvidence? ToolbarActionsEvidence { get; set; }

    public ConnectionSourcesEvidence? ConnectionSourcesEvidence { get; set; }

    public QuickConnectEvidence? QuickConnectEvidence { get; set; }

    public TabRenameEvidence? TabRenameEvidence { get; set; }

    public SessionRestoreEvidence? SessionRestoreEvidence { get; set; }

    public AutomationDeliveryEvidence? AutomationDeliveryEvidence
    {
        get;
        set;
    }

    public OwnershipQuitEvidence? OwnershipQuitEvidence
    {
        get;
        set;
    }

    public RetryExhaustionEvidence? RetryExhaustionEvidence
    {
        get;
        set;
    }
}

internal sealed class PackageEvidence
{
    public string Version { get; set; } = string.Empty;

    public long ExecutableLength { get; set; }

    public string ExecutableSha256 { get; set; } = string.Empty;

    public string[] Inventory { get; set; } = [];
}

internal sealed class PuttyEvidence
{
    public long ExecutableLength { get; set; }

    public string ExecutableSha256 { get; set; } = string.Empty;

    public string FileVersion { get; set; } = string.Empty;

    public string ProductVersion { get; set; } = string.Empty;
}

internal sealed class EnvironmentEvidence
{
    public string OperatingSystem { get; set; } = string.Empty;

    public string OperatingSystemArchitecture { get; set; } = string.Empty;

    public string ProcessArchitecture { get; set; } = string.Empty;

    public string Framework { get; set; } = string.Empty;
}

internal sealed class FixtureEvidence
{
    public int ProcessId { get; set; }

    public int Port { get; set; }

    public int ExpectedConnections { get; set; }

    public int? ExitCode { get; set; }

    public string StandardOutput { get; set; } = string.Empty;

    public string StandardError { get; set; } = string.Empty;
}

internal sealed class LayoutRunEvidence
{
    public int Index { get; set; }

    public string Layout { get; set; } = string.Empty;

    public bool IsRestart { get; set; }

    public double ExpectedRootRatio { get; set; }

    public double ExpectedNestedRatio { get; set; }

    public DockRatioEvidence RenderedRatios { get; set; } = new();

    public DockRatioEvidence PersistedRatios { get; set; } = new();

    public SplitterTransformEvidence? SplitterTransform { get; set; }

    public int ApplicationProcessId { get; set; }

    public bool FoundOnIsolatedDesktop { get; set; }

    public bool FoundOnHarnessDesktop { get; set; }

    public NativeWindowEvidence MainWindow { get; set; } = new();

    public NativeWindowEvidence[] InitialHostedWindows { get; set; } = [];

    public ProcessMetrics MetricsAfterInitialRender { get; set; } = new();

    public ProcessMetrics? MetricsAfterSplitterTransform { get; set; }

    public ProcessMetrics MetricsBeforeClose { get; set; } = new();

    public bool ApplicationExitedNormally { get; set; }

    public int? ApplicationExitCode { get; set; }

    public int FinalHostedWindowsInvalidated { get; set; }

    public List<ReconnectEvidence> Reconnects { get; } = [];
}

internal sealed record DockRatioEvidence(
    double Root = 0,
    double Nested = 0);

internal sealed class SplitterTransformEvidence
{
    public string RootOrientation { get; set; } = string.Empty;

    public string NestedOrientation { get; set; } = string.Empty;

    public bool AutomationTransformPattern { get; set; }

    public int TransformMoves { get; set; }

    public bool ReversalRestored { get; set; }

    public NativePointEvidence RootStart { get; set; } = new();

    public NativePointEvidence NestedStart { get; set; } = new();

    public NativePointEvidence NestedStartAfterRoot { get; set; } = new();

    public DockRatioEvidence Before { get; set; } = new();

    public DockRatioEvidence DuringReversal { get; set; } = new();

    public DockRatioEvidence AfterReversal { get; set; } = new();

    public DockRatioEvidence PersistedAfterReversal { get; set; } = new();

    public DockRatioEvidence AfterRoot { get; set; } = new();

    public DockRatioEvidence AfterNested { get; set; } = new();

    public DockRatioEvidence PersistedAfterNested { get; set; } = new();

    public double RootRenderedDelta { get; set; }

    public double NestedRenderedDelta { get; set; }
}

internal sealed class TiledSplitterTransformEvidence
{
    public string Layout { get; set; } = string.Empty;

    public string SplitterName { get; set; } = string.Empty;

    public NativePointEvidence Before { get; set; } = new();

    public NativePointEvidence After { get; set; } = new();

    public double[] PersistedWeights { get; set; } = [];

    public string[] HostedWindowHandles { get; set; } = [];
}

internal sealed class TiledLayoutRunEvidence
{
    public string Layout { get; set; } = string.Empty;

    public int ApplicationProcessId { get; set; }

    public bool FoundOnIsolatedDesktop { get; set; }

    public NativeWindowEvidence MainWindow { get; set; } = new();

    public NativeWindowEvidence[] InitialHostedWindows { get; set; } = [];

    public TiledSplitterTransformEvidence Transform { get; set; } = new();

    public bool ApplicationExitedNormally { get; set; }

    public int? ApplicationExitCode { get; set; }

    public int FinalHostedWindowsInvalidated { get; set; }
}

internal sealed class TreeMoveEvidence
{
    public Guid ProfileId { get; set; }

    public Guid MovingFolderId { get; set; }

    public Guid TargetFolderId { get; set; }

    public Guid NestedTargetFolderId { get; set; }

    public string[] ProfileDestinations { get; set; } = [];

    public string[] FolderDestinations { get; set; } = [];

    public string[] RestartDestinations { get; set; } = [];

    public Guid? PersistedProfileFolderId { get; set; }

    public Guid? PersistedMovingFolderParentId { get; set; }

    public bool ProfileSelectionRestored { get; set; }

    public bool FolderSelectionRestored { get; set; }

    public string ProfileUiParent { get; set; } = string.Empty;

    public string FolderUiParent { get; set; } = string.Empty;

    public List<TreeMoveApplicationRunEvidence> Runs { get; } = [];
}

internal sealed class TreeMoveApplicationRunEvidence
{
    public string Stage { get; set; } = string.Empty;

    public int ApplicationProcessId { get; set; }

    public string MainWindowHandle { get; set; } = string.Empty;

    public bool FoundOnIsolatedDesktop { get; set; }

    public bool ApplicationExitedNormally { get; set; }

    public int? ApplicationExitCode { get; set; }

    public bool MainWindowInvalidated { get; set; }
}

internal sealed class ThemeRestartEvidence
{
    public string InitialTheme { get; set; } = string.Empty;

    public string ExpectedSystemPalette { get; set; } = string.Empty;

    public string FinalPersistedTheme { get; set; } = string.Empty;

    public bool VisibleDesktopCapture { get; set; }

    public List<ThemeApplicationRunEvidence> Runs { get; } = [];
}

internal sealed class ThemeApplicationRunEvidence
{
    public string Stage { get; set; } = string.Empty;

    public int ApplicationProcessId { get; set; }

    public string MainWindowHandle { get; set; } = string.Empty;

    public bool FoundOnHarnessDesktop { get; set; }

    public List<ThemeSelectionEvidence> Selections { get; } = [];

    public bool ApplicationExitedNormally { get; set; }

    public int? ApplicationExitCode { get; set; }

    public bool MainWindowInvalidated { get; set; }
}

internal sealed class ThemeSelectionEvidence
{
    public string Theme { get; set; } = string.Empty;

    public string SelectedTheme { get; set; } = string.Empty;

    public int SelectedThemeCount { get; set; }

    public ThemeCaptureEvidence MainWindowCapture { get; set; } = new();

    public ThemeCaptureEvidence AppearanceDialogCapture { get; set; } = new();
}

internal sealed class ThemeCaptureEvidence
{
    public string FileName { get; set; } = string.Empty;

    public int Width { get; set; }

    public int Height { get; set; }

    public string WindowColor { get; set; } = string.Empty;

    public string SurfaceColor { get; set; } = string.Empty;

    public long WindowColorPixels { get; set; }

    public long SurfaceColorPixels { get; set; }

    public int PerimeterPixels { get; set; }

    public int WhitePerimeterPixels { get; set; }
}

internal sealed class TabCloseEvidence
{
    public Guid AlphaSessionId { get; set; }

    public Guid BetaSessionId { get; set; }

    public int InitialCloseButtonCount { get; set; }

    public double InitialSessionBarHeight { get; set; }

    public string[] AccessibleSessionStatuses { get; set; } = [];

    public int VisibleConnectedStatusTextCount { get; set; }

    public int HiddenCloseButtonCount { get; set; }

    public int RestartHiddenCloseButtonCount { get; set; }

    public int RestoredCloseButtonCount { get; set; }

    public int FinalRestartCloseButtonCount { get; set; }

    public bool NoCancelledClose { get; set; }

    public bool YesClosedOnlyTarget { get; set; }

    public bool CancelledOptOutWasIgnored { get; set; }

    public bool ConfirmedOptOutPersisted { get; set; }

    public bool SubsequentCloseSkippedPrompt { get; set; }

    public int ClosedProcessId { get; set; }

    public int RetainedProcessId { get; set; }

    public bool FinalShowCloseButtons { get; set; }

    public bool FinalConfirmBeforeClosingSessions { get; set; }

    public bool FinalConfirmQuitWithOpenSessions { get; set; }

    public Guid[] FinalOpenSessionIds { get; set; } = [];

    public ThemeCaptureEvidence InitialShownCapture { get; set; } = new();

    public ThemeCaptureEvidence HiddenCapture { get; set; } = new();

    public ThemeCaptureEvidence RestartHiddenCapture { get; set; } = new();

    public ThemeCaptureEvidence RestoredShownCapture { get; set; } = new();

    public ThemeCaptureEvidence FinalRestartCapture { get; set; } = new();

    public List<TabCloseApplicationRunEvidence> Runs { get; } = [];
}

internal sealed class TabCloseApplicationRunEvidence
{
    public string Stage { get; set; } = string.Empty;

    public int ApplicationProcessId { get; set; }

    public string MainWindowHandle { get; set; } = string.Empty;

    public bool FoundOnHarnessDesktop { get; set; }

    public int[] TerminalProcessIds { get; set; } = [];

    public bool ApplicationExitedNormally { get; set; }

    public int? ApplicationExitCode { get; set; }

    public int FinalHostedWindowsInvalidated { get; set; }
}

internal sealed class TabToneEvidence
{
    public Guid ActiveSessionId { get; set; }

    public Guid InactiveSessionId { get; set; }

    public int ActiveProcessId { get; set; }

    public int InactiveProcessId { get; set; }

    public bool InactiveProcessExited { get; set; }

    public bool ActiveProcessSurvived { get; set; }

    public string ActiveItemStatus { get; set; } = string.Empty;

    public string ActiveHelpText { get; set; } = string.Empty;

    public string InactiveItemStatus { get; set; } = string.Empty;

    public string InactiveHelpText { get; set; } = string.Empty;

    public TabCloseApplicationRunEvidence Run { get; set; } = new();

    public List<TabToneThemeEvidence> Themes { get; } = [];
}

internal sealed class TabToneThemeEvidence
{
    public string Theme { get; set; } = string.Empty;

    public string ResolvedPalette { get; set; } = string.Empty;

    public string SuccessColor { get; set; } = string.Empty;

    public string MutedColor { get; set; } = string.Empty;

    public ThemeCaptureEvidence Capture { get; set; } = new();

    public TabToneSampleEvidence ActiveSample { get; set; } = new();

    public TabToneSampleEvidence InactiveSample { get; set; } = new();
}

internal sealed class TabToneSampleEvidence
{
    public string SessionTitle { get; set; } = string.Empty;

    public string ExpectedColor { get; set; } = string.Empty;

    public int MatchingPixels { get; set; }

    public NativeRectangleEvidence SampleBounds { get; set; } = new();
}

internal sealed class PuttyConfigurationEvidence
{
    public VisibleApplicationRunEvidence SuccessRun { get; set; } = new();

    public VisibleApplicationRunEvidence InvalidPathRun { get; set; } = new();

    public int ConfigurationProcessId { get; set; }

    public string ConfigurationWindowHandle { get; set; } = string.Empty;

    public string ConfigurationWindowTitle { get; set; } = string.Empty;

    public string ConfigurationWindowClass { get; set; } = string.Empty;

    public bool ConfigurationFoundOnHarnessDesktop { get; set; }

    public bool ConfigurationProcessExited { get; set; }

    public bool ConfigurationWindowInvalidated { get; set; }

    public WindowCaptureEvidence ConfigurationCapture { get; set; } = new();

    public string InvalidConfiguredPath { get; set; } = string.Empty;

    public string SettingsPathValue { get; set; } = string.Empty;

    public string SettingsPuttyPathAutomationName { get; set; } = string.Empty;

    public string SettingsKittyPathAutomationName { get; set; } = string.Empty;

    public string SettingsKittyPathValue { get; set; } = string.Empty;

    public bool DynamicTerminalExecutableListVerified { get; set; }

    public string ValidationMessage { get; set; } = string.Empty;

    public bool SettingsRemainedOpenAfterValidation { get; set; }

    public bool InvalidPathStartedNoPuttyProcess { get; set; }

    public ThemeCaptureEvidence InvalidPathCapture { get; set; } = new();
}

internal sealed class VisibleApplicationRunEvidence
{
    public string Stage { get; set; } = string.Empty;

    public int ApplicationProcessId { get; set; }

    public string MainWindowHandle { get; set; } = string.Empty;

    public bool FoundOnHarnessDesktop { get; set; }

    public bool ApplicationExitedNormally { get; set; }

    public int? ApplicationExitCode { get; set; }

    public bool MainWindowInvalidated { get; set; }
}

internal sealed class WindowCaptureEvidence
{
    public string FileName { get; set; } = string.Empty;

    public int Width { get; set; }

    public int Height { get; set; }

    public string Sha256 { get; set; } = string.Empty;
}

internal sealed class ResetLayoutEvidence
{
    public Guid[] OddSessionIds { get; set; } = [];

    public Guid[] EvenSessionIds { get; set; } = [];

    public List<ResetLayoutRunEvidence> Runs { get; } = [];
}

internal sealed class ResetLayoutRunEvidence
{
    public string Scenario { get; set; } = string.Empty;

    public bool IsRestart { get; set; }

    public int SessionCount { get; set; }

    public TabCloseApplicationRunEvidence Application { get; set; } = new();

    public TerminalDockLayoutNode? SeedLayout { get; set; }

    public TerminalDockLayoutNode? PersistedLayout { get; set; }

    public NativeWindowEvidence[] BeforeWindows { get; set; } = [];

    public NativeWindowEvidence[] BalancedWindows { get; set; } = [];

    public bool ProcessIdsPreserved { get; set; }

    public bool WindowHandlesPreserved { get; set; }

    public bool FreshProcessesOnRestart { get; set; }

    public bool AllClientAreasNonOverlapping { get; set; }

    public double SmallestClientArea { get; set; }

    public double LargestClientArea { get; set; }

    public double ClientAreaRatio { get; set; }

    public ThemeCaptureEvidence Capture { get; set; } = new();
}

internal sealed class HotkeyFocusEvidence
{
    public string InitialBinding { get; set; } = string.Empty;

    public string UpdatedBinding { get; set; } = string.Empty;

    public string PersistedBinding { get; set; } = string.Empty;

    public bool UsedIsolatedDesktop { get; set; }

    public bool ChangedOnlyIsolatedDesktopFocus { get; set; }

    public bool FreshTerminalProcessesOnRestart { get; set; }

    public bool OwnedTerminalLaunchStayedHidden { get; set; }

    public List<HotkeyFocusRunEvidence> Runs { get; } = [];
}

internal sealed class HotkeyFocusRunEvidence
{
    public bool FocusToggleRestoredApplication { get; set; }
    public bool FocusToggleReturnedTerminal { get; set; }
    public string Stage { get; set; } = string.Empty;

    public int ApplicationProcessId { get; set; }

    public string MainWindowHandle { get; set; } = string.Empty;

    public int[] TerminalProcessIds { get; set; } = [];

    public string[] TerminalWindowHandles { get; set; } = [];

    public string SelectedTerminalHandle { get; set; } = string.Empty;

    public string SelectedTabName { get; set; } = string.Empty;

    public bool OwnedTerminalStayedHiddenUntilEmbedded { get; set; }

    public string VisibleTopLevelTerminalBeforeEmbedding { get; set; } =
        string.Empty;

    public string ShellFocusAfterNativeTerminalClick { get; set; } =
        string.Empty;

    public bool NativeTerminalClickRestoredFocus { get; set; }

    public bool SearchLostFocusAfterTerminalClick { get; set; }

    public string FocusBeforeSelectedTab { get; set; } = string.Empty;

    public string FocusAfterSelectedTab { get; set; } = string.Empty;

    public string ShellFocusAfterSelectedTab { get; set; } = string.Empty;

    public bool SelectedTabRestoredFocus { get; set; }

    public string FocusBeforeCommand { get; set; } = string.Empty;

    public string FocusAfterCommand { get; set; } = string.Empty;

    public string ShellFocusAfterCommand { get; set; } = string.Empty;

    public bool SelectedTerminalReceivedFocus { get; set; }

    public bool ProcessIdsPreserved { get; set; }

    public bool WindowHandlesPreserved { get; set; }

    public bool ApplicationExitedNormally { get; set; }

    public int? ApplicationExitCode { get; set; }

    public int FinalHostedWindowsInvalidated { get; set; }

    public ThemeCaptureEvidence? Capture { get; set; }
}

internal sealed class MultiMonitorPlacementEvidence
{
    public MonitorEvidence[] AttachedMonitors { get; set; } = [];

    public MonitorEvidence TargetMonitor { get; set; } = new();

    public NativeRectangleEvidence TargetNormalBounds { get; set; } = new();

    public List<PlacementApplicationRunEvidence> Runs { get; } = [];

    public SavedPlacementEvidence PersistedAfterMigration { get; set; } =
        new();

    public SavedPlacementEvidence PersistedAfterRestore { get; set; } =
        new();

    public SavedPlacementEvidence PersistedMaximized { get; set; } = new();

    public SavedPlacementEvidence PersistedAfterFinalRestore { get; set; } =
        new();

    public SavedPlacementEvidence RemovedMonitorSeed { get; set; } = new();

    public SavedPlacementEvidence PersistedAfterRemovedMonitorRepair
    {
        get;
        set;
    } = new();
}

internal sealed class MonitorEvidence
{
    public string DeviceName { get; set; } = string.Empty;

    public NativeRectangleEvidence Bounds { get; set; } = new();

    public NativeRectangleEvidence WorkArea { get; set; } = new();

    public bool IsPrimary { get; set; }

    public static MonitorEvidence From(MonitorSnapshot monitor)
    {
        return new MonitorEvidence
        {
            DeviceName = monitor.DeviceName,
            Bounds = NativeRectangleEvidence.From(monitor.Bounds),
            WorkArea = NativeRectangleEvidence.From(monitor.WorkArea),
            IsPrimary = monitor.IsPrimary,
        };
    }
}

internal sealed class PlacementApplicationRunEvidence
{
    public string Stage { get; set; } = string.Empty;

    public int ApplicationProcessId { get; set; }

    public string MainWindowHandle { get; set; } = string.Empty;

    public bool FoundOnIsolatedDesktop { get; set; }

    public bool FoundOnHarnessDesktop { get; set; }

    public List<WindowPlacementObservationEvidence> Observations { get; } = [];

    public bool ApplicationExitedNormally { get; set; }

    public int? ApplicationExitCode { get; set; }

    public bool MainWindowInvalidated { get; set; }
}

internal sealed class WindowPlacementObservationEvidence
{
    public string Stage { get; set; } = string.Empty;

    public NativeRectangleEvidence Bounds { get; set; } = new();

    public string MonitorId { get; set; } = string.Empty;

    public uint WindowDpi { get; set; }

    public bool IsMaximized { get; set; }

    public string WindowStyle { get; set; } = string.Empty;

    public bool StandardCaptionAbsent { get; set; }
}

internal sealed class SavedPlacementEvidence
{
    public double Left { get; set; }

    public double Top { get; set; }

    public double Width { get; set; }

    public double Height { get; set; }

    public bool IsMaximized { get; set; }

    public string MonitorId { get; set; } = string.Empty;

    public static SavedPlacementEvidence From(SavedWindowPlacement placement)
    {
        return new SavedPlacementEvidence
        {
            Left = placement.Left,
            Top = placement.Top,
            Width = placement.Width,
            Height = placement.Height,
            IsMaximized = placement.IsMaximized,
            MonitorId = placement.MonitorId ?? string.Empty,
        };
    }
}

internal sealed class NativeRectangleEvidence
{
    public int Left { get; set; }

    public int Top { get; set; }

    public int Right { get; set; }

    public int Bottom { get; set; }

    public int Width { get; set; }

    public int Height { get; set; }

    public static NativeRectangleEvidence From(NativeRect rectangle)
    {
        return new NativeRectangleEvidence
        {
            Left = rectangle.Left,
            Top = rectangle.Top,
            Right = rectangle.Right,
            Bottom = rectangle.Bottom,
            Width = rectangle.Width,
            Height = rectangle.Height,
        };
    }
}

internal sealed class NativePointEvidence
{
    public int X { get; set; }

    public int Y { get; set; }

    public static NativePointEvidence From(NativePoint point)
    {
        return new NativePointEvidence
        {
            X = point.X,
            Y = point.Y,
        };
    }
}

internal sealed class ReconnectEvidence
{
    public int Index { get; set; }

    public int ReplacedProcessId { get; set; }

    public int ReplacementProcessId { get; set; }

    public string DestroyedWindowHandle { get; set; } = string.Empty;

    public bool DestroyedWindowInvalidated { get; set; }

    public NativeWindowEvidence ReplacementWindow { get; set; } = new();

    public ProcessMetrics MetricsBefore { get; set; } = new();

    public ProcessMetrics MetricsAfter { get; set; } = new();
}

internal sealed class ProcessMetrics
{
    public int Handles { get; set; }

    public int Threads { get; set; }

    public int UserObjects { get; set; }

    public int GdiObjects { get; set; }
}

internal sealed class NativeWindowEvidence
{
    public string Handle { get; set; } = string.Empty;

    public int ProcessId { get; set; }

    public string ClassName { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    public bool Visible { get; set; }

    public long Style { get; set; }

    public string Parent { get; set; } = string.Empty;

    public string Root { get; set; } = string.Empty;

    public NativeRect Bounds { get; set; }

    public NativeRect ClientBounds { get; set; }

    public static NativeWindowEvidence From(NativeWindowSnapshot snapshot)
    {
        return new NativeWindowEvidence
        {
            Handle = NativeMethods.FormatHandle(snapshot.Handle),
            ProcessId = snapshot.ProcessId,
            ClassName = snapshot.ClassName,
            Title = snapshot.Title,
            Visible = snapshot.Visible,
            Style = snapshot.Style,
            Parent = NativeMethods.FormatHandle(snapshot.Parent),
            Root = NativeMethods.FormatHandle(snapshot.Root),
            Bounds = snapshot.Bounds,
            ClientBounds = snapshot.ClientBounds,
        };
    }
}

internal readonly record struct NativePoint(
    int X,
    int Y);

internal readonly record struct NativeRect(
    int Left,
    int Top,
    int Right,
    int Bottom)
{
    public int Width => Math.Max(0, Right - Left);

    public int Height => Math.Max(0, Bottom - Top);

    public int CenterX => Left + (Width / 2);

    public int CenterY => Top + (Height / 2);

    public bool Contains(NativeRect other)
    {
        const int tolerance = 4;
        return other.Left >= Left - tolerance &&
               other.Top >= Top - tolerance &&
               other.Right <= Right + tolerance &&
               other.Bottom <= Bottom + tolerance;
    }

    public bool Contains(NativePoint point)
    {
        return point.X >= Left &&
               point.X < Right &&
               point.Y >= Top &&
               point.Y < Bottom;
    }

    public int IntersectionArea(NativeRect other)
    {
        var width = Math.Max(0, Math.Min(Right, other.Right) -
                               Math.Max(Left, other.Left));
        var height = Math.Max(0, Math.Min(Bottom, other.Bottom) -
                                Math.Max(Top, other.Top));
        return width * height;
    }
}

internal sealed record MonitorSnapshot(
    string DeviceName,
    NativeRect Bounds,
    NativeRect WorkArea,
    bool IsPrimary);

internal sealed record AutomationDockSplitters(
    AutomationElement Root,
    AutomationElement Nested,
    NativePoint RootCenter,
    NativePoint NestedCenter);

internal sealed record DockRatioObservation(
    NativeWindowSnapshot[] Windows,
    DockRatioEvidence Ratios);

internal sealed record NativeWindowSnapshot(
    IntPtr Handle,
    int ProcessId,
    string ClassName,
    string Title,
    bool Visible,
    long Style,
    IntPtr Parent,
    IntPtr Root,
    NativeRect Bounds,
    NativeRect ClientBounds);

internal readonly record struct GuiThreadFocusSnapshot(
    IntPtr ActiveWindow,
    IntPtr FocusWindow);

internal sealed record ProcessIdentity(
    int ProcessId,
    DateTime StartTimeUtc)
{
    public static ProcessIdentity Capture(Process process)
    {
        return new ProcessIdentity(
            process.Id,
            process.StartTime.ToUniversalTime());
    }

    public static bool IsAlive(ProcessIdentity identity)
    {
        if (!TryOpenSame(identity, out var process))
        {
            return false;
        }

        using (process)
        {
            return !process.HasExited;
        }
    }

    public static bool TryOpenSame(
        ProcessIdentity identity,
        out Process process)
    {
        try
        {
            process = Process.GetProcessById(identity.ProcessId);
            if (process.HasExited ||
                process.StartTime.ToUniversalTime() != identity.StartTimeUtc)
            {
                process.Dispose();
                process = null!;
                return false;
            }

            return true;
        }
        catch (ArgumentException)
        {
            process = null!;
            return false;
        }
        catch (InvalidOperationException)
        {
            process = null!;
            return false;
        }
        catch (Win32Exception)
        {
            process = null!;
            return false;
        }
    }
}

internal static class NativeMethods
{
    public const uint DesktopAllAccess = 0x01FF;
    public const uint WmClose = 0x0010;
    public const uint WmLeftButtonDown = 0x0201;
    public const uint WmParentNotify = 0x0210;
    public const uint SmtoAbortIfHung = 0x0002;
    public const long WsChild = 0x40000000;
    public const long WsCaption = 0x00C00000;
    public const int GrGdiObjects = 0;
    public const int GrUserObjects = 1;
    public const int SwMaximize = 3;
    public const int SwRestore = 9;

    private const int GwlStyle = -16;
    private const uint GaParent = 1;
    private const uint GaRoot = 2;
    private const uint MonitorDefaultToNearest = 0x00000002;
    private const uint Th32csSnapProcess = 0x00000002;
    private static readonly IntPtr InvalidHandleValue = new(-1);

    public static LaunchedProcess StartOnDesktop(
        string executablePath,
        string workingDirectory,
        string desktopName)
    {
        return StartOnDesktop(
            executablePath,
            workingDirectory,
            desktopName,
            ["--portable"]);
    }

    public static LaunchedProcess StartOnDesktop(
        string executablePath,
        string workingDirectory,
        string desktopName,
        IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        var startup = new StartupInfo
        {
            Size = Marshal.SizeOf<StartupInfo>(),
            Desktop = $"WinSta0\\{desktopName}",
        };
        var commandLine = new StringBuilder();
        commandLine.Append(QuoteProcessArgument(executablePath));
        foreach (var argument in arguments)
        {
            commandLine.Append(' ');
            commandLine.Append(QuoteProcessArgument(argument));
        }

        if (!CreateProcess(
                executablePath,
                commandLine,
                IntPtr.Zero,
                IntPtr.Zero,
                false,
                0,
                IntPtr.Zero,
                workingDirectory,
                ref startup,
                out var processInformation))
        {
            throw new Win32Exception(
                Marshal.GetLastWin32Error(),
                "Could not start the application on the isolated desktop.");
        }

        try
        {
            return new LaunchedProcess(
                checked((int)processInformation.ProcessId),
                checked((int)processInformation.ThreadId));
        }
        finally
        {
            CloseHandle(processInformation.Thread);
            CloseHandle(processInformation.Process);
        }
    }

    private static string QuoteProcessArgument(string argument)
    {
        ArgumentNullException.ThrowIfNull(argument);
        if (argument.Length > 0 &&
            argument.All(character =>
                !char.IsWhiteSpace(character) &&
                character != '"'))
        {
            return argument;
        }

        var quoted = new StringBuilder("\"");
        var backslashes = 0;
        foreach (var character in argument)
        {
            if (character == '\\')
            {
                backslashes++;
                continue;
            }

            if (character == '"')
            {
                quoted.Append('\\', (backslashes * 2) + 1);
                quoted.Append(character);
                backslashes = 0;
                continue;
            }

            quoted.Append('\\', backslashes);
            backslashes = 0;
            quoted.Append(character);
        }

        quoted.Append('\\', backslashes * 2);
        quoted.Append('"');
        return quoted.ToString();
    }

    public static IntPtr[] EnumerateDesktopWindows(IntPtr desktop)
    {
        var windows = new List<IntPtr>();
        Marshal.SetLastPInvokeError(0);
        var enumerated = EnumDesktopWindows(
                desktop,
                (window, _) =>
                {
                    windows.Add(window);
                    return true;
                },
                IntPtr.Zero);
        var error = Marshal.GetLastWin32Error();
        if (!enumerated && error != 0)
        {
            throw new Win32Exception(
                error,
                "Could not enumerate desktop windows.");
        }

        return windows.ToArray();
    }

    public static MonitorSnapshot[] EnumerateMonitors()
    {
        var monitors = new List<MonitorSnapshot>();
        Marshal.SetLastPInvokeError(0);
        var enumerated = EnumDisplayMonitors(
            IntPtr.Zero,
            IntPtr.Zero,
            (
                IntPtr monitor,
                IntPtr deviceContext,
                ref Rect rectangle,
                IntPtr parameter) =>
            {
                _ = deviceContext;
                _ = rectangle;
                _ = parameter;
                monitors.Add(DescribeMonitor(monitor));
                return true;
            },
            IntPtr.Zero);
        var error = Marshal.GetLastWin32Error();
        if (!enumerated && error != 0)
        {
            throw new Win32Exception(
                error,
                "Could not enumerate attached monitors.");
        }

        return monitors
            .OrderByDescending(monitor => monitor.IsPrimary)
            .ThenBy(monitor => monitor.Bounds.Left)
            .ThenBy(monitor => monitor.Bounds.Top)
            .ToArray();
    }

    public static MonitorSnapshot DescribeMonitorForWindow(IntPtr window)
    {
        var monitor = MonitorFromWindow(
            window,
            MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero)
        {
            throw new Win32Exception(
                Marshal.GetLastWin32Error(),
                "Could not resolve the window's monitor.");
        }

        return DescribeMonitor(monitor);
    }

    public static uint WindowDpi(IntPtr window)
    {
        return GetDpiForWindow(window);
    }

    public static GuiThreadFocusSnapshot DescribeGuiThreadFocus(
        IntPtr window)
    {
        var threadId = GetWindowThreadProcessId(window, out _);
        if (threadId == 0)
        {
            throw new Win32Exception(
                Marshal.GetLastWin32Error(),
                "Could not resolve the window thread for focus inspection.");
        }

        var info = new GuiThreadInfo
        {
            Size = unchecked((uint)Marshal.SizeOf<GuiThreadInfo>()),
        };
        if (!GetGUIThreadInfo(threadId, ref info))
        {
            throw new Win32Exception(
                Marshal.GetLastWin32Error(),
                "Could not inspect keyboard focus on the current desktop.");
        }

        return new GuiThreadFocusSnapshot(
            info.ActiveWindow,
            info.FocusWindow);
    }

    public static void ClearKeyboardFocus(IntPtr targetWindow)
    {
        var targetThread = GetWindowThreadProcessId(targetWindow, out _);
        var currentThread = GetCurrentThreadId();
        if (targetThread == 0 || currentThread == 0)
        {
            throw new InvalidOperationException(
                "Could not resolve the focus-test window threads.");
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
                    throw new Win32Exception(
                        Marshal.GetLastWin32Error(),
                        "Could not attach the isolated focus-test input queues.");
                }
            }

            _ = SetFocus(IntPtr.Zero);
        }
        finally
        {
            if (attached &&
                !AttachThreadInput(
                    currentThread,
                    targetThread,
                    false))
            {
                throw new Win32Exception(
                    Marshal.GetLastWin32Error(),
                    "Could not detach the isolated focus-test input queues.");
            }
        }
    }

    public static void SetShowState(IntPtr window, int showCommand)
    {
        _ = ShowWindow(window, showCommand);
    }

    public static bool IsMaximized(IntPtr window)
    {
        return IsZoomed(window);
    }

    public static NativeWindowSnapshot[] FindHostedPuttyWindows(
        IntPtr mainWindow,
        int applicationProcessId)
    {
        var descendants = DescendantProcessIds(applicationProcessId);
        var windows = new List<NativeWindowSnapshot>();
        Marshal.SetLastPInvokeError(0);
        var enumerated = EnumChildWindows(
                mainWindow,
                (window, _) =>
                {
                    var snapshot = DescribeWindow(window);
                    if (snapshot.ClassName.Equals(
                            "PuTTY",
                            StringComparison.OrdinalIgnoreCase) &&
                        descendants.Contains(snapshot.ProcessId) &&
                        snapshot.Root == mainWindow)
                    {
                        windows.Add(snapshot);
                    }

                    return true;
                },
                IntPtr.Zero);
        var error = Marshal.GetLastWin32Error();
        if (!enumerated && error != 0)
        {
            throw new Win32Exception(
                error,
                "Could not enumerate application child windows.");
        }

        return windows
            .GroupBy(window => window.Handle)
            .Select(group => group.First())
            .OrderBy(window => window.ProcessId)
            .ToArray();
    }

    public static NativeWindowSnapshot DescribeWindow(IntPtr window)
    {
        GetWindowThreadProcessId(window, out var processId);
        var className = new StringBuilder(256);
        GetClassName(window, className, className.Capacity);
        var titleLength = GetWindowTextLength(window);
        var title = new StringBuilder(Math.Max(1, titleLength + 1));
        GetWindowText(window, title, title.Capacity);
        GetWindowRect(window, out var rect);
        GetClientRect(window, out var clientRect);
        MapWindowPoints(window, IntPtr.Zero, ref clientRect, 2);
        var root = GetAncestor(window, GaRoot);
        return new NativeWindowSnapshot(
            window,
            checked((int)processId),
            className.ToString(),
            title.ToString(),
            IsWindowVisible(window),
            GetWindowStyle(window),
            root != window ? GetAncestor(window, GaParent) : IntPtr.Zero,
            root,
            new NativeRect(
                rect.Left,
                rect.Top,
                rect.Right,
                rect.Bottom),
            new NativeRect(
                clientRect.Left,
                clientRect.Top,
                clientRect.Right,
                clientRect.Bottom));
    }

    public static string FormatHandle(IntPtr handle)
    {
        return $"0x{handle.ToInt64():X}";
    }

    private static HashSet<int> DescendantProcessIds(int rootProcessId)
    {
        var parents = new Dictionary<int, int>();
        var snapshot = CreateToolhelp32Snapshot(Th32csSnapProcess, 0);
        if (snapshot == InvalidHandleValue)
        {
            throw new Win32Exception(
                Marshal.GetLastWin32Error(),
                "Could not snapshot the process tree.");
        }

        try
        {
            var entry = new ProcessEntry32
            {
                Size = (uint)Marshal.SizeOf<ProcessEntry32>(),
            };
            if (Process32First(snapshot, ref entry))
            {
                do
                {
                    parents[checked((int)entry.ProcessId)] =
                        checked((int)entry.ParentProcessId);
                    entry.Size = (uint)Marshal.SizeOf<ProcessEntry32>();
                }
                while (Process32Next(snapshot, ref entry));
            }
        }
        finally
        {
            CloseHandle(snapshot);
        }

        var descendants = new HashSet<int>();
        var pending = new Queue<int>();
        pending.Enqueue(rootProcessId);
        while (pending.Count > 0)
        {
            var parent = pending.Dequeue();
            foreach (var child in parents
                         .Where(pair =>
                             pair.Value == parent &&
                             !descendants.Contains(pair.Key))
                         .Select(pair => pair.Key)
                         .ToArray())
            {
                descendants.Add(child);
                pending.Enqueue(child);
            }
        }

        return descendants;
    }

    private static long GetWindowStyle(IntPtr window)
    {
        return IntPtr.Size == 8
            ? GetWindowLongPtr64(window, GwlStyle).ToInt64()
            : GetWindowLong32(window, GwlStyle);
    }

    private static MonitorSnapshot DescribeMonitor(IntPtr monitor)
    {
        var info = new MonitorInfo
        {
            Size = Marshal.SizeOf<MonitorInfo>(),
            DeviceName = string.Empty,
        };
        if (!GetMonitorInfo(monitor, ref info))
        {
            throw new Win32Exception(
                Marshal.GetLastWin32Error(),
                "Could not inspect an attached monitor.");
        }

        return new MonitorSnapshot(
            info.DeviceName,
            new NativeRect(
                info.MonitorArea.Left,
                info.MonitorArea.Top,
                info.MonitorArea.Right,
                info.MonitorArea.Bottom),
            new NativeRect(
                info.WorkArea.Left,
                info.WorkArea.Top,
                info.WorkArea.Right,
                info.WorkArea.Bottom),
            (info.Flags & 1) != 0);
    }

    internal readonly record struct LaunchedProcess(
        int ProcessId,
        int ThreadId);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int Size;
        public string? Reserved;
        public string? Desktop;
        public string? Title;
        public uint X;
        public uint Y;
        public uint XSize;
        public uint YSize;
        public uint XCountChars;
        public uint YCountChars;
        public uint FillAttribute;
        public uint Flags;
        public short ShowWindow;
        public short Reserved2Count;
        public IntPtr Reserved2;
        public IntPtr StandardInput;
        public IntPtr StandardOutput;
        public IntPtr StandardError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr Process;
        public IntPtr Thread;
        public uint ProcessId;
        public uint ThreadId;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry32
    {
        public uint Size;
        public uint Usage;
        public uint ProcessId;
        public IntPtr DefaultHeapId;
        public uint ModuleId;
        public uint Threads;
        public uint ParentProcessId;
        public int PriorityClassBase;
        public uint Flags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string ExecutableFile;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public uint Size;
        public uint Flags;
        public IntPtr ActiveWindow;
        public IntPtr FocusWindow;
        public IntPtr CaptureWindow;
        public IntPtr MenuOwnerWindow;
        public IntPtr MoveSizeWindow;
        public IntPtr CaretWindow;
        public Rect CaretRectangle;
    }

    private delegate bool EnumWindowsCallback(IntPtr window, IntPtr parameter);

    private delegate bool EnumMonitorCallback(
        IntPtr monitor,
        IntPtr deviceContext,
        ref Rect rectangle,
        IntPtr parameter);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        public int Size;
        public Rect MonitorArea;
        public Rect WorkArea;
        public uint Flags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr CreateDesktop(
        string desktop,
        IntPtr device,
        IntPtr deviceMode,
        uint flags,
        uint desiredAccess,
        IntPtr securityAttributes);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool CloseDesktop(IntPtr desktop);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDesktopWindows(
        IntPtr desktop,
        EnumWindowsCallback callback,
        IntPtr parameter);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(
        IntPtr deviceContext,
        IntPtr clipRectangle,
        EnumMonitorCallback callback,
        IntPtr parameter);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumChildWindows(
        IntPtr parent,
        EnumWindowsCallback callback,
        IntPtr parameter);

    [DllImport("user32.dll")]
    public static extern IntPtr GetThreadDesktop(uint threadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetThreadDesktop(IntPtr desktop);

    [DllImport("kernel32.dll")]
    public static extern uint GetCurrentThreadId();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcess(
        string applicationName,
        StringBuilder commandLine,
        IntPtr processAttributes,
        IntPtr threadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandles,
        uint creationFlags,
        IntPtr environment,
        string currentDirectory,
        ref StartupInfo startupInfo,
        out ProcessInformation processInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(
        uint flags,
        uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32First(
        IntPtr snapshot,
        ref ProcessEntry32 processEntry);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32Next(
        IntPtr snapshot,
        ref ProcessEntry32 processEntry);

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(
        IntPtr window,
        out uint processId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetGUIThreadInfo(
        uint threadId,
        ref GuiThreadInfo info);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachThreadInput(
        uint sourceThread,
        uint targetThread,
        [MarshalAs(UnmanagedType.Bool)] bool attach);

    [DllImport("user32.dll")]
    private static extern IntPtr SetFocus(IntPtr window);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(
        IntPtr window,
        StringBuilder className,
        int maximumCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLength(IntPtr window);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(
        IntPtr window,
        StringBuilder text,
        int maximumCount);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsZoomed(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr window, int showCommand);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsWindow(IntPtr window);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr window, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(
        IntPtr window,
        uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(
        IntPtr monitor,
        ref MonitorInfo monitorInfo);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(
        IntPtr window,
        out Rect rectangle);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(
        IntPtr window,
        out Rect rectangle);

    [DllImport("user32.dll")]
    private static extern int MapWindowPoints(
        IntPtr from,
        IntPtr to,
        ref Rect points,
        uint pointCount);

    [DllImport("user32.dll", EntryPoint = "GetWindowLong")]
    private static extern int GetWindowLong32(IntPtr window, int index);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
    private static extern IntPtr GetWindowLongPtr64(IntPtr window, int index);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool PostMessage(
        IntPtr window,
        uint message,
        IntPtr wParam,
        IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr SendMessageTimeout(
        IntPtr window,
        uint message,
        IntPtr wParam,
        IntPtr lParam,
        uint flags,
        uint timeoutMilliseconds,
        out IntPtr result);

    [DllImport("user32.dll")]
    public static extern int GetGuiResources(
        IntPtr process,
        int flags);
}
