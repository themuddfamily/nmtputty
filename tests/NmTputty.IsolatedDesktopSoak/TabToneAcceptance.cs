using System.IO;
using System.Windows.Automation;
using NmTputty.Core.Models;
using NmTputty.Core.Services;

namespace NmTputty.IsolatedDesktopSoak;

internal static partial class Program
{
    private static readonly ThemePalette TabToneCustomPalette = new()
    {
        Window = "#1A1325",
        Surface = "#251A33",
        SurfaceAlternate = "#30213F",
        Border = "#49335F",
        Text = "#F5EEFF",
        MutedText = "#C4A7E7",
        Accent = "#7AA2F7",
        AccentHover = "#9AB8FF",
        Success = "#34D399",
        Warning = "#FBBF24",
        Danger = "#FB7185",
    };

    private static async Task<TabToneEvidence> ExerciseTabTonesAsync(
        IntPtr desktop,
        string appPath,
        string appDirectory,
        string outputDirectory,
        string puttyPath,
        int port,
        IDictionary<int, ProcessIdentity> appIdentities,
        IDictionary<int, ProcessIdentity> puttyIdentities)
    {
        var activeProfileId = Guid.NewGuid();
        var inactiveProfileId = Guid.NewGuid();
        var activeSessionId = Guid.NewGuid();
        var inactiveSessionId = Guid.NewGuid();
        var workspacePath = Path.Combine(appDirectory, "nmtputty.json");
        await WriteTabToneWorkspaceAsync(
            appDirectory,
            puttyPath,
            port,
            activeProfileId,
            inactiveProfileId,
            activeSessionId,
            inactiveSessionId);
        var evidence = new TabToneEvidence
        {
            ActiveSessionId = activeSessionId,
            InactiveSessionId = inactiveSessionId,
        };

        evidence.Run = await RunVisibleApplicationAsync(
            desktop,
            appPath,
            appDirectory,
            appIdentities,
            puttyIdentities,
            "active-inactive-all-themes",
            2,
            async (app, mainWindow, hostedWindows) =>
            {
                var hostedProcessIds = hostedWindows
                    .Select(window => window.ProcessId)
                    .ToHashSet();
                var activeItem = await WaitForAutomationElementAsync(
                    mainWindow,
                    "Tone Active",
                    ControlType.ListItem,
                    LaunchTimeout);
                SelectAutomationElement(activeItem);
                var activeWindow =
                    await WaitForSingleVisibleHostedWindowAsync(
                        mainWindow,
                        app.Id,
                        hostedProcessIds,
                        LaunchTimeout);
                evidence.ActiveProcessId = activeWindow.ProcessId;

                var inactiveItem = await WaitForAutomationElementAsync(
                    mainWindow,
                    "Tone Inactive",
                    ControlType.ListItem,
                    LaunchTimeout);
                SelectAutomationElement(inactiveItem);
                var inactiveWindow =
                    await WaitForSingleVisibleHostedWindowAsync(
                        mainWindow,
                        app.Id,
                        hostedProcessIds,
                        LaunchTimeout);
                evidence.InactiveProcessId = inactiveWindow.ProcessId;
                if (evidence.ActiveProcessId == evidence.InactiveProcessId)
                {
                    throw new InvalidOperationException(
                        "The tone tabs did not select distinct terminal processes.");
                }

                var inactiveIdentity =
                    puttyIdentities[evidence.InactiveProcessId];
                KillOwnedProcess(inactiveIdentity, entireProcessTree: true);
                await WaitForConditionAsync(
                    () => !ProcessIdentity.IsAlive(inactiveIdentity),
                    LaunchTimeout,
                    "The inactive-tone PuTTY process did not exit.");
                await WaitForConditionAsync(
                    () => !NativeMethods.IsWindow(inactiveWindow.Handle),
                    LaunchTimeout,
                    "The inactive-tone PuTTY HWND survived process exit.");
                evidence.InactiveProcessExited = true;

                inactiveItem = await WaitForTabAutomationStateAsync(
                    mainWindow,
                    "Tone Inactive",
                    "Disconnected",
                    "Inactive terminal session. Disconnected",
                    LaunchTimeout);
                activeItem = await WaitForTabAutomationStateAsync(
                    mainWindow,
                    "Tone Active",
                    "Connected",
                    "Active terminal session. Connected",
                    LaunchTimeout);
                evidence.ActiveItemStatus = activeItem.Current.ItemStatus;
                evidence.ActiveHelpText = activeItem.Current.HelpText;
                evidence.InactiveItemStatus = inactiveItem.Current.ItemStatus;
                evidence.InactiveHelpText = inactiveItem.Current.HelpText;
                evidence.ActiveProcessSurvived = ProcessIdentity.IsAlive(
                    puttyIdentities[evidence.ActiveProcessId]);
                if (!evidence.ActiveProcessSurvived)
                {
                    throw new InvalidOperationException(
                        "Ending the inactive-tone process ended the active one.");
                }

                SelectAutomationElement(activeItem);
                foreach (var theme in new[]
                         {
                             "Dark",
                             "Light",
                             "Custom",
                             "System",
                         })
                {
                    if (!string.Equals(
                            theme,
                            "Dark",
                            StringComparison.Ordinal))
                    {
                        await SelectThemeAsync(
                            desktop,
                            mainWindow,
                            workspacePath,
                            theme,
                            LaunchTimeout);
                    }

                    await Task.Delay(TimeSpan.FromMilliseconds(250));
                    activeItem = await WaitForTabAutomationStateAsync(
                        mainWindow,
                        "Tone Active",
                        "Connected",
                        "Active terminal session. Connected",
                        LaunchTimeout);
                    inactiveItem = await WaitForTabAutomationStateAsync(
                        mainWindow,
                        "Tone Inactive",
                        "Disconnected",
                        "Inactive terminal session. Disconnected",
                        LaunchTimeout);
                    var palette = ResolveTabTonePalette(theme);
                    var fileName =
                        $"tab-tones-{theme.ToLowerInvariant()}.png";
                    var capture = CaptureThemedWindow(
                        mainWindow,
                        outputDirectory,
                        fileName,
                        (palette.Window, palette.Surface));
                    var capturePath = Path.Combine(
                        outputDirectory,
                        capture.FileName);
                    evidence.Themes.Add(
                        new TabToneThemeEvidence
                        {
                            Theme = theme,
                            ResolvedPalette = palette.Resolved,
                            SuccessColor = palette.Success,
                            MutedColor = palette.Muted,
                            Capture = capture,
                            ActiveSample = SampleTabTone(
                                capturePath,
                                mainWindow,
                                activeItem,
                                "Tone Active",
                                palette.Success),
                            InactiveSample = SampleTabTone(
                                capturePath,
                                mainWindow,
                                inactiveItem,
                                "Tone Inactive",
                                palette.Muted),
                        });
                }
            });

        var finalDocument = await new JsonWorkspaceStore(workspacePath)
            .LoadAsync();
        if (!string.Equals(
                finalDocument.Settings.Theme,
                "System",
                StringComparison.Ordinal) ||
            evidence.Themes.Count != 4)
        {
            throw new InvalidOperationException(
                "The tab-tone theme matrix did not complete or persist.");
        }

        return evidence;
    }

