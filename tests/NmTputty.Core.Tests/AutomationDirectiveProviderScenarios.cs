using NmTputty.Core.Automation;

namespace NmTputty.Core.Tests;

internal static class AutomationDirectiveProviderScenarios
{
    private static readonly TerminalAutomationTarget Target = new(
        Guid.Parse("f97df651-83f7-4fa4-9531-f797534e0f49"),
        OperationGeneration: 4);

    public static IReadOnlyList<(string Name, Action Test)> Cases { get; } =
    [
        ("Automation-directive descriptors and catalogs are bounded", ValidatesCatalog),
        ("Automation-directive catalogs reject ambiguous composition", RejectsInvalidCatalog),
        ("Automation-directive results enforce bounded typed expansion", ValidatesResults),
        ("Custom automation directives route through the canonical compiler", RoutesCustomDirective),
        ("Automation-provider failures redact directive arguments", RedactsProviderFailures),
        ("Automation-provider steps retain compiler safety bounds", ValidatesProviderSteps),
        ("Composed automation directives retain execution cancellation", RetainsCancellation),
    ];

    public static void RunAll()
    {
        foreach (var (_, test) in Cases)
        {
            test();
        }
    }

    private static void ValidatesCatalog()
    {
        var provider = new DelegateProvider(
            new AutomationDirectiveDescriptor(
                "automation.directive.custom",
                "  custom_step  ",
                "  Custom step  "),
            _ => AutomationDirectiveResult.Success(
                new SendTerminalKey(TerminalAutomationKey.Tab)));
        provider.ResetDescriptorReadCount();
        var catalog = new AutomationDirectiveCatalog([provider]);

        Equal(1, catalog.Registrations.Count);
        Equal(1, provider.DescriptorReadCount);
        Equal(
            "CUSTOM_STEP",
            catalog.Registrations[0].Descriptor.DirectiveName);
        Equal(
            "_CUSTOM_STEP:",
            catalog.Registrations[0].Descriptor.SyntaxPrefix);
        Equal(
            "Custom step",
            catalog.Registrations[0].Descriptor.DisplayName);
        True(catalog.TryGet("custom_step", out var registration));
        True(ReferenceEquals(provider, registration.Provider));
        True(!catalog.TryGet("missing", out _));
        True(!catalog.TryGet(null, out _));

        Throws<ArgumentException>(() =>
            _ = new AutomationDirectiveDescriptor(
                "Automation.Custom",
                "CUSTOM",
                "Custom"));
        Throws<ArgumentException>(() =>
            _ = new AutomationDirectiveDescriptor(
                "automation.custom",
                "1CUSTOM",
                "Custom"));
        Throws<ArgumentException>(() =>
            _ = new AutomationDirectiveDescriptor(
                "automation.custom",
                "CUSTOM:",
                "Custom"));
        Throws<ArgumentException>(() =>
            _ = new AutomationDirectiveDescriptor(
                "automation.custom",
                "CUSTOM",
                "Line\nbreak"));
    }

    private static void RejectsInvalidCatalog()
    {
        var first = CreateProvider(
            "automation.directive.first",
            "FIRST");
        var duplicateId = CreateProvider(
            "automation.directive.first",
            "SECOND");
        var duplicateName = CreateProvider(
            "automation.directive.second",
            "FIRST");

        Throws<ArgumentException>(() =>
            _ = new AutomationDirectiveCatalog(
                [first, duplicateId]));
        Throws<ArgumentException>(() =>
            _ = new AutomationDirectiveCatalog(
                [first, duplicateName]));
        Throws<ArgumentException>(() =>
            _ = new AutomationDirectiveCatalog(
                [first, null!]));
        Throws<ArgumentException>(() =>
            _ = new AutomationDirectiveCatalog(
                [new NullDescriptorProvider()]));
        Throws<ArgumentException>(() =>
            _ = new AutomationDirectiveCatalog(
                Enumerable
                    .Range(
                        0,
                        AutomationDirectiveCatalog.MaximumProviderCount + 1)
                    .Select(index => CreateProvider(
                        $"automation.directive.provider-{index}",
                        $"PROVIDER_{index}"))));
    }

    private static void ValidatesResults()
    {
        _ = AutomationDirectiveResult.Success(
            new SendTerminalKey(TerminalAutomationKey.Enter));
        var rejected = AutomationDirectiveResult.Rejected(
            "automation.directive.custom.invalid");
        True(!rejected.IsSuccess);
        Equal(0, rejected.Steps.Count);

        Throws<ArgumentException>(() =>
            _ = new AutomationDirectiveResult([]));
        Throws<ArgumentException>(() =>
            _ = AutomationDirectiveResult.Success(
                Enumerable
                    .Range(
                        0,
                        AutomationDirectiveResult.MaximumExpansionSteps + 1)
                    .Select(_ => (TerminalAutomationStep)
                        new SendTerminalKey(TerminalAutomationKey.Tab))
                    .ToArray()));
        Throws<ArgumentException>(() =>
            _ = new AutomationDirectiveResult(
                [null!]));
        Throws<ArgumentException>(() =>
            _ = new AutomationDirectiveResult(
                [],
                "Invalid Error"));
        Throws<ArgumentException>(() =>
            _ = new AutomationDirectiveResult(
                [new SendTerminalKey(TerminalAutomationKey.Enter)],
                "automation.directive.custom.invalid"));
    }

