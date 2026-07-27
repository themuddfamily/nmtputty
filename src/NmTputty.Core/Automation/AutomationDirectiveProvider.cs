using System.Globalization;

namespace NmTputty.Core.Automation;

public static class BuiltInAutomationDirectiveIds
{
    public const string Sleep = "automation.directive.sleep";
    public const string Key = "automation.directive.key";
}

public sealed class AutomationDirectiveDescriptor
{
    public const int MaximumIdentifierLength = 64;
    public const int MaximumDirectiveNameLength = 32;
    public const int MaximumDisplayNameLength = 96;

    public AutomationDirectiveDescriptor(
        string id,
        string directiveName,
        string displayName)
    {
        Id = NormalizeRequired(
            id,
            nameof(id),
            MaximumIdentifierLength);
        if (!IsStableIdentifier(Id))
        {
            throw new ArgumentException(
                "Automation-directive identifiers must use lowercase " +
                "letters, digits, periods, and hyphens.",
                nameof(id));
        }

        DirectiveName = NormalizeRequired(
                directiveName,
                nameof(directiveName),
                MaximumDirectiveNameLength)
            .ToUpperInvariant();
        if (!IsDirectiveName(DirectiveName))
        {
            throw new ArgumentException(
                "Directive names must begin with a letter and use only " +
                "letters, digits, underscores, and hyphens.",
                nameof(directiveName));
        }

        DisplayName = NormalizeRequired(
            displayName,
            nameof(displayName),
            MaximumDisplayNameLength);
    }

    public string Id { get; }

    public string DirectiveName { get; }

    public string DisplayName { get; }

    public string SyntaxPrefix => $"_{DirectiveName}:";

    public static bool IsStableIdentifier(string? value)
    {
        return value is { Length: > 0 and <= MaximumIdentifierLength } &&
            value.All(character =>
                character is >= 'a' and <= 'z' or
                >= '0' and <= '9' or
                '.' or
                '-');
    }

    public static bool IsDirectiveName(string? value)
    {
        return value is { Length: > 0 and <= MaximumDirectiveNameLength } &&
            value[0] is >= 'A' and <= 'Z' &&
            value.All(character =>
                character is >= 'A' and <= 'Z' or
                >= '0' and <= '9' or
                '_' or
                '-');
    }

    private static string NormalizeRequired(
        string value,
        string parameterName,
        int maximumLength)
    {
        ArgumentNullException.ThrowIfNull(value, parameterName);
        var normalized = value.Trim();
        if (normalized.Length == 0 ||
            normalized.Length > maximumLength ||
            normalized.Any(char.IsControl))
        {
            throw new ArgumentException(
                $"Value must contain 1 to {maximumLength} " +
                "non-control characters.",
                parameterName);
        }

        return normalized;
    }
}

public sealed class AutomationDirectiveResult
{
    public const int MaximumExpansionSteps = 16;

    public AutomationDirectiveResult(
        IReadOnlyList<TerminalAutomationStep> steps,
        string? errorCode = null)
    {
        ArgumentNullException.ThrowIfNull(steps);
        var copy = steps.ToArray();
        if (copy.Any(step => step is null))
        {
            throw new ArgumentException(
                "An automation directive returned a null step.",
                nameof(steps));
        }

        if (errorCode is null)
        {
            if (copy.Length is < 1 or > MaximumExpansionSteps)
            {
                throw new ArgumentException(
                    $"A successful automation directive must return between " +
                    $"1 and {MaximumExpansionSteps} steps.",
                    nameof(steps));
            }
        }
        else
        {
            errorCode = errorCode.Trim();
            if (!AutomationDirectiveDescriptor.IsStableIdentifier(errorCode))
            {
                throw new ArgumentException(
                    "Automation-directive error codes must be stable " +
                    "identifiers.",
                    nameof(errorCode));
            }

            if (copy.Length != 0)
            {
                throw new ArgumentException(
                    "A rejected automation directive cannot return steps.",
                    nameof(steps));
            }
        }

        Steps = copy;
        ErrorCode = errorCode;
    }

    public IReadOnlyList<TerminalAutomationStep> Steps { get; }

    public string? ErrorCode { get; }

    public bool IsSuccess => ErrorCode is null;

    public static AutomationDirectiveResult Success(
        params TerminalAutomationStep[] steps)
    {
        return new AutomationDirectiveResult(steps);
    }

    public static AutomationDirectiveResult Rejected(string errorCode)
    {
        return new AutomationDirectiveResult([], errorCode);
    }
}

public interface IAutomationDirectiveProvider
{
    AutomationDirectiveDescriptor Descriptor { get; }

    AutomationDirectiveResult Compile(string argument);
}

public sealed record AutomationDirectiveRegistration(
    AutomationDirectiveDescriptor Descriptor,
    IAutomationDirectiveProvider Provider);

