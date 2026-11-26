using System.Text;

namespace NmTputty.Core.Automation;

public enum TerminalAutomationKey
{
    Enter,
    Escape,
    Tab,
    Backspace,
    Delete,
    Up,
    Down,
    Left,
    Right,
    Home,
    End,
    PageUp,
    PageDown,
    Insert,
    F1,
    F2,
    F3,
    F4,
    F5,
    F6,
    F7,
    F8,
    F9,
    F10,
    F11,
    F12,
    CtrlA,
    CtrlB,
    CtrlC,
    CtrlD,
    CtrlE,
    CtrlF,
    CtrlG,
    CtrlH,
    CtrlI,
    CtrlJ,
    CtrlK,
    CtrlL,
    CtrlM,
    CtrlN,
    CtrlO,
    CtrlP,
    CtrlQ,
    CtrlR,
    CtrlS,
    CtrlT,
    CtrlU,
    CtrlV,
    CtrlW,
    CtrlX,
    CtrlY,
    CtrlZ,
    CtrlSpace,
    CtrlOpenBracket,
    CtrlBackslash,
    CtrlCloseBracket,
    CtrlCaret,
    CtrlUnderscore,
}

public abstract record TerminalAutomationStep;

public sealed record SendTerminalText(string Text) : TerminalAutomationStep
{
    public override string ToString()
    {
        return $"SendTerminalText(Length={Text?.Length ?? 0})";
    }
}

public sealed record SendTerminalKey(TerminalAutomationKey Key)
    : TerminalAutomationStep;

public sealed record DelayTerminalAutomation(TimeSpan Delay)
    : TerminalAutomationStep;

public sealed record TerminalAutomationPlan(
    IReadOnlyList<TerminalAutomationStep> Steps,
    TimeSpan TotalDelay,
    int EncodedScriptBytes);

public sealed class TerminalScriptFormatException(
    int lineNumber,
    string message)
    : FormatException($"Script line {lineNumber}: {message}")
{
    public int LineNumber { get; } = lineNumber;
}

public sealed class TerminalScriptCompiler
{
    public const int MaximumEncodedBytes = 1024 * 1024;
    public const int MaximumLines = 10_000;
    public const int MaximumLineCharacters = 16_384;
    public const int MaximumSteps = 20_000;
    public const int MaximumCompiledTextCharacters = 1024 * 1024;
    public const int MaximumDelayMilliseconds = 60 * 60 * 1000;
    public static readonly TimeSpan MaximumTotalDelay = TimeSpan.FromHours(24);