    private static void RoutesCustomDirective()
    {
        const string sensitiveArgument = "not-a-real-secret";
        var provider = new DelegateProvider(
            new AutomationDirectiveDescriptor(
                "automation.directive.length",
                "LENGTH",
                "Send argument length"),
            argument => AutomationDirectiveResult.Success(
                new SendTerminalText(
                    $"argument-length={argument.Length}"),
                new DelayTerminalAutomation(
                    TimeSpan.FromMilliseconds(5))));
        var unrelated = CreateProvider(
            "automation.directive.unrelated",
            "UNRELATED");
        var compiler = new TerminalScriptCompiler(
            new AutomationDirectiveCatalog(
                [provider, unrelated]));

        var plan = compiler.Compile(
            $"_length:{sensitiveArgument}\r\nnext");

        Equal(1, provider.CompileCallCount);
        Equal(0, unrelated.CompileCallCount);
        Equal(3, plan.Steps.Count);
        Equal(
            $"argument-length={sensitiveArgument.Length}",
            ((SendTerminalText)plan.Steps[0]).Text);
        Equal(
            TimeSpan.FromMilliseconds(5),
            ((DelayTerminalAutomation)plan.Steps[1]).Delay);
        Equal("next", ((SendTerminalText)plan.Steps[2]).Text);
        Equal(TimeSpan.FromMilliseconds(5), plan.TotalDelay);
    }

    private static void RedactsProviderFailures()
    {
        const string sensitiveArgument = "not-a-real-secret";
        var rejected = new DelegateProvider(
            new AutomationDirectiveDescriptor(
                "automation.directive.reject",
                "REJECT",
                "Reject a value"),
            _ => AutomationDirectiveResult.Rejected(
                "automation.directive.reject.invalid"));
        var rejectedException = ThrowsAndGet<TerminalScriptFormatException>(
            () => new TerminalScriptCompiler(
                    new AutomationDirectiveCatalog([rejected]))
                .Compile($"_REJECT:{sensitiveArgument}"));
        True(!rejectedException.Message.Contains(
            sensitiveArgument,
            StringComparison.Ordinal));
        True(rejectedException.Message.Contains(
            "automation.directive.reject.invalid",
            StringComparison.Ordinal));

        var failed = new DelegateProvider(
            new AutomationDirectiveDescriptor(
                "automation.directive.fail",
                "FAIL",
                "Fail safely"),
            argument => throw new InvalidOperationException(
                $"Provider leaked {argument}"));
        var failedException = ThrowsAndGet<TerminalScriptFormatException>(
            () => new TerminalScriptCompiler(
                    new AutomationDirectiveCatalog([failed]))
                .Compile($"_FAIL:{sensitiveArgument}"));
        True(!failedException.Message.Contains(
            sensitiveArgument,
            StringComparison.Ordinal));
        True(!failedException.Message.Contains(
            "Provider leaked",
            StringComparison.Ordinal));
        True(failedException.Message.Contains(
            "_FAIL:",
            StringComparison.Ordinal));
    }

    private static void ValidatesProviderSteps()
    {
        AssertRejectedStep(
            new SendTerminalText(string.Empty));
        AssertRejectedStep(
            new SendTerminalKey((TerminalAutomationKey)int.MaxValue));
        AssertRejectedStep(
            new DelayTerminalAutomation(
                TimeSpan.FromMilliseconds(
                    TerminalScriptCompiler.MaximumDelayMilliseconds + 1L)));
        AssertRejectedStep(
            new UnsupportedAutomationStep());

        var hourDelay = new DelegateProvider(
            new AutomationDirectiveDescriptor(
                "automation.directive.hour",
                "HOUR",
                "Delay one hour"),
            _ => AutomationDirectiveResult.Success(
                new DelayTerminalAutomation(TimeSpan.FromHours(1))));
        var exception = ThrowsAndGet<TerminalScriptFormatException>(
            () => new TerminalScriptCompiler(
                    new AutomationDirectiveCatalog([hourDelay]))
                .Compile(
                    string.Join(
                        '\n',
                        Enumerable.Repeat("_HOUR:", 25))));
        Equal(25, exception.LineNumber);

        var textBlock = new string(
            'x',
            TerminalScriptCompiler.MaximumLineCharacters);
        var expandedText = new DelegateProvider(
            new AutomationDirectiveDescriptor(
                "automation.directive.text-block",
                "TEXT_BLOCK",
                "Expand a text block"),
            _ => AutomationDirectiveResult.Success(
                new SendTerminalText(textBlock)));
        var textLineCount =
            TerminalScriptCompiler.MaximumCompiledTextCharacters /
            TerminalScriptCompiler.MaximumLineCharacters + 1;
        var textException =
            ThrowsAndGet<TerminalScriptFormatException>(
                () => new TerminalScriptCompiler(
                        new AutomationDirectiveCatalog([expandedText]))
                    .Compile(
                        string.Join(
                            '\n',
                            Enumerable.Repeat(
                                "_TEXT_BLOCK:",
                                textLineCount))));
        Equal(textLineCount, textException.LineNumber);

        var externalPlan = new TerminalAutomationPlan(
            Enumerable
                .Repeat<TerminalAutomationStep>(
                    new SendTerminalText(textBlock),
                    textLineCount)
                .ToArray(),
            TimeSpan.Zero,
            EncodedScriptBytes: 0);
        Throws<ArgumentException>(() =>
            new TerminalAutomationExecutor(new RecordingSink())
                .ExecuteAsync(externalPlan, [])
                .GetAwaiter()
                .GetResult());
    }

