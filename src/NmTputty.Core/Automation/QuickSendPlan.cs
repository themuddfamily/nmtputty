namespace NmTputty.Core.Automation;

public static class QuickSendPlan
{
    public static TerminalAutomationPlan Create(string text, TerminalScriptCompiler compiler)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(compiler);
        if (text.Length > TerminalScriptCompiler.MaximumLineCharacters)
        {
            throw new ArgumentOutOfRangeException(nameof(text), "Quick Send text is too long.");
        }

        if (text.Contains('\r') || text.Contains('\n'))
        {
            throw new ArgumentException("Use Send Script for multiple lines.", nameof(text));
        }

        if (TerminalAutomationKeys.TryParse(text, out var key))
        {
            return new TerminalAutomationPlan([new SendTerminalKey(key)], TimeSpan.Zero, 0);
        }

        // Directives are explicit. Ordinary text is submitted as one command.
        return compiler.Compile(text.StartsWith('_') && text.Contains(':') ? text : text + "\r\n");
    }
}
