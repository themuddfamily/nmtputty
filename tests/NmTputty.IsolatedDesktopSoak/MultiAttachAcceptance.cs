using System.Diagnostics;
using System.IO;
using System.Windows.Automation;
using NmTputty.Core.Models;
using NmTputty.Core.Services;

namespace NmTputty.IsolatedDesktopSoak;

internal static partial class Program
{
    private static async Task<int[]> ExerciseMultiAttachAsync(IntPtr desktop, string desktopName, string appPath, string appDirectory,
        string puttyPath, string sessionName, int firstConnectionIndex, IDictionary<int, ProcessIdentity> appIdentities, IDictionary<int, ProcessIdentity> puttyIdentities)
    {
        Console.WriteLine("VERIFY multiple orphan windows attach together and survive application exit");
        var originals = new List<NativeWindowSnapshot>();
        var identities = new List<ProcessIdentity>();
        for (var index = 0; index < 2; index++)
        {
            var launch = NativeMethods.StartOnDesktop(puttyPath, Path.GetDirectoryName(puttyPath)!, desktopName, ["-load", sessionName]);
            using var process = Process.GetProcessById(launch.ProcessId);
            var identity = ProcessIdentity.Capture(process);
            puttyIdentities[process.Id] = identity;
            identities.Add(identity);
            originals.Add(await WaitForTopLevelPuttyWindowAsync(desktop, process.Id, $"NMT Acceptance Terminal {firstConnectionIndex + index}", LaunchTimeout));
        }
        var document = new WorkspaceDocument
        {
            Settings = new WorkspaceSettings { PuttyPath = puttyPath, RestoreOpenSessions = false, ConfirmBeforeClosingSessions = false },
            ShellPreferences = new ShellPreferences { ShowSidebar = false, ConfirmQuitWithOpenSessions = false }
        };
        await new JsonWorkspaceStore(Path.Combine(appDirectory, "nmtputty.json")).SaveAsync(document);
        var appLaunch = NativeMethods.StartOnDesktop(appPath, appDirectory, desktopName);
        using var app = Process.GetProcessById(appLaunch.ProcessId);
        appIdentities[app.Id] = ProcessIdentity.Capture(app);
        var mainWindow = await WaitForMainWindowAsync(desktop, app, LaunchTimeout);
        InvokeAutomationElement(await WaitForAutomationElementByIdAsync(mainWindow, "AttachPuttyWindowAccessButton", ControlType.Button, LaunchTimeout));
        var chooser = await WaitForOwnedDialogAsync(desktop, app.Id, mainWindow, "Attach terminal window", LaunchTimeout);
        var grid = await WaitForAutomationElementByIdAsync(chooser, "AttachableWindowGrid", ControlType.DataGrid, LaunchTimeout);
        if (!grid.TryGetCurrentPattern(SelectionPattern.Pattern, out var pattern) || pattern is not SelectionPattern selection || !selection.Current.CanSelectMultiple)
            throw new InvalidOperationException("The attach chooser does not support multiple selected rows.");
        var rows = grid.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.DataItem));
        if (rows.Count != 2) throw new InvalidOperationException($"The private desktop had {rows.Count} orphan rows instead of two.");
        for (var index = 0; index < rows.Count; index++)
        {
            if (!rows[index].TryGetCurrentPattern(SelectionItemPattern.Pattern, out var rowPattern) || rowPattern is not SelectionItemPattern row)
                throw new InvalidOperationException("An orphan row has no selection pattern.");
            if (index == 0) row.Select(); else row.AddToSelection();
        }
        if (selection.Current.GetSelection().Length != 2) throw new InvalidOperationException("The chooser did not highlight both orphan windows.");
        InvokeAutomationElement(await WaitForAutomationElementByIdAsync(chooser, "ConfirmAttachWindowButton", ControlType.Button, LaunchTimeout));
        await WaitForConditionAsync(() => !NativeMethods.IsWindow(chooser), LaunchTimeout, "The multi-attach chooser did not close.");
        await WaitForAutomationNameByIdAsync(mainWindow, "ApplicationStatusText", "Attached 2 window(s); 0 failed.", LaunchTimeout);
        foreach (var original in originals)
        {
            var attached = await WaitForWindowRelationshipAsync(original.Handle,
                snapshot => snapshot.Root == mainWindow && snapshot.Parent != IntPtr.Zero && (snapshot.Style & NativeMethods.WsChild) == 0,
                LaunchTimeout, "An externally owned window was not embedded by multi-attach.");
            if (attached.ProcessId != original.ProcessId) throw new InvalidOperationException("Multi-attach changed an orphan process identity.");
        }
        _ = NativeMethods.PostMessage(mainWindow, NativeMethods.WmClose, IntPtr.Zero, IntPtr.Zero);
        if (!await WaitForExitAsync(app, TimeSpan.FromSeconds(30)) || app.ExitCode != 0) throw new InvalidOperationException("The multi-attach application did not exit normally.");
        appIdentities.Remove(app.Id);
        for (var index = 0; index < originals.Count; index++)
        {
            var original = originals[index];
            if (!ProcessIdentity.IsAlive(identities[index])) throw new InvalidOperationException("Application exit terminated an externally owned terminal.");
            var restored = await WaitForWindowRelationshipAsync(original.Handle, IsTopLevelExternal, LaunchTimeout, "An attached orphan did not return to its top-level window.");
            if (restored.Style != original.Style || restored.ProcessId != original.ProcessId)
                throw new InvalidOperationException("An orphan's native style or process identity changed after detaching.");
            _ = NativeMethods.PostMessage(original.Handle, NativeMethods.WmClose, IntPtr.Zero, IntPtr.Zero);
        }
        await WaitForConditionAsync(() => identities.All(identity => !ProcessIdentity.IsAlive(identity)), LaunchTimeout, "A disposable orphan did not close after its own close command.");
        foreach (var identity in identities) puttyIdentities.Remove(identity.ProcessId);
        return identities.Select(identity => identity.ProcessId).ToArray();
    }
}
