using NmTputty.Core.Automation;

namespace NmTputty.Core.Tests;

internal static class TerminalScriptCompilerScenarios
{
    public static IReadOnlyList<(string Name, Action Test)> Cases { get; } =
    [
        ("Terminal script preserves a missing final line ending", PreservesMissingFinalEnding),
        ("Terminal script preserves blank and trailing lines", PreservesBlankLines),
        ("Terminal script compiles delays and named keys", CompilesInternalCommands),
        ("Control macros preserve exact control bytes and quick-send semantics", CompilesControlMacros),
        ("Terminal script accepts CR LF and CRLF endings", AcceptsLineEndingForms),
        ("Terminal script rejects invalid commands and bounds", RejectsInvalidInput),
        ("Terminal script text diagnostics are redacted", RedactsTextDiagnostics),
    ];

    public static void RunAll()
    {
        foreach (var (_, test) in Cases)
        {
            test();
        }
    }

    private static void PreservesMissingFinalEnding()
    {
        var plan = new TerminalScriptCompiler().Compile(
            "echo one\r\necho two");

        Equal(3, plan.Steps.Count);
        Equal("echo one", Text(plan.Steps[0]));
        Equal(TerminalAutomationKey.Enter, Key(plan.Steps[1]));
        Equal("echo two", Text(plan.Steps[2]));
    }

    private static void PreservesBlankLines()
    {
        foreach (var script in new[]
                 {
                     "first\r\n\r\n",
                     "first\n\n",
                     "first\r\r",
                 })
        {
            var plan = new TerminalScriptCompiler().Compile(script);

            Equal(3, plan.Steps.Count);
            Equal("first", Text(plan.Steps[0]));
            Equal(TerminalAutomationKey.Enter, Key(plan.Steps[1]));
            Equal(TerminalAutomationKey.Enter, Key(plan.Steps[2]));
        }
    }

    private static void CompilesInternalCommands()
    {
        var plan = new TerminalScriptCompiler().Compile(
            "_SLEEP:2000\r\n_KEY:Escape\r\nlast");

        Equal(3, plan.Steps.Count);
        Equal(TimeSpan.FromSeconds(2), Delay(plan.Steps[0]));
        Equal(TerminalAutomationKey.Escape, Key(plan.Steps[1]));
        Equal("last", Text(plan.Steps[2]));
        Equal(TimeSpan.FromSeconds(2), plan.TotalDelay);
    }

    private static void AcceptsLineEndingForms()
    {
        var plan = new TerminalScriptCompiler().Compile("a\nb\rc\r\nd");

        Equal(7, plan.Steps.Count);
        Equal("a", Text(plan.Steps[0]));
        Equal(TerminalAutomationKey.Enter, Key(plan.Steps[1]));
        Equal("b", Text(plan.Steps[2]));
        Equal(TerminalAutomationKey.Enter, Key(plan.Steps[3]));
        Equal("c", Text(plan.Steps[4]));
        Equal(TerminalAutomationKey.Enter, Key(plan.Steps[5]));
        Equal("d", Text(plan.Steps[6]));
    }

    private static void CompilesControlMacros()
    {
        var compiler = new TerminalScriptCompiler();
        for (var index = 0; index < 26; index++)
        {
            var name = "Ctrl+" + (char)('A' + index);
            var plan = compiler.Compile("_KEY:" + name);
            var key = Key(plan.Steps.Single());
            Equal(name, TerminalAutomationKeys.DisplayName(key));
            True(TerminalAutomationKeys.TryGetControlCharacter(key, out var value));
            Equal((char)(index + 1), value);
            Equal(key, Key(QuickSendPlan.Create(name, compiler).Steps.Single()));
        }

        foreach (var (name, value) in new[]
        {
            ("Ctrl+Space", 0), ("Ctrl+[", 27), ("Ctrl+\\", 28),
            ("Ctrl+]", 29), ("Ctrl+^", 30), ("Ctrl+_", 31),
        })
        {
            var key = Key(compiler.Compile("_KEY:" + name).Steps.Single());
            True(TerminalAutomationKeys.TryGetControlCharacter(key, out var actual));
            Equal((char)value, actual);
        }

        True(!TerminalAutomationKeys.TryParse("999", out _));
        True(!TerminalAutomationKeys.TryParse("0", out _));
        True(!TerminalAutomationKeys.TryParse("Ctrl+Alt+Delete", out _));
        True(!TerminalAutomationKeys.TryParse("Enter,Escape", out _));
        True(Throws<ArgumentException>(() => QuickSendPlan.Create("first\nsecond", compiler)));
        Equal(2, QuickSendPlan.Create("_command", compiler).Steps.Count);
        var command = QuickSendPlan.Create("printf hello", compiler);
        Equal("printf hello", Text(command.Steps[0]));
        Equal(TerminalAutomationKey.Enter, Key(command.Steps[1]));
        Equal(TimeSpan.FromSeconds(1), Delay(QuickSendPlan.Create("_SLEEP:1000", compiler).Steps.Single()));
    }

    private static void RejectsInvalidInput()
    {
        True(Throws<TerminalScriptFormatException>(
            () => new TerminalScriptCompiler().Compile("_KEY:NotAKey")));
        True(Throws<TerminalScriptFormatException>(
            () => new TerminalScriptCompiler().Compile("_UNKNOWN:value")));
        True(Throws<TerminalScriptFormatException>(
            () => new TerminalScriptCompiler().Compile("_SLEEP:3600001")));
        True(Throws<TerminalScriptFormatException>(
            () => new TerminalScriptCompiler().Compile("\uD800")));
        True(Throws<ArgumentOutOfRangeException>(
            () => new TerminalScriptCompiler().Compile(
                new string('x', TerminalScriptCompiler.MaximumEncodedBytes + 1))));
    }

    private static void RedactsTextDiagnostics()
    {
        const string sensitive = "not-a-real-password";
        var step = new SendTerminalText(sensitive);
        var rendered = step.ToString();

        True(!rendered.Contains(sensitive, StringComparison.Ordinal));
        True(rendered.Contains(
            sensitive.Length.ToString(),
            StringComparison.Ordinal));
    }

    private static string Text(TerminalAutomationStep step)
    {
        return step is SendTerminalText text
            ? text.Text
            : throw new InvalidOperationException(
                $"Expected a text step, received '{step.GetType().Name}'.");
    }

    private static TerminalAutomationKey Key(TerminalAutomationStep step)
    {
        return step is SendTerminalKey key
            ? key.Key
            : throw new InvalidOperationException(
                $"Expected a key step, received '{step.GetType().Name}'.");
    }

    private static TimeSpan Delay(TerminalAutomationStep step)
    {
        return step is DelayTerminalAutomation delay
            ? delay.Delay
            : throw new InvalidOperationException(
                $"Expected a delay step, received '{step.GetType().Name}'.");
    }

    private static bool Throws<TException>(Action action)
        where TException : Exception
    {
        try
        {
            action();
            return false;
        }
        catch (TException)
        {
            return true;
        }
    }

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException(
                $"Expected '{expected}', but received '{actual}'.");
        }
    }

    private static void True(bool condition)
    {
        if (!condition)
        {
            throw new InvalidOperationException("Expected condition to be true.");
        }
    }
}
