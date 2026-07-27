using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows.Automation;
using NmTputty.Core.Models;
using NmTputty.Core.Services;

namespace NmTputty.IsolatedDesktopSoak;

internal static partial class Program
{
    private static async Task<PuttyConfigurationEvidence>
        ExercisePuttyConfigurationAsync(
            IntPtr desktop,
            string appPath,
            string appDirectory,
            string outputDirectory,
            string puttyPath,
            IDictionary<int, ProcessIdentity> appIdentities,
            IDictionary<int, ProcessIdentity> puttyIdentities)
    {
        var evidence = new PuttyConfigurationEvidence();
        await WritePuttyConfigurationWorkspaceAsync(
            appDirectory,
            puttyPath);
        evidence.SuccessRun = await RunVisibleWindowOnlyApplicationAsync(
            desktop,
            appPath,
            appDirectory,
            appIdentities,
            "configured-launch",
            async (app, mainWindow) =>
            {
                var previousPuttyIds = ProcessIds("putty").ToHashSet();
                await InvokeToolsMenuItemAsync(
                    mainWindow,
                    "PuttyConfigurationMenuItem",
                    LaunchTimeout);
                var configuration =
                    await WaitForNewPuttyConfigurationAsync(
                        desktop,
                        previousPuttyIds,
                        LaunchTimeout);
                evidence.ConfigurationProcessId =
                    configuration.Window.ProcessId;
                evidence.ConfigurationWindowHandle =
                    NativeMethods.FormatHandle(configuration.Window.Handle);
                evidence.ConfigurationWindowTitle =
                    configuration.Window.Title;
                evidence.ConfigurationWindowClass =
                    configuration.Window.ClassName;
                evidence.ConfigurationFoundOnHarnessDesktop = true;
                puttyIdentities[configuration.Window.ProcessId] =
                    configuration.Identity;
                evidence.ConfigurationCapture = CaptureWindowHeader(
                    configuration.Window.Handle,
                    outputDirectory,
                    "putty-configuration-titlebar.png");

                if (!NativeMethods.PostMessage(
                        configuration.Window.Handle,
                        NativeMethods.WmClose,
                        IntPtr.Zero,
                        IntPtr.Zero))
                {
                    throw new Win32Exception(
                        Marshal.GetLastWin32Error(),
                        "Could not close the PuTTY configuration window.");
                }

                await WaitForConditionAsync(
                    () => !ProcessIdentity.IsAlive(configuration.Identity),
                    LaunchTimeout,
                    "The PuTTY configuration process survived WM_CLOSE.");
                await WaitForConditionAsync(
                    () => !NativeMethods.IsWindow(
                        configuration.Window.Handle),
                    LaunchTimeout,
                    "The PuTTY configuration HWND survived WM_CLOSE.");
                evidence.ConfigurationProcessExited = true;
                evidence.ConfigurationWindowInvalidated = true;
                puttyIdentities.Remove(configuration.Window.ProcessId);
            });

        evidence.InvalidConfiguredPath = Path.Combine(
            appDirectory,
            "invalid-putty.txt");
        await File.WriteAllTextAsync(
            evidence.InvalidConfiguredPath,
            "This is deliberately not an executable.");
        await WritePuttyConfigurationWorkspaceAsync(
            appDirectory,
            evidence.InvalidConfiguredPath);
        evidence.InvalidPathRun =
            await RunVisibleWindowOnlyApplicationAsync(
                desktop,
                appPath,
                appDirectory,
                appIdentities,
                "invalid-path-repair",
                async (app, mainWindow) =>
                {
                    var previousPuttyIds =
                        ProcessIds("putty").ToHashSet();
                    await InvokeToolsMenuItemAsync(
                        mainWindow,
                        "PuttyConfigurationMenuItem",
                        LaunchTimeout);
                    var settings = await WaitForOwnedDialogAsync(
                        desktop,
                        app.Id,
                        mainWindow,
                        "Settings",
                        LaunchTimeout);
                    var pathTextBox =
                        await WaitForAutomationElementByIdAsync(
                            settings,
                            "SettingsPuttyPathTextBox",
                            ControlType.Edit,
                            LaunchTimeout);
                    if (!pathTextBox.TryGetCurrentPattern(
                            ValuePattern.Pattern,
                            out var valuePatternObject) ||
                        valuePatternObject is not ValuePattern valuePattern)
                    {
                        throw new InvalidOperationException(
                            "The PuTTY path editor does not expose Value.");
                    }

                    evidence.SettingsPathValue =
                        valuePattern.Current.Value;
                    evidence.SettingsPuttyPathAutomationName =
                        pathTextBox.Current.Name;
                    if (!string.Equals(
                            evidence.SettingsPathValue,
                            evidence.InvalidConfiguredPath,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidOperationException(
                            "Settings did not retain the invalid explicit path for repair.");
                    }

                    var kittyPathTextBox =
                        await WaitForAutomationElementByIdAsync(
                            settings,
                            "SettingsTerminalPath-kitty",
                            ControlType.Edit,
                            LaunchTimeout);
                    if (!kittyPathTextBox.TryGetCurrentPattern(
                            ValuePattern.Pattern,
                            out var kittyValuePatternObject) ||
                        kittyValuePatternObject is not ValuePattern
                            kittyValuePattern)
                    {
                        throw new InvalidOperationException(
                            "The KiTTY path editor does not expose Value.");
                    }

                    evidence.SettingsKittyPathAutomationName =
                        kittyPathTextBox.Current.Name;
                    evidence.SettingsKittyPathValue =
                        kittyValuePattern.Current.Value;
                    evidence.DynamicTerminalExecutableListVerified =
                        string.Equals(
                            evidence.SettingsPuttyPathAutomationName,
                            "PuTTY executable",
                            StringComparison.Ordinal) &&
                        string.Equals(
                            evidence.SettingsKittyPathAutomationName,
                            "KiTTY executable (optional)",
                            StringComparison.Ordinal) &&
                        evidence.SettingsKittyPathValue.Length == 0;
                    if (!evidence.DynamicTerminalExecutableListVerified)
                    {
                        throw new InvalidOperationException(
                            "Settings did not expose the expected dynamic " +
                            "PuTTY and KiTTY executable rows.");
                    }

                    var save =
                        await WaitForAutomationElementByIdAsync(
                            settings,
                            "SettingsSaveButton",
                            ControlType.Button,
                            LaunchTimeout);
                    InvokeAutomationElement(save);
                    var validationPrompt =
                        await WaitForOwnedDialogAsync(
                            desktop,
                            app.Id,
                            settings,
                            "Settings",
                            LaunchTimeout);
                    const string expectedMessage =
                        "Choose an existing putty.exe.";
                    _ = await WaitForAutomationElementAsync(
                        validationPrompt,
                        expectedMessage,
                        ControlType.Text,
                        LaunchTimeout);
                    evidence.ValidationMessage = expectedMessage;
                    evidence.InvalidPathCapture = CaptureThemedWindow(
                        validationPrompt,
                        outputDirectory,
                        "putty-configuration-invalid-path.png",
                        ("#15191F", "#1E242C"));
                    evidence.SettingsRemainedOpenAfterValidation =
                        NativeMethods.IsWindow(settings);
                    if (!evidence.SettingsRemainedOpenAfterValidation)
                    {
                        throw new InvalidOperationException(
                            "Invalid-path validation closed Settings.");
                    }

                    await InvokeDialogButtonAsync(
                        validationPrompt,
                        "OK",
                        LaunchTimeout);
                    await WaitForConditionAsync(
                        () => !NativeMethods.IsWindow(validationPrompt),
                        LaunchTimeout,
                        "The invalid-path prompt did not close.");
                    var cancel =
                        await WaitForAutomationElementByIdAsync(
                            settings,
                            "SettingsCancelButton",
                            ControlType.Button,
                            LaunchTimeout);
                    InvokeAutomationElement(cancel);
                    await WaitForConditionAsync(
                        () => !NativeMethods.IsWindow(settings),
                        LaunchTimeout,
                        "Settings did not close after Cancel.");
                    await Task.Delay(TimeSpan.FromMilliseconds(500));
                    evidence.InvalidPathStartedNoPuttyProcess =
                        ProcessIds("putty")
                            .All(previousPuttyIds.Contains);
                    if (!evidence.InvalidPathStartedNoPuttyProcess)
                    {
                        throw new InvalidOperationException(
                            "An invalid explicit path launched another PuTTY installation.");
                    }
                });

        File.Delete(evidence.InvalidConfiguredPath);
        return evidence;
    }

    private static async Task WritePuttyConfigurationWorkspaceAsync(
        string appDirectory,
        string puttyPath)
    {
        var document = new WorkspaceDocument
        {
            Settings = new WorkspaceSettings
            {
                PuttyPath = puttyPath,
                TerminalBackendPaths = new Dictionary<string, string>
                {
                    ["putty"] = puttyPath,
                },
                Theme = "Dark",
                RestoreOpenSessions = false,
                ConfirmBeforeClosingSessions = false,
                WindowWidth = 1000,
                WindowHeight = 700,
                ShowServerTree = false,
            },
            ShellPreferences = new ShellPreferences
            {
                ShowStartPage = true,
                ShowToolbar = false,
                ShowMainMenu = true,
                ShowSessionNavigator = false,
                ShowSidebar = false,
                ConfirmQuitWithOpenSessions = false,
            },
        };
        await new JsonWorkspaceStore(
                Path.Combine(appDirectory, "nmtputty.json"))
            .SaveAsync(document);
    }

    private static async Task<VisibleApplicationRunEvidence>
        RunVisibleWindowOnlyApplicationAsync(
            IntPtr desktop,
            string appPath,
            string appDirectory,
            IDictionary<int, ProcessIdentity> appIdentities,
            string stage,
            Func<Process, IntPtr, Task> exercise)
    {
        var run = new VisibleApplicationRunEvidence
        {
            Stage = stage,
        };
        using var app = Process.Start(
            new ProcessStartInfo(appPath, "--portable")
            {
                WorkingDirectory = appDirectory,
                UseShellExecute = false,
            }) ?? throw new InvalidOperationException(
                "Could not start the visible configuration application.");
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
                "The configuration application did not appear on the harness desktop.");
        }

