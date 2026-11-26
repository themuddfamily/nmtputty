using System.Diagnostics;
using System.IO;
using NmTputty.Core.Services;

namespace NmTputty.IsolatedDesktopSoak;

internal static partial class Program
{
    private static async Task<bool> ExerciseInitialImportAsync(IntPtr desktop, string desktopName, string appPath, string appDirectory,
        string importedSessionName, int port, IDictionary<int, ProcessIdentity> appIdentities)
    {
        Console.WriteLine("VERIFY initial PuTTY import and preservation of existing workspaces");
        var workspacePath = Path.Combine(appDirectory, "nmtputty.json");
        // appDirectory was created in this run's initially empty output folder.
        // Only the two disposable workspace files are reset.
        File.Delete(workspacePath);
        File.Delete(workspacePath + ".bak");
        var launch = NativeMethods.StartOnDesktop(appPath, appDirectory, desktopName);
        Guid importedProfileId;
        using (var app = Process.GetProcessById(launch.ProcessId))
        {
            appIdentities[app.Id] = ProcessIdentity.Capture(app);
            var mainWindow = await WaitForMainWindowAsync(desktop, app, LaunchTimeout);
            await WaitForWorkspaceFeatureAsync(workspacePath, document => document.Profiles.Any(profile => profile.PuttySessionName == importedSessionName),
                "The new workspace did not automatically import the disposable PuTTY configuration.");
            var imported = await new JsonWorkspaceStore(workspacePath).LoadAsync();
            importedProfileId = imported.Profiles.Single(profile => profile.PuttySessionName == importedSessionName).Id;
            if (imported.OpenSessions.Count != 0 || imported.Profiles.Any(profile => profile.AutoLoginEnabled || !string.IsNullOrEmpty(profile.StartupScript)) ||
                NativeMethods.FindHostedPuttyWindows(mainWindow, app.Id).Length != 0)
                throw new InvalidOperationException("Initial import started a terminal or enabled imported automation.");
            await ExerciseHelpUpdateDialogsAsync(desktop, app.Id, mainWindow);
            _ = NativeMethods.PostMessage(mainWindow, NativeMethods.WmClose, IntPtr.Zero, IntPtr.Zero);
            if (!await WaitForExitAsync(app, TimeSpan.FromSeconds(30)) || app.ExitCode != 0) throw new InvalidOperationException("The initial-import application did not close normally.");
            appIdentities.Remove(app.Id);
        }

        var newSourceName = "NMTInitialImportProbe" + Guid.NewGuid().ToString("N");
        try
        {
            CreateAutomationPuttySession(newSourceName, port);
            var secondLaunch = NativeMethods.StartOnDesktop(appPath, appDirectory, desktopName);
            using var app = Process.GetProcessById(secondLaunch.ProcessId);
            appIdentities[app.Id] = ProcessIdentity.Capture(app);
            var mainWindow = await WaitForMainWindowAsync(desktop, app, LaunchTimeout);
            await WaitForAutomationElementByIdAsync(mainWindow, "ServerSearchTextBox", System.Windows.Automation.ControlType.Edit, LaunchTimeout);
            _ = NativeMethods.PostMessage(mainWindow, NativeMethods.WmClose, IntPtr.Zero, IntPtr.Zero);
            if (!await WaitForExitAsync(app, TimeSpan.FromSeconds(30)) || app.ExitCode != 0) throw new InvalidOperationException("The existing-workspace application did not close normally.");
            appIdentities.Remove(app.Id);
            var restored = await new JsonWorkspaceStore(workspacePath).LoadAsync();
            if (!restored.Profiles.Any(profile => profile.Id == importedProfileId && profile.PuttySessionName == importedSessionName) ||
                restored.Profiles.Any(profile => profile.PuttySessionName == newSourceName))
                throw new InvalidOperationException("An existing workspace was automatically reimported or lost its stable profile identity.");
            return true;
        }
        finally { DeleteDisposablePuttySession(newSourceName); }
    }
}
