using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Automation;
using NmTputty.Core.Models;
using NmTputty.Core.Services;

namespace NmTputty.IsolatedDesktopSoak;

internal static partial class Program
{
    private static async Task<ThemeRestartEvidence>
        ExerciseThemeRestartAsync(
            IntPtr desktop,
            string appPath,
            string appDirectory,
            string outputDirectory,
            IDictionary<int, ProcessIdentity> appIdentities)
    {
        var workspacePath = Path.Combine(appDirectory, "nmtputty.json");
        await WriteThemeWorkspaceAsync(appDirectory);
        var evidence = new ThemeRestartEvidence
        {
            InitialTheme = "Dark",
            ExpectedSystemPalette = IsSystemDarkTheme() ? "Dark" : "Light",
            VisibleDesktopCapture = true,
        };

        evidence.Runs.Add(
            await RunThemeApplicationAsync(
                desktop,
                appPath,
                appDirectory,
                appIdentities,
                "dark-to-light",
                async (app, mainWindow, run) =>
                {
                    run.Selections.Add(
                        await CaptureThemeSelectionAsync(
                            desktop,
                            app.Id,
                            mainWindow,
                            outputDirectory,
                            "Dark",
                            "dark-initial"));
                    await SelectThemeAsync(
                        desktop,
                        mainWindow,
                        workspacePath,
                        "Light",
                        LaunchTimeout);
                    run.Selections.Add(
                        await CaptureThemeSelectionAsync(
                            desktop,
                            app.Id,
                            mainWindow,
                            outputDirectory,
                            "Light",
                            "light-selected"));
                }));

        evidence.Runs.Add(
            await RunThemeApplicationAsync(
                desktop,
                appPath,
                appDirectory,
                appIdentities,
                "light-restart-to-system",
                async (app, mainWindow, run) =>
                {
                    run.Selections.Add(
                        await CaptureThemeSelectionAsync(
                            desktop,
                            app.Id,
                            mainWindow,
                            outputDirectory,
                            "Light",
                            "light-restart"));
                    await SelectThemeAsync(
                        desktop,
                        mainWindow,
                        workspacePath,
                        "Dark",
                        LaunchTimeout);
                    run.Selections.Add(
                        await CaptureThemeSelectionAsync(
                            desktop,
                            app.Id,
                            mainWindow,
                            outputDirectory,
                            "Dark",
                            "dark-selected"));
                    await SelectThemeAsync(
                        desktop,
                        mainWindow,
                        workspacePath,
                        "System",
                        LaunchTimeout);
                    run.Selections.Add(
                        await CaptureThemeSelectionAsync(
                            desktop,
                            app.Id,
                            mainWindow,
                            outputDirectory,
                            "System",
                            "system-selected"));
                }));

        evidence.Runs.Add(
            await RunThemeApplicationAsync(
                desktop,
                appPath,
                appDirectory,
                appIdentities,
                "system-restart",
                async (app, mainWindow, run) =>
                {
                    run.Selections.Add(
                        await CaptureThemeSelectionAsync(
                            desktop,
                            app.Id,
                            mainWindow,
                            outputDirectory,
                            "System",
                            "system-restart"));
                }));

        evidence.FinalPersistedTheme =
            (await new JsonWorkspaceStore(workspacePath).LoadAsync())
            .Settings.Theme;
        if (!string.Equals(
                evidence.FinalPersistedTheme,
                "System",
                StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "The System theme did not survive the final restart.");
        }

        return evidence;
    }

    private static async Task WriteThemeWorkspaceAsync(string appDirectory)
    {
        var document = new WorkspaceDocument
        {
            Settings = new WorkspaceSettings
            {
                Theme = "Dark",
                RestoreOpenSessions = false,
                ConfirmBeforeClosingSessions = false,
                WindowWidth = 1240,
                WindowHeight = 780,
                ShowServerTree = true,
            },
            Folders =
            [
                new ConnectionFolder
                {
                    Id = Guid.NewGuid(),
                    Name = "Theme samples",
                },
            ],
            ShellPreferences = new ShellPreferences
            {
                ShowStartPage = true,
                ShowToolbar = true,
                ShowMainMenu = true,
                ShowSessionNavigator = true,
                ShowSidebar = true,
                ConfirmQuitWithOpenSessions = false,
                ExpandedFolderIds = [],
            },
        };

        await new JsonWorkspaceStore(
                Path.Combine(appDirectory, "nmtputty.json"))
            .SaveAsync(document);
    }