    private static void RetainsCancellation()
    {
        var provider = new DelegateProvider(
            new AutomationDirectiveDescriptor(
                "automation.directive.wait-send",
                "WAIT_SEND",
                "Wait then send"),
            _ => AutomationDirectiveResult.Success(
                new DelayTerminalAutomation(TimeSpan.FromSeconds(1)),
                new SendTerminalText("never-delivered")));
        var plan = new TerminalScriptCompiler(
                new AutomationDirectiveCatalog([provider]))
            .Compile("_WAIT_SEND:");
        var sink = new RecordingSink();
        using var cancellation = new CancellationTokenSource();
        var executor = new TerminalAutomationExecutor(
            sink,
            delayAsync: (_, token) =>
            {
                cancellation.Cancel();
                return new ValueTask(Task.FromCanceled(token));
            });

        var result = executor
            .ExecuteAsync(plan, [Target], cancellation.Token)
            .GetAwaiter()
            .GetResult();

        Equal(
            TerminalAutomationOutcomeKind.Cancelled,
            result.Outcomes.Single().Kind);
        Equal(0, sink.SendCallCount);
    }

    private static void AssertRejectedStep(
        TerminalAutomationStep step)
    {
        var provider = new DelegateProvider(
            new AutomationDirectiveDescriptor(
                "automation.directive.invalid-step",
                "INVALID_STEP",
                "Invalid step"),
            _ => AutomationDirectiveResult.Success(step));
        _ = ThrowsAndGet<TerminalScriptFormatException>(
            () => new TerminalScriptCompiler(
                    new AutomationDirectiveCatalog([provider]))
                .Compile("_INVALID_STEP:"));
    }

    private static DelegateProvider CreateProvider(
        string id,
        string directiveName)
    {
        return new DelegateProvider(
            new AutomationDirectiveDescriptor(
                id,
                directiveName,
                directiveName),
            _ => AutomationDirectiveResult.Success(
                new SendTerminalKey(TerminalAutomationKey.Tab)));
    }

    private static void Throws<TException>(Action action)
        where TException : Exception
    {
        _ = ThrowsAndGet<TException>(action);
    }

    private static TException ThrowsAndGet<TException>(Action action)
        where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException exception)
        {
            return exception;
        }

        throw new InvalidOperationException(
            $"Expected {typeof(TException).Name}.");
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
            throw new InvalidOperationException(
                "Expected condition to be true.");
        }
    }

    private sealed class DelegateProvider(
        AutomationDirectiveDescriptor descriptor,
        Func<string, AutomationDirectiveResult> compile)
        : IAutomationDirectiveProvider
    {
        public int DescriptorReadCount { get; private set; }

        public int CompileCallCount { get; private set; }

        public AutomationDirectiveDescriptor Descriptor
        {
            get
            {
                DescriptorReadCount++;
                return descriptor;
            }
        }

        public AutomationDirectiveResult Compile(string argument)
        {
            CompileCallCount++;
            return compile(argument);
        }

        public void ResetDescriptorReadCount()
        {
            DescriptorReadCount = 0;
        }
    }

    private sealed class NullDescriptorProvider
        : IAutomationDirectiveProvider
    {
        public AutomationDirectiveDescriptor Descriptor => null!;

        public AutomationDirectiveResult Compile(string argument)
        {
            throw new NotSupportedException();
        }
    }

    private sealed record UnsupportedAutomationStep
        : TerminalAutomationStep;

    private sealed class RecordingSink : ITerminalAutomationSink
    {
        public int SendCallCount { get; private set; }

        public ValueTask<TerminalAutomationDeliveryStatus> SendTextAsync(
            TerminalAutomationTarget target,
            ReadOnlyMemory<char> text,
            CancellationToken cancellationToken)
        {
            SendCallCount++;
            return ValueTask.FromResult(
                TerminalAutomationDeliveryStatus.Delivered);
        }

        public ValueTask<TerminalAutomationDeliveryStatus> SendKeyAsync(
            TerminalAutomationTarget target,
            TerminalAutomationKey key,
            CancellationToken cancellationToken)
        {
            SendCallCount++;
            return ValueTask.FromResult(
                TerminalAutomationDeliveryStatus.Delivered);
        }
    }
}
