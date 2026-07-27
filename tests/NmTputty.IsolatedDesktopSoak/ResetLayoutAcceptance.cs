using System.Diagnostics;
using System.IO;
using System.Windows.Automation;
using NmTputty.Core.Models;
using NmTputty.Core.Services;

namespace NmTputty.IsolatedDesktopSoak;

internal static partial class Program
{
    private static async Task<ResetLayoutEvidence>
        ExerciseResetLayoutAsync(
            IntPtr desktop,
            string appPath,
            string appDirectory,
            string outputDirectory,
            string puttyPath,
            int port,
            IDictionary<int, ProcessIdentity> appIdentities,
            IDictionary<int, ProcessIdentity> puttyIdentities)
    {
        var evidence = new ResetLayoutEvidence
        {
            OddSessionIds = Enumerable
                .Range(0, 3)
                .Select(_ => Guid.NewGuid())
                .ToArray(),
            EvenSessionIds = Enumerable
                .Range(0, 4)
                .Select(_ => Guid.NewGuid())
                .ToArray(),
        };

        await ExerciseResetLayoutScenarioAsync(
            desktop,
            appPath,
            appDirectory,
            outputDirectory,
            puttyPath,
            port,
            "odd",
            evidence.OddSessionIds,
            appIdentities,
            puttyIdentities,
            evidence.Runs);
        await ExerciseResetLayoutScenarioAsync(
            desktop,
            appPath,
            appDirectory,
            outputDirectory,
            puttyPath,
            port,
            "even",
            evidence.EvenSessionIds,
            appIdentities,
            puttyIdentities,
            evidence.Runs);
        return evidence;
    }

