using System.Diagnostics;
using System.IO;
using System.Windows.Automation;
using NmTputty.Core.Models;
using NmTputty.Core.Services;

namespace NmTputty.IsolatedDesktopSoak;

internal static partial class Program
{
    private static async Task ExerciseFeatureShellUiAsync(IntPtr desktop, int processId, IntPtr mainWindow, string workspacePath)
    {
        Console.WriteLine("VERIFY persistent Start page");
        InvokeAutomationElement(await WaitForAutomationElementByIdAsync(mainWindow, "StartPageButton", ControlType.Button, LaunchTimeout));
        var resume = await WaitForAutomationElementByIdAsync(mainWindow, "ResumeSessionsButton", ControlType.Button, LaunchTimeout);
        if (resume.Current.IsOffscreen) throw new InvalidOperationException("The persistent Start page was not displayed with sessions open.");
        await WaitForWorkspaceFeatureAsync(workspacePath, document => document.RecentConnections.Count == 2, "Recent connections were not saved.");
        InvokeAutomationElement(resume);

        Console.WriteLine("VERIFY open-session filter and switch");
        InvokeAutomationElement(await WaitForAutomationElementByIdAsync(mainWindow, "OpenSessionsButton", ControlType.Button, LaunchTimeout));
        await SetAutomationValueByIdAsync(mainWindow, "FilterText", "Alpha", LaunchTimeout);
        await WaitForAutomationNameByIdAsync(mainWindow, "ResultText", "1 matching session(s). Double-click or press Enter to switch.", LaunchTimeout);
        InvokeAutomationElement(await WaitForAutomationElementAsync(mainWindow, "Switch to selected session", ControlType.Button, LaunchTimeout));
        var strip = await WaitForAutomationElementByIdAsync(mainWindow, "SessionTabList", ControlType.List, LaunchTimeout);
        if (!ReadSelectedAutomationItemNames(strip).SequenceEqual(new[] { AutomationAlphaTitle }))
            throw new InvalidOperationException("The filtered session pane did not switch to Alpha.");

        Console.WriteLine("VERIFY pane auto-hide and pin");
        InvokeAutomationElement(await WaitForAutomationElementAsync(mainWindow, "Pin or auto-hide Open sessions", ControlType.Button, LaunchTimeout));
        await WaitForWorkspaceFeatureAsync(workspacePath, document => document.ShellPreferences.SessionsToolPane.Mode == ToolPaneMode.AutoHide, "Auto-hide mode was not persisted.");
        InvokeAutomationElement(await WaitForAutomationElementAsync(mainWindow, "Show auto-hidden Open sessions", ControlType.Button, LaunchTimeout));
        InvokeAutomationElement(await WaitForAutomationElementAsync(mainWindow, "Pin or auto-hide Open sessions", ControlType.Button, LaunchTimeout));
        await WaitForWorkspaceFeatureAsync(workspacePath, document => document.ShellPreferences.SessionsToolPane.Mode == ToolPaneMode.Pinned, "Pin mode was not persisted.");
        await ChoosePaneOptionAsync(desktop, processId, mainWindow, "Open sessions", "Dock bottom");
        await WaitForWorkspaceFeatureAsync(workspacePath, document => document.ShellPreferences.SessionsToolPane.Dock == ToolPaneDock.Bottom, "Bottom docking was not persisted.");
        await ChoosePaneOptionAsync(desktop, processId, mainWindow, "Open sessions", "Float");
        var floating = await WaitForOwnedDialogAsync(desktop, processId, mainWindow, "Open sessions", LaunchTimeout);
        await WaitForWorkspaceFeatureAsync(workspacePath, document => document.ShellPreferences.SessionsToolPane.Mode == ToolPaneMode.Floating, "Floating mode was not persisted.");
        await SetAutomationValueByIdAsync(floating, "FilterText", "Beta", LaunchTimeout);
        await WaitForAutomationNameByIdAsync(floating, "ResultText", "1 matching session(s). Double-click or press Enter to switch.", LaunchTimeout);
        await ChoosePaneOptionAsync(desktop, processId, floating, "Open sessions", "Dock left");
        await WaitForConditionAsync(() => !NativeMethods.IsWindow(floating), LaunchTimeout, "The floating pane did not close after docking.");
        await WaitForWorkspaceFeatureAsync(workspacePath, document => document.ShellPreferences.SessionsToolPane.Mode == ToolPaneMode.Pinned && document.ShellPreferences.SessionsToolPane.Dock == ToolPaneDock.Left, "Left docking was not persisted.");
        await SetAutomationValueByIdAsync(mainWindow, "FilterText", string.Empty, LaunchTimeout);
        await WaitForAutomationNameByIdAsync(mainWindow, "ResultText", "2 matching session(s). Double-click or press Enter to switch.", LaunchTimeout);
    }

    private static async Task ChoosePaneOptionAsync(IntPtr desktop, int processId, IntPtr parent, string title, string option)
    {
        Console.WriteLine($"VERIFY pane option {option}");
        InvokeAutomationElement(await WaitForAutomationElementAsync(parent, $"{title} pane options", ControlType.Button, LaunchTimeout));
        var deadline = DateTime.UtcNow + LaunchTimeout;
        while (DateTime.UtcNow < deadline)
        {
            foreach (var window in NativeMethods.EnumerateDesktopWindows(desktop))
            {
                _ = NativeMethods.GetWindowThreadProcessId(window, out var owner);
                if (owner != (uint)processId) continue;
                try
                {
                    var root = AutomationElement.FromHandle(window);
                    var item = root.FindFirst(TreeScope.Descendants, new AndCondition(
                        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem),
                        new PropertyCondition(AutomationElement.NameProperty, option)));
                    if (item is null || item.Current.IsOffscreen) continue;
                    InvokeAutomationElement(item);
                    return;
                }
                catch (ElementNotAvailableException) { }
            }
            await Task.Delay(PollInterval);
        }
        throw new TimeoutException($"Tool-pane option '{option}' was not found.");
    }

    private static async Task WaitForWorkspaceFeatureAsync(string path, Func<WorkspaceDocument, bool> predicate, string message)
    {
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < LaunchTimeout)
        {
            try
            {
                var document = await new JsonWorkspaceStore(path).LoadAsync();
                if (predicate(document)) return;
            }
            catch (IOException) { }
            await Task.Delay(PollInterval);
        }
        throw new TimeoutException(message);
    }
}
