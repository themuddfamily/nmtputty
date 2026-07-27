using System.Diagnostics;
using System.IO;
using System.Windows.Automation;
using NmTputty.Core.Commands;
using NmTputty.Core.Models;
using NmTputty.Core.Services;

namespace NmTputty.IsolatedDesktopSoak;

internal static partial class Program
{
    private static async Task<ConnectionSourcesEvidence>
        ExerciseConnectionSourcesAsync(
            IntPtr desktop,
            IntPtr harnessDesktop,
            string desktopName,
            string appPath,
            string appDirectory,
            string puttyPath,
            IDictionary<int, ProcessIdentity> appIdentities)
    {
        await WriteConnectionSourcesWorkspaceAsync(
            appDirectory,
            puttyPath);
        return await RunOnDesktopStaThreadAsync(
            desktop,
            () => RunConnectionSourcesLifecycleAsync(
                desktop,
                harnessDesktop,
                desktopName,
                appPath,
                appDirectory,
                appIdentities));
    }

    private static async Task<ConnectionSourcesEvidence>
        RunConnectionSourcesLifecycleAsync(
            IntPtr desktop,
            IntPtr harnessDesktop,
            string desktopName,
            string appPath,
            string appDirectory,
            IDictionary<int, ProcessIdentity> appIdentities)
    {
        if (NativeMethods.GetThreadDesktop(
                NativeMethods.GetCurrentThreadId()) != desktop)
        {
            throw new InvalidOperationException(
                "The connection-source UI Automation worker is not on the " +
                "isolated desktop.");
        }

        var evidence = new ConnectionSourcesEvidence
        {
            UsedIsolatedDesktop = true,
        };
        var started = NativeMethods.StartOnDesktop(
            appPath,
            appDirectory,
            desktopName);
        using var app = Process.GetProcessById(started.ProcessId);
        appIdentities[app.Id] = ProcessIdentity.Capture(app);
        evidence.ApplicationProcessId = app.Id;
        var mainWindow = await WaitForMainWindowAsync(
            desktop,
            app,
            LaunchTimeout);
        evidence.MainWindowHandle =
            NativeMethods.FormatHandle(mainWindow);
        RequireCommandPaletteIsolation(
            desktop,
            harnessDesktop,
            mainWindow);

        try
        {
            var palette = await OpenCommandPaletteAsync(
                desktop,
                app.Id,
                mainWindow,
                LaunchTimeout);
            await SetCommandPaletteSearchAsync(
                palette,
                "import reload saved sessions",
                LaunchTimeout);
            var sourceState = await WaitForCommandPaletteStateAsync(
                palette,
                "2 matching commands",
                "Import or reload KiTTY sessions",
                runEnabled: true,
                LaunchTimeout);
            evidence.InitialSelection =
                sourceState.Selection.Single();
            var controls = await ReadCommandPaletteControlsAsync(
                palette,
                LaunchTimeout);
            var sourceItems = controls.List.FindAll(
                TreeScope.Descendants,
                new PropertyCondition(
                    AutomationElement.ControlTypeProperty,
                    ControlType.ListItem));
            evidence.SourceCommandNames = Enumerable
                .Range(0, sourceItems.Count)
                .Select(index => sourceItems[index].Current.Name)
                .ToArray();
            if (!evidence.SourceCommandNames.SequenceEqual(
                [
                    "Import or reload KiTTY sessions",
                    "Import or reload PuTTY sessions",
                ],
                StringComparer.Ordinal))
            {
                throw new InvalidOperationException(
                    "The composed connection-source catalog lost its " +
                    "command-palette entries.");
            }

            await SetCommandPaletteSearchAsync(
                palette,
                ShellCommandIds.ServerImportPuttySessions,
                LaunchTimeout);
            var idState = await WaitForCommandPaletteStateAsync(
                palette,
                "1 matching command",
                "Import or reload PuTTY sessions",
                runEnabled: true,
                LaunchTimeout);
            evidence.StableIdSearchSelection =
                idState.Selection.Single();
            InvokeAutomationElement(idState.Cancel);
            await WaitForConditionAsync(
                () => !NativeMethods.IsWindow(palette),
                LaunchTimeout,
                "The connection-source palette did not close.");

            var workspace = await new JsonWorkspaceStore(
                    Path.Combine(appDirectory, "nmtputty.json"))
                .LoadAsync();
            evidence.WorkspaceSchemaVersion = workspace.SchemaVersion;
            evidence.WorkspaceRemainedEmpty =
                workspace.Profiles.Count == 0 &&
                workspace.Folders.Count == 0;
            if (evidence.WorkspaceSchemaVersion !=
                    WorkspaceDocument.CurrentSchemaVersion ||
                !evidence.WorkspaceRemainedEmpty)
            {
                throw new InvalidOperationException(
                    "Inspecting the connection-source catalog changed the " +
                    "workspace.");
            }
        }
        finally
        {
            if (!app.HasExited)
            {
                evidence.ExitCode =
                    await CloseCommandPaletteApplicationAsync(
                        app,
                        mainWindow,
                        appIdentities);
            }
        }

        return evidence;
    }

    private static async Task WriteConnectionSourcesWorkspaceAsync(
        string appDirectory,
        string puttyPath)
    {
        var document = new WorkspaceDocument
        {
            Settings = new WorkspaceSettings
            {
                PuttyPath = puttyPath,
                Theme = "Dark",
                ConfirmBeforeClosingSessions = false,
                RestoreOpenSessions = false,
                ShowServerTree = false,
            },
            ShellPreferences = new ShellPreferences
            {
                ShowStartPage = false,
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
}

internal sealed class ConnectionSourcesEvidence
{
    public bool UsedIsolatedDesktop { get; set; }

    public int ApplicationProcessId { get; set; }

    public string MainWindowHandle { get; set; } = string.Empty;

    public string InitialSelection { get; set; } = string.Empty;

    public string[] SourceCommandNames { get; set; } = [];

    public string StableIdSearchSelection { get; set; } = string.Empty;

    public int WorkspaceSchemaVersion { get; set; }

    public bool WorkspaceRemainedEmpty { get; set; }

    public int ExitCode { get; set; }
}