    private static async Task ExerciseResetLayoutScenarioAsync(
        IntPtr desktop,
        string appPath,
        string appDirectory,
        string outputDirectory,
        string puttyPath,
        int port,
        string scenario,
        Guid[] sessionIds,
        IDictionary<int, ProcessIdentity> appIdentities,
        IDictionary<int, ProcessIdentity> puttyIdentities,
        ICollection<ResetLayoutRunEvidence> runs)
    {
        var seed = CreateSkewedLayout(sessionIds);
        var expected = new TerminalDockLayoutOperations()
            .CreateBalanced(sessionIds);
        await WriteResetLayoutWorkspaceAsync(
            appDirectory,
            puttyPath,
            port,
            scenario,
            sessionIds,
            seed);
        var reset = new ResetLayoutRunEvidence
        {
            Scenario = scenario,
            SessionCount = sessionIds.Length,
            SeedLayout = seed.Copy(),
        };
        reset.Application = await RunVisibleApplicationAsync(
            desktop,
            appPath,
            appDirectory,
            appIdentities,
            puttyIdentities,
            $"{scenario}-reset",
            sessionIds.Length,
            async (app, mainWindow, initiallyHostedWindows) =>
            {
                var initialProcessIds = initiallyHostedWindows
                    .Select(window => window.ProcessId)
                    .ToHashSet();
                var hostedWindows = await WaitForSkewedHostedWindowsAsync(
                    app,
                    mainWindow,
                    initialProcessIds,
                    LaunchTimeout,
                    scenario);
                reset.BeforeWindows = hostedWindows
                    .OrderBy(window => window.ProcessId)
                    .Select(NativeWindowEvidence.From)
                    .ToArray();
                var beforeByHandle = hostedWindows.ToDictionary(
                    window => window.Handle,
                    window => window.ClientBounds);
                var expectedProcessIds = hostedWindows
                    .Select(window => window.ProcessId)
                    .ToHashSet();
                var expectedHandles = hostedWindows
                    .Select(window => window.Handle)
                    .ToHashSet();

                await InvokeResetDockedLayoutAsync(
                    mainWindow,
                    LaunchTimeout);
                reset.PersistedLayout =
                    await WaitForPersistedDockLayoutAsync(
                        Path.Combine(appDirectory, "nmtputty.json"),
                        expected,
                        LaunchTimeout);
                var balanced = await WaitForBalancedHostedWindowsAsync(
                    app,
                    mainWindow,
                    expectedProcessIds,
                    beforeByHandle,
                    LaunchTimeout,
                    scenario);
                PopulateBalancedLayoutEvidence(reset, balanced);
                reset.ProcessIdsPreserved = balanced
                    .Select(window => window.ProcessId)
                    .ToHashSet()
                    .SetEquals(expectedProcessIds);
                reset.WindowHandlesPreserved = balanced
                    .Select(window => window.Handle)
                    .ToHashSet()
                    .SetEquals(expectedHandles);
                if (!reset.ProcessIdsPreserved ||
                    !reset.WindowHandlesPreserved)
                {
                    throw new InvalidOperationException(
                        "Reset Layout recreated a terminal process or HWND.");
                }

                reset.Capture = CaptureThemedWindow(
                    mainWindow,
                    outputDirectory,
                    $"reset-layout-{scenario}.png",
                    ("#15191F", "#1E242C"));
            });
        runs.Add(reset);

        var restart = new ResetLayoutRunEvidence
        {
            Scenario = scenario,
            IsRestart = true,
            SessionCount = sessionIds.Length,
            SeedLayout = expected?.Copy(),
        };
        restart.Application = await RunVisibleApplicationAsync(
            desktop,
            appPath,
            appDirectory,
            appIdentities,
            puttyIdentities,
            $"{scenario}-restart",
            sessionIds.Length,
            async (_, mainWindow, hostedWindows) =>
            {
                restart.BeforeWindows = hostedWindows
                    .OrderBy(window => window.ProcessId)
                    .Select(NativeWindowEvidence.From)
                    .ToArray();
                restart.PersistedLayout =
                    await WaitForPersistedDockLayoutAsync(
                        Path.Combine(appDirectory, "nmtputty.json"),
                        expected,
                        LaunchTimeout);
                await Task.Delay(TimeSpan.FromMilliseconds(500));
                var balanced = NativeMethods.FindHostedPuttyWindows(
                        mainWindow,
                        NativeMethods.DescribeWindow(mainWindow).ProcessId)
                    .Where(window => window.Visible)
                    .ToArray();
                if (balanced.Length != sessionIds.Length)
                {
                    throw new InvalidOperationException(
                        "Restart did not render every balanced pane.");
                }

                PopulateBalancedLayoutEvidence(restart, balanced);
                restart.ProcessIdsPreserved = true;
                restart.WindowHandlesPreserved = true;
                restart.Capture = CaptureThemedWindow(
                    mainWindow,
                    outputDirectory,
                    $"reset-layout-{scenario}-restart.png",
                    ("#15191F", "#1E242C"));
            });
        restart.FreshProcessesOnRestart = !restart.Application
            .TerminalProcessIds
            .Intersect(reset.Application.TerminalProcessIds)
            .Any();
        if (!restart.FreshProcessesOnRestart)
        {
            throw new InvalidOperationException(
                "The restart reused a terminal process from the prior application.");
        }

        runs.Add(restart);
    }