    private static async Task WriteTabToneWorkspaceAsync(
        string appDirectory,
        string puttyPath,
        int port,
        Guid activeProfileId,
        Guid inactiveProfileId,
        Guid activeSessionId,
        Guid inactiveSessionId)
    {
        var document = new WorkspaceDocument
        {
            Settings = new WorkspaceSettings
            {
                PuttyPath = puttyPath,
                Theme = "Dark",
                CustomTheme = TabToneCustomPalette.Copy(),
                RestoreOpenSessions = true,
                ConfirmBeforeClosingSessions = false,
                CloseTabsOnNormalExit = false,
                CloseTabsOnUnexpectedExit = false,
                TerminalLayout = TerminalLayoutMode.Single,
                WindowWidth = 1240,
                WindowHeight = 780,
                ShowServerTree = false,
            },
            Profiles =
            [
                new ConnectionProfile
                {
                    Id = activeProfileId,
                    Name = "Tone Active",
                    Host = "127.0.0.1",
                    Protocol = ConnectionProtocol.Raw,
                    Port = port,
                },
                new ConnectionProfile
                {
                    Id = inactiveProfileId,
                    Name = "Tone Inactive",
                    Host = "127.0.0.1",
                    Protocol = ConnectionProtocol.Raw,
                    Port = port,
                },
            ],
            OpenProfileIds = [activeProfileId, inactiveProfileId],
            OpenSessions =
            [
                new OpenSessionState
                {
                    Id = activeSessionId,
                    ProfileId = activeProfileId,
                    Title = "Tone Active",
                },
                new OpenSessionState
                {
                    Id = inactiveSessionId,
                    ProfileId = inactiveProfileId,
                    Title = "Tone Inactive",
                },
            ],
            ActiveSessionId = activeSessionId,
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

    private static async Task<AutomationElement>
        WaitForTabAutomationStateAsync(
            IntPtr mainWindow,
            string title,
            string itemStatus,
            string helpText,
            TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        var lastStatus = "<missing>";
        var lastHelpText = "<missing>";
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                var item = FindAutomationElement(
                    mainWindow,
                    title,
                    ControlType.ListItem);
                if (item is not null)
                {
                    lastStatus = item.Current.ItemStatus;
                    lastHelpText = item.Current.HelpText;
                    if (string.Equals(
                            lastStatus,
                            itemStatus,
                            StringComparison.Ordinal) &&
                        string.Equals(
                            lastHelpText,
                            helpText,
                            StringComparison.Ordinal))
                    {
                        return item;
                    }
                }
            }
            catch (ElementNotAvailableException)
            {
                // Retry while the tab presentation is refreshed.
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            $"The '{title}' tab did not expose status '{itemStatus}' " +
            $"and help text '{helpText}'. Last status='{lastStatus}', " +
            $"help text='{lastHelpText}'.");
    }

    private static TabToneSampleEvidence SampleTabTone(
        string capturePath,
        IntPtr mainWindow,
        AutomationElement tab,
        string title,
        string expectedColor)
    {
        var windowBounds = NativeMethods.DescribeWindow(mainWindow).Bounds;
        var tabBounds = tab.Current.BoundingRectangle;
        var left = Math.Clamp(
            (int)Math.Round(tabBounds.Left) - windowBounds.Left + 6,
            0,
            windowBounds.Width - 1);
        var right = Math.Clamp(
            left + 24,
            left + 1,
            windowBounds.Width);
        var centerY =
            (int)Math.Round(tabBounds.Top + (tabBounds.Height / 2)) -
            windowBounds.Top;
        var top = Math.Clamp(centerY - 10, 0, windowBounds.Height - 1);
        var bottom = Math.Clamp(
            centerY + 10,
            top + 1,
            windowBounds.Height);
        var expected = ParseRgb(expectedColor);
        var matching = 0;
        using (var bitmap = new System.Drawing.Bitmap(capturePath))
        {
            for (var y = top; y < bottom; y++)
            {
                for (var x = left; x < right; x++)
                {
                    var pixel = bitmap.GetPixel(x, y);
                    if ((pixel.R, pixel.G, pixel.B) == expected)
                    {
                        matching++;
                    }
                }
            }
        }

        if (matching < 12)
        {
            throw new InvalidOperationException(
                $"The '{title}' indicator contained only {matching} exact " +
                $"{expectedColor} pixels.");
        }

        return new TabToneSampleEvidence
        {
            SessionTitle = title,
            ExpectedColor = expectedColor,
            MatchingPixels = matching,
            SampleBounds = new NativeRectangleEvidence
            {
                Left = left,
                Top = top,
                Right = right,
                Bottom = bottom,
                Width = right - left,
                Height = bottom - top,
            },
        };
    }

    private static (
        string Resolved,
        string Window,
        string Surface,
        string Success,
        string Muted) ResolveTabTonePalette(string theme)
    {
        var resolved = string.Equals(
                theme,
                "System",
                StringComparison.Ordinal)
            ? IsSystemDarkTheme()
                ? "Dark"
                : "Light"
            : theme;
        return resolved switch
        {
            "Dark" =>
                ("Dark", "#15191F", "#1E242C", "#56D364", "#A8B2C1"),
            "Light" =>
                ("Light", "#F4F6F9", "#FFFFFF", "#22863A", "#667284"),
            "Custom" =>
                (
                    "Custom",
                    TabToneCustomPalette.Window,
                    TabToneCustomPalette.Surface,
                    TabToneCustomPalette.Success,
                    TabToneCustomPalette.MutedText),
            _ => throw new InvalidOperationException(
                $"Unsupported tab-tone theme '{theme}'."),
        };
    }
}