    private static async Task<ThemeApplicationRunEvidence>
        RunThemeApplicationAsync(
            IntPtr desktop,
            string appPath,
            string appDirectory,
            IDictionary<int, ProcessIdentity> appIdentities,
            string stage,
            Func<
                Process,
                IntPtr,
                ThemeApplicationRunEvidence,
                Task> exercise)
    {
        var run = new ThemeApplicationRunEvidence
        {
            Stage = stage,
        };
        using var app = Process.Start(
            new ProcessStartInfo(appPath, "--portable")
            {
                WorkingDirectory = appDirectory,
                UseShellExecute = false,
            }) ?? throw new InvalidOperationException(
                "Could not start the visible theme application.");
        appIdentities[app.Id] = ProcessIdentity.Capture(app);
        run.ApplicationProcessId = app.Id;
        var mainWindow = await WaitForMainWindowAsync(
            desktop,
            app,
            LaunchTimeout);
        run.MainWindowHandle = NativeMethods.FormatHandle(mainWindow);
        run.FoundOnHarnessDesktop =
            NativeMethods.EnumerateDesktopWindows(desktop)
                .Contains(mainWindow);
        if (!run.FoundOnHarnessDesktop)
        {
            throw new InvalidOperationException(
                "The theme application did not appear on the harness desktop.");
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
                "Could not close the theme application.");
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
                "The theme application did not close normally.");
        }

        await WaitForConditionAsync(
            () => !NativeMethods.IsWindow(mainWindow),
            LaunchTimeout,
            "The theme main HWND survived application exit.");
        run.MainWindowInvalidated = true;
        appIdentities.Remove(app.Id);
        return run;
    }

    private static async Task<ThemeSelectionEvidence>
        CaptureThemeSelectionAsync(
            IntPtr desktop,
            int applicationProcessId,
            IntPtr mainWindow,
            string outputDirectory,
            string theme,
            string fileStem)
    {
        var palette = ResolveThemePalette(theme);
        var selection = new ThemeSelectionEvidence
        {
            Theme = theme,
            MainWindowCapture = CaptureThemedWindow(
                mainWindow,
                outputDirectory,
                $"{fileStem}-main.png",
                palette),
        };

        var appearanceWindow = await OpenAppearanceDialogAsync(
            desktop,
            applicationProcessId,
            mainWindow,
            LaunchTimeout);
        var themeList = await WaitForAutomationElementByIdAsync(
            appearanceWindow,
            "AppearanceThemeListBox",
            ControlType.List,
            LaunchTimeout);
        var selectedItems = ReadSelectedAutomationItemNames(themeList);
        selection.SelectedTheme = selectedItems.SingleOrDefault()
            ?? string.Empty;
        selection.SelectedThemeCount = selectedItems.Length;
        if (!string.Equals(
                selection.SelectedTheme,
                theme,
                StringComparison.Ordinal) ||
            selection.SelectedThemeCount != 1)
        {
            throw new InvalidOperationException(
                $"The Appearance dialog selected " +
                $"'{selection.SelectedTheme}' across " +
                $"{selection.SelectedThemeCount} items instead of '{theme}'.");
        }

        selection.AppearanceDialogCapture = CaptureThemedWindow(
            appearanceWindow,
            outputDirectory,
            $"{fileStem}-appearance.png",
            palette);
        var cancel = await WaitForAutomationElementByIdAsync(
            appearanceWindow,
            "SettingsCancelButton",
            ControlType.Button,
            LaunchTimeout);
        InvokeAutomationElement(cancel);
        await WaitForConditionAsync(
            () => !NativeMethods.IsWindow(appearanceWindow),
            LaunchTimeout,
            "The Appearance dialog did not close after Cancel.");
        return selection;
    }

    private static async Task SelectThemeAsync(
        IntPtr desktop,
        IntPtr mainWindow,
        string workspacePath,
        string theme,
        TimeSpan timeout)
    {
        var appearanceWindow = await OpenAppearanceDialogAsync(
            desktop,
            NativeMethods.DescribeWindow(mainWindow).ProcessId,
            mainWindow,
            timeout);
        var item = await WaitForAutomationElementByIdAsync(
            appearanceWindow,
            $"AppearanceTheme{theme}",
            ControlType.ListItem,
            timeout);
        SelectAutomationElement(item);
        var save = await WaitForAutomationElementByIdAsync(
            appearanceWindow,
            "SettingsSaveButton",
            ControlType.Button,
            timeout);
        InvokeAutomationElement(save);
        await WaitForConditionAsync(
            () => !NativeMethods.IsWindow(appearanceWindow),
            timeout,
            "The Appearance dialog did not close after Save.");
        await WaitForWorkspaceThemeAsync(
            workspacePath,
            theme,
            timeout);
    }

    private static async Task<IntPtr> OpenAppearanceDialogAsync(
        IntPtr desktop,
        int applicationProcessId,
        IntPtr mainWindow,
        TimeSpan timeout)
    {
        // Appearance is reached from the command palette (or Ctrl+Shift+,).
        await RunCommandPaletteCommandAsync(
            desktop,
            applicationProcessId,
            mainWindow,
            "appearance settings",
            "2 matching commands",
            "Open appearance settings");

        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            var dialog = NativeMethods.EnumerateDesktopWindows(desktop)
                .Select(NativeMethods.DescribeWindow)
                .FirstOrDefault(window =>
                    window.ProcessId == applicationProcessId &&
                    window.Handle != mainWindow &&
                    window.Visible &&
                    window.Title == "Settings");
            if (dialog is not null)
            {
                return dialog.Handle;
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            "The Appearance dialog did not appear.");
    }

    private static string[] ReadSelectedAutomationItemNames(
        AutomationElement selectionContainer)
    {
        if (!selectionContainer.TryGetCurrentPattern(
                SelectionPattern.Pattern,
                out var patternObject) ||
            patternObject is not SelectionPattern pattern)
        {
            throw new InvalidOperationException(
                $"'{selectionContainer.Current.Name}' does not expose Selection.");
        }

        return pattern.Current.GetSelection()
            .Select(item => item.Current.Name)
            .ToArray();
    }

    private static async Task<AutomationElement>
        WaitForAutomationElementByIdAsync(
            IntPtr mainWindow,
            string automationId,
            ControlType controlType,
            TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                var root = AutomationElement.FromHandle(mainWindow);
                var match = root.FindFirst(
                    TreeScope.Descendants,
                    new AndCondition(
                        new PropertyCondition(
                            AutomationElement.AutomationIdProperty,
                            automationId),
                        new PropertyCondition(
                            AutomationElement.ControlTypeProperty,
                            controlType)));
                if (match is not null)
                {
                    return match;
                }
            }
            catch (ElementNotAvailableException)
            {
                // The popup or dialog was rebuilding; retry its new peer.
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            $"The accessible element '{automationId}' did not appear.");
    }

    private static async Task WaitForWorkspaceThemeAsync(
        string workspacePath,
        string expected,
        TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                var document = await new JsonWorkspaceStore(workspacePath)
                    .LoadAsync();
                if (string.Equals(
                        document.Settings.Theme,
                        expected,
                        StringComparison.Ordinal))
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
            $"The '{expected}' theme was not persisted.");
    }

    private static ThemeCaptureEvidence CaptureThemedWindow(
        IntPtr window,
        string outputDirectory,
        string fileName,
        (string Window, string Surface) palette)
    {
        var snapshot = NativeMethods.DescribeWindow(window);
        if (snapshot.Bounds.Width <= 0 || snapshot.Bounds.Height <= 0)
        {
            throw new InvalidOperationException(
                $"Cannot capture zero-sized window " +
                $"{NativeMethods.FormatHandle(window)}.");
        }

        using var bitmap = new System.Drawing.Bitmap(
            snapshot.Bounds.Width,
            snapshot.Bounds.Height,
            System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
        {
            graphics.Clear(System.Drawing.Color.Magenta);
            var deviceContext = graphics.GetHdc();
            try
            {
                if (!PrintWindow(window, deviceContext, 2))
                {
                    throw new Win32Exception(
                        Marshal.GetLastWin32Error(),
                        $"PrintWindow failed for " +
                        $"{NativeMethods.FormatHandle(window)}.");
                }
            }
            finally
            {
                graphics.ReleaseHdc(deviceContext);
            }
        }

        var path = Path.Combine(outputDirectory, fileName);
        bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
        var windowColor = ParseRgb(palette.Window);
        var surfaceColor = ParseRgb(palette.Surface);
        var pixelCounts = CountCapturePixels(
            bitmap,
            windowColor,
            surfaceColor);
        if (pixelCounts.Window < 100 || pixelCounts.Surface < 100)
        {
            throw new InvalidOperationException(
                $"The '{fileName}' capture did not contain enough expected " +
                $"theme pixels. Window={pixelCounts.Window}; " +
                $"Surface={pixelCounts.Surface}.");
        }

        return new ThemeCaptureEvidence
        {
            FileName = fileName,
            Width = bitmap.Width,
            Height = bitmap.Height,
            WindowColor = palette.Window,
            SurfaceColor = palette.Surface,
            WindowColorPixels = pixelCounts.Window,
            SurfaceColorPixels = pixelCounts.Surface,
            PerimeterPixels = pixelCounts.Perimeter,
            WhitePerimeterPixels = pixelCounts.WhitePerimeter,
        };
    }

    private static (
        long Window,
        long Surface,
        int Perimeter,
        int WhitePerimeter) CountCapturePixels(
            System.Drawing.Bitmap bitmap,
            (byte Red, byte Green, byte Blue) windowColor,
            (byte Red, byte Green, byte Blue) surfaceColor)
    {
        var rectangle = new System.Drawing.Rectangle(
            0,
            0,
            bitmap.Width,
            bitmap.Height);
        var data = bitmap.LockBits(
            rectangle,
            System.Drawing.Imaging.ImageLockMode.ReadOnly,
            System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            var stride = Math.Abs(data.Stride);
            var pixels = new byte[stride * bitmap.Height];
            Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
            long window = 0;
            long surface = 0;
            var perimeter = 0;
            var whitePerimeter = 0;
            for (var y = 0; y < bitmap.Height; y++)
            {
                var sourceY = data.Stride >= 0
                    ? y
                    : bitmap.Height - 1 - y;
                var row = sourceY * stride;
                for (var x = 0; x < bitmap.Width; x++)
                {
                    var offset = row + (x * 4);
                    var blue = pixels[offset];
                    var green = pixels[offset + 1];
                    var red = pixels[offset + 2];
                    if ((red, green, blue) == windowColor)
                    {
                        window++;
                    }

                    if ((red, green, blue) == surfaceColor)
                    {
                        surface++;
                    }

                    if (x == 0 ||
                        y == 0 ||
                        x == bitmap.Width - 1 ||
                        y == bitmap.Height - 1)
                    {
                        perimeter++;
                        if (red >= 248 && green >= 248 && blue >= 248)
                        {
                            whitePerimeter++;
                        }
                    }
                }
            }

            return (window, surface, perimeter, whitePerimeter);
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }

    private static (byte Red, byte Green, byte Blue) ParseRgb(string value)
    {
        return (
            byte.Parse(
                value.AsSpan(1, 2),
                NumberStyles.HexNumber,
                CultureInfo.InvariantCulture),
            byte.Parse(
                value.AsSpan(3, 2),
                NumberStyles.HexNumber,
                CultureInfo.InvariantCulture),
            byte.Parse(
                value.AsSpan(5, 2),
                NumberStyles.HexNumber,
                CultureInfo.InvariantCulture));
    }

    private static (string Window, string Surface) ResolveThemePalette(
        string theme)
    {
        var resolved = string.Equals(
                theme,
                "System",
                StringComparison.Ordinal)
            ? IsSystemDarkTheme()
                ? "Dark"
                : "Light"
            : theme;
        return string.Equals(
                resolved,
                "Dark",
                StringComparison.Ordinal)
            ? ("#15191F", "#1E242C")
            : ("#F4F6F9", "#FFFFFF");
    }

    private static bool IsSystemDarkTheme()
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
            @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is int value && value == 0;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PrintWindow(
        IntPtr window,
        IntPtr deviceContext,
        uint flags);
}