    private static async Task<NativeWindowSnapshot[]>
        WaitForSkewedHostedWindowsAsync(
            Process app,
            IntPtr mainWindow,
            IReadOnlySet<int> expectedProcessIds,
            TimeSpan timeout,
            string scenario)
    {
        var deadline = DateTime.UtcNow + timeout;
        NativeWindowSnapshot[] last = [];
        var lastAreaRatio = 0d;
        while (DateTime.UtcNow < deadline)
        {
            if (app.HasExited)
            {
                throw new InvalidOperationException(
                    "The application exited while its seeded layout was rendering.");
            }

            last = NativeMethods.FindHostedPuttyWindows(
                mainWindow,
                app.Id);
            var areas = last
                .Select(window =>
                    (double)window.ClientBounds.Width *
                    window.ClientBounds.Height)
                .Where(area => area > 0)
                .ToArray();
            lastAreaRatio = areas.Length == 0
                ? 0
                : areas.Max() / areas.Min();
            if (last.Length == expectedProcessIds.Count &&
                last.Select(window => window.ProcessId)
                    .ToHashSet()
                    .SetEquals(expectedProcessIds) &&
                last.All(window => window.Visible) &&
                lastAreaRatio > 2)
            {
                return last;
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            $"The {scenario} skewed seed did not replace the transient " +
            $"restore layout. Last client-area ratio={lastAreaRatio:F4}; " +
            $"windows={last.Length}.");
    }

    private static async Task WriteResetLayoutWorkspaceAsync(
        string appDirectory,
        string puttyPath,
        int port,
        string scenario,
        Guid[] sessionIds,
        TerminalDockLayoutNode seed)
    {
        var profileIds = sessionIds
            .Select(_ => Guid.NewGuid())
            .ToArray();
        var document = new WorkspaceDocument
        {
            Settings = new WorkspaceSettings
            {
                PuttyPath = puttyPath,
                Theme = "Dark",
                RestoreOpenSessions = true,
                ConfirmBeforeClosingSessions = false,
                CloseTabsOnNormalExit = false,
                CloseTabsOnUnexpectedExit = false,
                TerminalLayout = TerminalLayoutMode.Docked,
                WindowWidth = 1280,
                WindowHeight = 800,
                ShowServerTree = false,
            },
            Profiles = profileIds
                .Select((id, index) => new ConnectionProfile
                {
                    Id = id,
                    Name = $"Reset {scenario} {index + 1}",
                    Host = "127.0.0.1",
                    Protocol = ConnectionProtocol.Raw,
                    Port = port,
                })
                .ToList(),
            OpenProfileIds = profileIds.ToList(),
            OpenSessions = sessionIds
                .Select((id, index) => new OpenSessionState
                {
                    Id = id,
                    ProfileId = profileIds[index],
                    Title = $"Reset {scenario} {index + 1}",
                })
                .ToList(),
            ActiveSessionId = sessionIds[0],
            DockLayout = seed.Copy(),
            ShellPreferences = new ShellPreferences
            {
                ShowStartPage = false,
                ShowToolbar = false,
                ShowMainMenu = true,
                ShowSessionNavigator = false,
                ShowSidebar = false,
                ShowTabCloseButtons = false,
                ConfirmQuitWithOpenSessions = false,
            },
        };
        await new JsonWorkspaceStore(
                Path.Combine(appDirectory, "nmtputty.json"))
            .SaveAsync(document);
    }

    private static TerminalDockLayoutNode CreateSkewedLayout(
        IReadOnlyList<Guid> sessionIds)
    {
        var root = TerminalDockLayoutNode.Leaf(sessionIds[0]);
        for (var index = 1; index < sessionIds.Count; index++)
        {
            root = new TerminalDockLayoutNode
            {
                Orientation = TerminalSplitOrientation.Columns,
                Ratio = 0.82,
                First = root,
                Second = TerminalDockLayoutNode.Leaf(sessionIds[index]),
            };
        }

        return root;
    }

    private static async Task InvokeResetDockedLayoutAsync(
        IntPtr mainWindow,
        TimeSpan timeout)
    {
        var view = await WaitForAutomationElementByIdAsync(
            mainWindow,
            "ViewMenu",
            ControlType.MenuItem,
            timeout);
        ExpandMenu(view, "View");
        var terminalLayout = await WaitForAutomationElementByIdAsync(
            mainWindow,
            "TerminalLayoutMenu",
            ControlType.MenuItem,
            timeout);
        ExpandMenu(terminalLayout, "Terminal layout");
        var reset = await WaitForAutomationElementByIdAsync(
            mainWindow,
            "ResetDockedLayoutMenuItem",
            ControlType.MenuItem,
            timeout);
        InvokeAutomationElement(reset);
    }

    private static void ExpandMenu(
        AutomationElement menu,
        string description)
    {
        if (!menu.TryGetCurrentPattern(
                ExpandCollapsePattern.Pattern,
                out var patternObject) ||
            patternObject is not ExpandCollapsePattern pattern)
        {
            throw new InvalidOperationException(
                $"The {description} menu does not expose ExpandCollapse.");
        }

        pattern.Expand();
    }

    private static async Task<TerminalDockLayoutNode?>
        WaitForPersistedDockLayoutAsync(
            string workspacePath,
            TerminalDockLayoutNode? expected,
            TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                var document = await new JsonWorkspaceStore(workspacePath)
                    .LoadAsync();
                if (document.Settings.TerminalLayout ==
                        TerminalLayoutMode.Docked &&
                    DockLayoutsEqual(document.DockLayout, expected))
                {
                    return document.DockLayout?.Copy();
                }
            }
            catch (IOException)
            {
                // Retry while atomic workspace replacement completes.
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            "The balanced dock tree was not persisted.");
    }