public sealed class AutomationDirectiveCatalog
{
    public const int MaximumProviderCount = 32;
    private readonly IReadOnlyDictionary<string, AutomationDirectiveRegistration>
        _byDirectiveName;

    public AutomationDirectiveCatalog(
        IEnumerable<IAutomationDirectiveProvider> providers)
    {
        ArgumentNullException.ThrowIfNull(providers);
        var bounded = providers
            .Take(MaximumProviderCount + 1)
            .ToArray();
        if (bounded.Length > MaximumProviderCount)
        {
            throw new ArgumentException(
                $"An automation-directive catalog cannot exceed " +
                $"{MaximumProviderCount} entries.",
                nameof(providers));
        }

        if (bounded.Any(provider => provider is null))
        {
            throw new ArgumentException(
                "An automation-directive catalog contains a null entry.",
                nameof(providers));
        }

        var registrations = bounded
            .Select(provider => new AutomationDirectiveRegistration(
                provider.Descriptor ??
                    throw new ArgumentException(
                        "An automation-directive provider has no descriptor.",
                        nameof(providers)),
                provider))
            .ToArray();
        var duplicateId = registrations
            .GroupBy(
                registration => registration.Descriptor.Id,
                StringComparer.Ordinal)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicateId is not null)
        {
            throw new ArgumentException(
                $"Automation-directive provider '{duplicateId.Key}' is " +
                "registered more than once.",
                nameof(providers));
        }

        var duplicateName = registrations
            .GroupBy(
                registration => registration.Descriptor.DirectiveName,
                StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicateName is not null)
        {
            throw new ArgumentException(
                $"Automation directive '_{duplicateName.Key}:' is " +
                "registered more than once.",
                nameof(providers));
        }

        Registrations = registrations;
        _byDirectiveName = registrations.ToDictionary(
            registration => registration.Descriptor.DirectiveName,
            StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyList<AutomationDirectiveRegistration> Registrations
    {
        get;
    }

    public bool TryGet(
        string? directiveName,
        out AutomationDirectiveRegistration registration)
    {
        if (directiveName is null)
        {
            registration = null!;
            return false;
        }

        return _byDirectiveName.TryGetValue(
            directiveName,
            out registration!);
    }
}

public static class BuiltInAutomationDirectives
{
    public static AutomationDirectiveCatalog Catalog { get; } = new(
    [
        new SleepAutomationDirectiveProvider(),
        new KeyAutomationDirectiveProvider(),
    ]);

    private sealed class SleepAutomationDirectiveProvider
        : IAutomationDirectiveProvider
    {
        private const string InvalidDelayErrorCode =
            "automation.directive.sleep.invalid";
        private static readonly AutomationDirectiveDescriptor
            ProviderDescriptor = new(
                BuiltInAutomationDirectiveIds.Sleep,
                "SLEEP",
                "Delay script execution");

        public AutomationDirectiveDescriptor Descriptor =>
            ProviderDescriptor;

        public AutomationDirectiveResult Compile(string argument)
        {
            ArgumentNullException.ThrowIfNull(argument);
            if (!int.TryParse(
                    argument.Trim(),
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var milliseconds) ||
                milliseconds < 0 ||
                milliseconds >
                    TerminalScriptCompiler.MaximumDelayMilliseconds)
            {
                return AutomationDirectiveResult.Rejected(
                    InvalidDelayErrorCode);
            }

            return AutomationDirectiveResult.Success(
                new DelayTerminalAutomation(
                    TimeSpan.FromMilliseconds(milliseconds)));
        }
    }

    private sealed class KeyAutomationDirectiveProvider
        : IAutomationDirectiveProvider
    {
        private const string UnknownKeyErrorCode =
            "automation.directive.key.unknown";
        private static readonly AutomationDirectiveDescriptor
            ProviderDescriptor = new(
                BuiltInAutomationDirectiveIds.Key,
                "KEY",
                "Send a special key");
        private static readonly IReadOnlyDictionary<string, TerminalAutomationKey>
            KeyByName = Enum
                .GetValues<TerminalAutomationKey>()
                .ToDictionary(
                    key => key.ToString(),
                    key => key,
                    StringComparer.OrdinalIgnoreCase);

        public AutomationDirectiveDescriptor Descriptor =>
            ProviderDescriptor;

        public AutomationDirectiveResult Compile(string argument)
        {
            ArgumentNullException.ThrowIfNull(argument);
            return KeyByName.TryGetValue(
                argument.Trim(),
                out var key)
                    ? AutomationDirectiveResult.Success(
                        new SendTerminalKey(key))
                    : AutomationDirectiveResult.Rejected(
                        UnknownKeyErrorCode);
        }
    }
}
