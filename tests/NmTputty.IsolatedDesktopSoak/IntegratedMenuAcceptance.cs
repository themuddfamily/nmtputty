using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;

namespace NmTputty.IsolatedDesktopSoak;

internal static partial class Program
{
    private static async Task<string[]> ExerciseIntegratedTerminalMenuAsync(IntPtr desktop, IntPtr mainWindow, IntPtr terminalWindow)
    {
        Console.WriteLine("VERIFY integrated native and wrapper context menu");
        var nativeMenu = GetAcceptanceSystemMenu(terminalWindow, false);
        var originalCount = GetAcceptanceMenuItemCount(nativeMenu);
        if (nativeMenu == IntPtr.Zero || originalCount < 1) throw new InvalidOperationException("The disposable PuTTY system menu was unavailable.");
        var button = await WaitForAutomationElementByIdAsync(mainWindow, "PuttySystemMenuButton", ControlType.Button, LaunchTimeout);
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = new Thread(() =>
        {
            try
            {
                if (!NativeMethods.SetThreadDesktop(desktop)) throw new Win32Exception(Marshal.GetLastWin32Error());
                if (!button.TryGetCurrentPattern(InvokePattern.Pattern, out var pattern) || pattern is not InvokePattern invoke)
                    throw new InvalidOperationException("The terminal menu button has no Invoke pattern.");
                invoke.Invoke();
                completion.TrySetResult();
            }
            catch (Exception exception) { completion.TrySetException(exception); }
        })
        { IsBackground = true };
        worker.SetApartmentState(ApartmentState.MTA);
        worker.Start();
        string[] labels = [];
        try
        {
            await WaitForConditionAsync(() => GetAcceptanceMenuItemCount(nativeMenu) == originalCount + 7,
                LaunchTimeout, "The integrated menu did not append its separator and six wrapper actions.");
            var count = GetAcceptanceMenuItemCount(nativeMenu);
            if (count > 128) throw new InvalidOperationException("The disposable menu exceeded its inspection bound.");
            labels = Enumerable.Range(0, count).Select(index =>
            {
                var text = new StringBuilder(257);
                _ = GetAcceptanceMenuString(nativeMenu, (uint)index, text, text.Capacity, 0x400);
                return text.ToString();
            }).ToArray();
            if (!labels.Contains("NMT: Duplicate tab") || !labels.Contains("NMT: Reconnect") || !labels.Contains("NMT: Close tab") ||
                !labels.Any(label => label.Contains("Settings", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("The context menu did not expose both PuTTY and wrapper actions.");
        }
        finally
        {
            _ = NativeMethods.PostMessage(mainWindow, 0x001F, IntPtr.Zero, IntPtr.Zero); // WM_CANCELMODE, targeted to the menu owner.
            await completion.Task.WaitAsync(TimeSpan.FromSeconds(15));
            await WaitForConditionAsync(() => GetAcceptanceMenuItemCount(nativeMenu) == originalCount,
                LaunchTimeout, "The temporary wrapper menu actions were not removed after cancellation.");
        }
        return labels;
    }

    [DllImport("user32.dll", EntryPoint = "GetSystemMenu")]
    private static extern IntPtr GetAcceptanceSystemMenu(IntPtr window, [MarshalAs(UnmanagedType.Bool)] bool revert);
    [DllImport("user32.dll", EntryPoint = "GetMenuItemCount")]
    private static extern int GetAcceptanceMenuItemCount(IntPtr menu);
    [DllImport("user32.dll", EntryPoint = "GetMenuStringW", CharSet = CharSet.Unicode)]
    private static extern int GetAcceptanceMenuString(IntPtr menu, uint item, StringBuilder text, int maximum, uint flags);
}
