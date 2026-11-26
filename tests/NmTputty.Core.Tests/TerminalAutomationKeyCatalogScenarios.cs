using NmTputty.Core.Automation;

namespace NmTputty.Core.Tests;

internal static class TerminalAutomationKeyCatalogScenarios
{
    public static void RunAll()
    {
        GroupsCoverEveryKeyOnce();
        SuggestsKeyLikeTokensOnly();
    }

    private static void GroupsCoverEveryKeyOnce()
    {
        var grouped = TerminalAutomationKeyCatalog.Groups.SelectMany(group => group.Keys).ToArray();
        True(grouped.Length == grouped.Distinct().Count(), "A named key appears in two keypad groups.");
        True(grouped.Order().SequenceEqual(Enum.GetValues<TerminalAutomationKey>().Order()),
            "The keypad groups do not cover every named key.");
        True(TerminalAutomationKeyCatalog.Groups.Select(group => group.Name)
                .SequenceEqual(["Navigation", "Editing", "Function", "Control"]),
            "The keypad groups are not Navigation, Editing, Function and Control.");
        foreach (var key in grouped)
        {
            // Every keypad label must be accepted back by Quick Send.
            True(TerminalAutomationKeys.TryParse(TerminalAutomationKeys.DisplayName(key), out var parsed) && parsed == key,
                $"Quick Send does not accept the keypad label for {key}.");
            var plan = QuickSendPlan.Create(TerminalAutomationKeys.DisplayName(key), new TerminalScriptCompiler());
            True(plan.Steps.Single() is SendTerminalKey sent && sent.Key == key,
                $"Quick Send does not send {key} as a key.");
        }
    }

    private static void SuggestsKeyLikeTokensOnly()
    {
        True(TerminalAutomationKeyCatalog.Suggest("esc").SequenceEqual(["Escape"]), "Esc did not suggest Escape.");
        True(TerminalAutomationKeyCatalog.Suggest("pa").SequenceEqual(["PageUp", "PageDown"]), "Pa did not suggest the page keys.");
        True(TerminalAutomationKeyCatalog.Suggest("F1").SequenceEqual(["F1", "F10", "F11", "F12"]), "F1 did not suggest F1 and F10-F12.");
        True(TerminalAutomationKeyCatalog.Suggest("ctrl+").Count == 12 &&
             TerminalAutomationKeyCatalog.Suggest("ctrl+", 40).Count == 32,
            "Ctrl+ did not suggest the bounded control combinations.");
        True(TerminalAutomationKeyCatalog.Suggest("Ctrl+C").Count == 0, "A complete key still showed suggestions.");
        foreach (var text in new[] { null, "", "e", "ls -la", "echo", "_WAIT:1", "  " })
        {
            True(TerminalAutomationKeyCatalog.Suggest(text).Count == 0, $"'{text}' suggested keys.");
        }
    }

    private static void True(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
