using System.Windows.Automation;

namespace NmTputty.IsolatedDesktopSoak;

internal static partial class Program
{
    // Tab actions (rename, terminal settings, detach, ...) live in a context
    // menu opened from the session header's "More tab actions" button. The
    // menu is its own popup window, so search the app's desktop windows.
    internal static async Task<AutomationElement> OpenSessionTabActionAsync(
        IntPtr desktop,
        int processId,
        IntPtr mainWindow,
        string automationId,
        bool requireEnabled = true)
    {
        InvokeAutomationElement(await WaitForAutomationElementByIdAsync(
            mainWindow,
            "SessionActionsButton",
            ControlType.Button,
            LaunchTimeout));
        var deadline = DateTime.UtcNow + LaunchTimeout;
        while (DateTime.UtcNow < deadline)
        {
            foreach (var window in NativeMethods.EnumerateDesktopWindows(desktop))
            {
                _ = NativeMethods.GetWindowThreadProcessId(window, out var owner);
                if (owner != (uint)processId)
                {
                    continue;
                }

                try
                {
                    var item = AutomationElement.FromHandle(window).FindFirst(
                        TreeScope.Descendants,
                        new AndCondition(
                            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem),
                            new PropertyCondition(AutomationElement.AutomationIdProperty, automationId)));
                    if (item is null || item.Current.IsOffscreen ||
                        (requireEnabled && !item.Current.IsEnabled))
                    {
                        continue;
                    }

                    return item;
                }
                catch (ElementNotAvailableException)
                {
                }
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException($"Tab action '{automationId}' was not found.");
    }

    // Special keys are sent from the Send bar's Keys keypad popup.
    internal static async Task SendKeypadKeyAsync(
        IntPtr desktop,
        int processId,
        IntPtr mainWindow,
        string keyName)
    {
        InvokeAutomationElement(await WaitForAutomationElementByIdAsync(
            mainWindow,
            "QuickSendKeysButton",
            ControlType.Button,
            LaunchTimeout));
        var automationId = "SendKey." + keyName;
        var deadline = DateTime.UtcNow + LaunchTimeout;
        while (DateTime.UtcNow < deadline)
        {
            foreach (var window in NativeMethods.EnumerateDesktopWindows(desktop))
            {
                _ = NativeMethods.GetWindowThreadProcessId(window, out var owner);
                if (owner != (uint)processId)
                {
                    continue;
                }

                try
                {
                    var key = AutomationElement.FromHandle(window).FindFirst(
                        TreeScope.Descendants,
                        new AndCondition(
                            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                            new PropertyCondition(AutomationElement.AutomationIdProperty, automationId)));
                    if (key is null || key.Current.IsOffscreen)
                    {
                        continue;
                    }

                    InvokeAutomationElement(key);
                    return;
                }
                catch (ElementNotAvailableException)
                {
                }
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException($"Keypad key '{keyName}' was not found.");
    }
}