    private static readonly UTF8Encoding StrictUtf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);

    private readonly AutomationDirectiveCatalog _directives;

    public TerminalScriptCompiler(
        AutomationDirectiveCatalog? directives = null)
    {
        _directives = directives ?? BuiltInAutomationDirectives.Catalog;
    }

    public TerminalAutomationPlan Compile(string? script)
    {
        script ??= string.Empty;

        int encodedBytes;
        try
        {
            encodedBytes = StrictUtf8.GetByteCount(script);
        }
        catch (EncoderFallbackException exception)
        {
            throw new TerminalScriptFormatException(
                1,
                $"the script contains invalid Unicode ({exception.Message}).");
        }

        if (encodedBytes > MaximumEncodedBytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(script),
                $"A script cannot exceed {MaximumEncodedBytes} encoded bytes.");
        }

        var steps = new List<TerminalAutomationStep>();
        var totalDelay = TimeSpan.Zero;
        var totalTextCharacters = 0;
        var lineNumber = 0;

        foreach (var line in EnumerateLines(script))
        {
            lineNumber++;
            if (lineNumber > MaximumLines)
            {
                throw new TerminalScriptFormatException(
                    lineNumber,
                    $"the script cannot exceed {MaximumLines} lines.");
            }

            if (line.Text.Length > MaximumLineCharacters)
            {
                throw new TerminalScriptFormatException(
                    lineNumber,
                    $"a line cannot exceed {MaximumLineCharacters} characters.");
            }

            if (TryCompileDirective(
                    line.Text,
                    lineNumber,
                    steps,
                    ref totalDelay,
                    ref totalTextCharacters))
            {
                EnsureStepLimit(steps.Count, lineNumber);
                continue;
            }

            if (LooksLikeUnknownInternalCommand(line.Text))
            {
                throw new TerminalScriptFormatException(
                    lineNumber,
                    "the internal command is not recognized.");
            }

            if (line.Text.Length > 0)
            {
                AddTextCharacters(
                    line.Text.Length,
                    lineNumber,
                    ref totalTextCharacters);
                steps.Add(new SendTerminalText(line.Text));
            }

            if (line.HasTerminator)
            {
                steps.Add(new SendTerminalKey(TerminalAutomationKey.Enter));
            }

            EnsureStepLimit(steps.Count, lineNumber);
        }

        return new TerminalAutomationPlan(
            steps.ToArray(),
            totalDelay,
            encodedBytes);
    }

    private bool TryCompileDirective(
        string line,
        int lineNumber,
        ICollection<TerminalAutomationStep> steps,
        ref TimeSpan totalDelay,
        ref int totalTextCharacters)
    {
        if (!TryParseDirective(
                line,
                out var directiveName,
                out var argument))
        {
            return false;
        }

        if (!_directives.TryGet(directiveName, out var registration))
        {
            throw new TerminalScriptFormatException(
                lineNumber,
                "the internal command is not recognized.");
        }

        AutomationDirectiveResult result;
        try
        {
            result = registration.Provider.Compile(argument) ??
                throw new InvalidOperationException(
                    "The automation-directive provider returned no result.");
        }
        catch (Exception exception) when (
            exception is not OutOfMemoryException)
        {
            throw new TerminalScriptFormatException(
                lineNumber,
                $"directive '{registration.Descriptor.SyntaxPrefix}' " +
                "could not compile its argument.");
        }

        if (!result.IsSuccess)
        {
            throw new TerminalScriptFormatException(
                lineNumber,
                $"directive '{registration.Descriptor.SyntaxPrefix}' " +
                $"rejected its argument ({result.ErrorCode}).");
        }

        foreach (var step in result.Steps)
        {
            ValidateProviderStep(
                step,
                lineNumber,
                ref totalDelay,
                ref totalTextCharacters);
            steps.Add(step);
        }

        return true;
    }

    private static bool LooksLikeUnknownInternalCommand(string line)
    {
        return line.Length > 2 &&
            line[0] == '_' &&
            line.Contains(':');
    }

    private static bool TryParseDirective(
        string line,
        out string directiveName,
        out string argument)
    {
        var separatorIndex = line.IndexOf(':');
        if (line.Length <= 2 ||
            line[0] != '_' ||
            separatorIndex <= 1)
        {
            directiveName = string.Empty;
            argument = string.Empty;
            return false;
        }

        directiveName = line[1..separatorIndex];
        argument = line[(separatorIndex + 1)..];
        return true;
    }

    private static void ValidateProviderStep(
        TerminalAutomationStep step,
        int lineNumber,
        ref TimeSpan totalDelay,
        ref int totalTextCharacters)
    {
        switch (step)
        {
            case SendTerminalText text
                when string.IsNullOrEmpty(text.Text) ||
                     text.Text.Length > MaximumLineCharacters:
                throw new TerminalScriptFormatException(
                    lineNumber,
                    "a directive returned invalid text.");
            case SendTerminalText text:
                AddTextCharacters(
                    text.Text.Length,
                    lineNumber,
                    ref totalTextCharacters);
                return;
            case SendTerminalKey key when !Enum.IsDefined(key.Key):
                throw new TerminalScriptFormatException(
                    lineNumber,
                    "a directive returned an invalid key.");
            case SendTerminalKey:
                return;
            case DelayTerminalAutomation delay
                when delay.Delay < TimeSpan.Zero ||
                     delay.Delay >
                     TimeSpan.FromMilliseconds(MaximumDelayMilliseconds):
                throw new TerminalScriptFormatException(
                    lineNumber,
                    "a directive returned an invalid delay.");
            case DelayTerminalAutomation delay:
                if (totalDelay > MaximumTotalDelay - delay.Delay)
                {
                    throw new TerminalScriptFormatException(
                        lineNumber,
                        $"total delay cannot exceed {MaximumTotalDelay}.");
                }

                totalDelay += delay.Delay;
                return;
            default:
                throw new TerminalScriptFormatException(
                    lineNumber,
                    "a directive returned an unsupported step.");
        }
    }

    private static void AddTextCharacters(
        int count,
        int lineNumber,
        ref int totalTextCharacters)
    {
        if (count < 0 ||
            totalTextCharacters >
                MaximumCompiledTextCharacters - count)
        {
            throw new TerminalScriptFormatException(
                lineNumber,
                $"compiled text cannot exceed " +
                $"{MaximumCompiledTextCharacters} characters.");
        }

        totalTextCharacters += count;
    }

    private static IEnumerable<ScriptLine> EnumerateLines(string script)
    {
        var start = 0;
        var index = 0;

        while (index < script.Length)
        {
            var character = script[index];
            if (character is not ('\r' or '\n'))
            {
                index++;
                continue;
            }

            yield return new ScriptLine(
                script[start..index],
                HasTerminator: true);

            if (character == '\r' &&
                index + 1 < script.Length &&
                script[index + 1] == '\n')
            {
                index += 2;
            }
            else
            {
                index++;
            }

            start = index;
        }

        if (start < script.Length)
        {
            yield return new ScriptLine(
                script[start..],
                HasTerminator: false);
        }
    }

    private static void EnsureStepLimit(int stepCount, int lineNumber)
    {
        if (stepCount > MaximumSteps)
        {
            throw new TerminalScriptFormatException(
                lineNumber,
                $"the compiled script cannot exceed {MaximumSteps} steps.");
        }
    }

    private sealed record ScriptLine(string Text, bool HasTerminator);
}