    private static async Task<NativeWindowSnapshot[]>
        WaitForBalancedHostedWindowsAsync(
            Process app,
            IntPtr mainWindow,
            IReadOnlySet<int> expectedProcessIds,
            IReadOnlyDictionary<IntPtr, NativeRect> beforeByHandle,
            TimeSpan timeout,
            string scenario)
    {
        var deadline = DateTime.UtcNow + timeout;
        NativeWindowSnapshot[] last = [];
        while (DateTime.UtcNow < deadline)
        {
            if (app.HasExited)
            {
                throw new InvalidOperationException(
                    "The application exited while Reset Layout was rendering.");
            }

            last = NativeMethods.FindHostedPuttyWindows(
                mainWindow,
                app.Id);
            var processIds = last
                .Select(window => window.ProcessId)
                .ToHashSet();
            var geometryChanged = last.Any(window =>
                !beforeByHandle.TryGetValue(
                    window.Handle,
                    out var before) ||
                before != window.ClientBounds);
            if (last.Length == expectedProcessIds.Count &&
                processIds.SetEquals(expectedProcessIds) &&
                last.All(window => window.Visible) &&
                geometryChanged)
            {
                return last;
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            $"The {scenario} Reset Layout did not settle. " +
            $"Expected PIDs=[{string.Join(",", expectedProcessIds)}]; " +
            $"observed=" +
            $"[{string.Join(
                "; ",
                last.Select(window =>
                    $"{window.ProcessId}/" +
                    $"{NativeMethods.FormatHandle(window.Handle)}/" +
                    $"visible={window.Visible}/" +
                    $"client={window.ClientBounds.Left}," +
                    $"{window.ClientBounds.Top}," +
                    $"{window.ClientBounds.Width}x" +
                    $"{window.ClientBounds.Height}"))}].");
    }

    private static bool DockLayoutsEqual(
        TerminalDockLayoutNode? first,
        TerminalDockLayoutNode? second)
    {
        if (first is null || second is null)
        {
            return first is null && second is null;
        }

        if (first.SessionId is not null || second.SessionId is not null)
        {
            return first.SessionId == second.SessionId;
        }

        return first.Orientation == second.Orientation &&
               Math.Abs(first.Ratio - second.Ratio) < 0.0000000001 &&
               DockLayoutsEqual(first.First, second.First) &&
               DockLayoutsEqual(first.Second, second.Second);
    }

    private static void PopulateBalancedLayoutEvidence(
        ResetLayoutRunEvidence evidence,
        IReadOnlyList<NativeWindowSnapshot> windows)
    {
        var ordered = windows
            .OrderBy(window => window.ClientBounds.Top)
            .ThenBy(window => window.ClientBounds.Left)
            .ToArray();
        evidence.BalancedWindows = ordered
            .Select(NativeWindowEvidence.From)
            .ToArray();
        evidence.AllClientAreasNonOverlapping =
            ClientAreasDoNotOverlap(ordered);
        var areas = ordered
            .Select(window =>
                (double)window.ClientBounds.Width *
                window.ClientBounds.Height)
            .ToArray();
        evidence.SmallestClientArea = areas.Min();
        evidence.LargestClientArea = areas.Max();
        evidence.ClientAreaRatio =
            evidence.LargestClientArea / evidence.SmallestClientArea;
        if (!evidence.AllClientAreasNonOverlapping ||
            evidence.SmallestClientArea <= 0 ||
            evidence.ClientAreaRatio > 1.18)
        {
            throw new InvalidOperationException(
                $"Balanced panes were not equal and non-overlapping. " +
                $"Area ratio={evidence.ClientAreaRatio:F4}.");
        }
    }

    private static bool ClientAreasDoNotOverlap(
        IReadOnlyList<NativeWindowSnapshot> windows)
    {
        for (var firstIndex = 0;
             firstIndex < windows.Count;
             firstIndex++)
        {
            for (var secondIndex = firstIndex + 1;
                 secondIndex < windows.Count;
                 secondIndex++)
            {
                var first = windows[firstIndex].ClientBounds;
                var second = windows[secondIndex].ClientBounds;
                if (Math.Max(first.Left, second.Left) <
                        Math.Min(first.Right, second.Right) &&
                    Math.Max(first.Top, second.Top) <
                        Math.Min(first.Bottom, second.Bottom))
                {
                    return false;
                }
            }
        }

        return true;
    }
}