        await exercise(app, mainWindow);
        if (!NativeMethods.PostMessage(
                mainWindow,
                NativeMethods.WmClose,
                IntPtr.Zero,
                IntPtr.Zero))
        {
            throw new Win32Exception(
                Marshal.GetLastWin32Error(),
                "Could not close the configuration application.");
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
                "The configuration application did not close normally.");
        }

        await WaitForConditionAsync(
            () => !NativeMethods.IsWindow(mainWindow),
            LaunchTimeout,
            "The configuration application HWND survived process exit.");
        run.MainWindowInvalidated = true;
        appIdentities.Remove(app.Id);
        return run;
    }

    private static async Task InvokeToolsMenuItemAsync(
        IntPtr mainWindow,
        string automationId,
        TimeSpan timeout)
    {
        var tools = await WaitForAutomationElementByIdAsync(
            mainWindow,
            "ToolsMenu",
            ControlType.MenuItem,
            timeout);
        if (!tools.TryGetCurrentPattern(
                ExpandCollapsePattern.Pattern,
                out var expandPatternObject) ||
            expandPatternObject is not ExpandCollapsePattern expandPattern)
        {
            throw new InvalidOperationException(
                "The Tools menu does not expose ExpandCollapse.");
        }

        expandPattern.Expand();
        var item = await WaitForAutomationDescendantByIdAsync(
            tools,
            automationId,
            ControlType.MenuItem,
            timeout);
        InvokeAutomationElement(item);
    }

    private static async Task<(
        NativeWindowSnapshot Window,
        ProcessIdentity Identity)> WaitForNewPuttyConfigurationAsync(
            IntPtr desktop,
            IReadOnlySet<int> previousProcessIds,
            TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            var windows = NativeMethods.EnumerateDesktopWindows(desktop)
                .Select(NativeMethods.DescribeWindow)
                .Where(window =>
                    window.Visible &&
                    !previousProcessIds.Contains(window.ProcessId) &&
                    string.Equals(
                        ProcessName(window.ProcessId),
                        "putty",
                        StringComparison.OrdinalIgnoreCase) &&
                    window.Title.Contains(
                        "PuTTY Configuration",
                        StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if (windows.Length == 1)
            {
                using var process =
                    Process.GetProcessById(windows[0].ProcessId);
                return (
                    windows[0],
                    ProcessIdentity.Capture(process));
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            "The standalone PuTTY Configuration window did not appear.");
    }

    private static string ProcessName(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return process.ProcessName;
        }
        catch (ArgumentException)
        {
            return string.Empty;
        }
    }

    private static WindowCaptureEvidence CaptureWindowHeader(
        IntPtr window,
        string outputDirectory,
        string fileName)
    {
        var snapshot = NativeMethods.DescribeWindow(window);
        if (snapshot.Bounds.Width <= 0 || snapshot.Bounds.Height <= 0)
        {
            throw new InvalidOperationException(
                "Cannot capture a zero-sized native window.");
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
                        "PrintWindow failed for the PuTTY configuration window.");
                }
            }
            finally
            {
                graphics.ReleaseHdc(deviceContext);
            }
        }

        using var header = bitmap.Clone(
            new System.Drawing.Rectangle(
                0,
                0,
                bitmap.Width,
                Math.Min(32, bitmap.Height)),
            System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        var path = Path.Combine(outputDirectory, fileName);
        header.Save(path, System.Drawing.Imaging.ImageFormat.Png);
        var sha256 = Convert.ToHexString(
            SHA256.HashData(File.ReadAllBytes(path)));
        return new WindowCaptureEvidence
        {
            FileName = fileName,
            Width = header.Width,
            Height = header.Height,
            Sha256 = sha256,
        };
    }
}
