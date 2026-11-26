using System.Windows.Automation;

namespace NmTputty.IsolatedDesktopSoak;

internal static partial class Program
{
    private static async Task ExerciseHelpUpdateDialogsAsync(IntPtr desktop, int processId, IntPtr mainWindow)
    {
        Console.WriteLine("VERIFY in-app help and update-check dialogs");
        InvokeAutomationElement(await WaitForAutomationElementByIdAsync(mainWindow, "StartPageButton", ControlType.Button, LaunchTimeout));
        foreach (var (buttonId, title) in new[]
        {
            ("StartGuideButton", "Getting started"),
            ("StartFaqButton", "Frequently asked questions"),
            ("StartUpdateButton", "Check for updates")
        })
        {
            InvokeAutomationElement(await WaitForAutomationElementByIdAsync(mainWindow, buttonId, ControlType.Button, LaunchTimeout));
            var dialog = await WaitForOwnedDialogAsync(desktop, processId, mainWindow, title, LaunchTimeout);
            if (title == "Check for updates")
            {
                var result = await WaitForAutomationElementByIdAsync(dialog, "ResultText", ControlType.Text, LaunchTimeout);
                await WaitForConditionAsync(() => !string.IsNullOrWhiteSpace(result.Current.Name) &&
                    result.Current.Name != "Checking GitHub for the latest stable release…", LaunchTimeout,
                    "The update dialog did not present a bounded success or failure result.");
            }
            else
            {
                var content = await WaitForAutomationElementByIdAsync(dialog, "ContentText", ControlType.Text, LaunchTimeout);
                if (content.Current.Name.Length < 100) throw new InvalidOperationException("The help dialog omitted its guide text.");
            }
            _ = NativeMethods.PostMessage(dialog, NativeMethods.WmClose, IntPtr.Zero, IntPtr.Zero);
            await WaitForConditionAsync(() => !NativeMethods.IsWindow(dialog), LaunchTimeout, "The help/update dialog did not close.");
        }
    }

}
