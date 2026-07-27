using System.Collections.ObjectModel;
using System.Text.RegularExpressions;

namespace NmTputty.Core.Terminal;

[Flags]
public enum TerminalBackendCapability
{
    None = 0,
    Launch = 1 << 0,
    Attach = 1 << 1,
    Detach = 1 << 2,
    Resize = 1 << 3,
    SendText = 1 << 4,
    SendSpecialKey = 1 << 5,
    NativeMenu = 1 << 6,
    Reconnect = 1 << 7,
    Palette = 1 << 8,
    NativeSettings = 1 << 9,
}

public enum TerminalBackendAction
{
    Launch,
    Attach,
    Detach,
    Resize,
    SendText,
    SendSpecialKey,
    ShowNativeMenu,
    ChangeNativeSettings,
    Reconnect,
    ApplyPalette,
}

public readonly record struct TerminalBackendActionAvailability(
    TerminalBackendAction Action,
    TerminalBackendCapability RequiredCapabilities,
    bool IsAvailable);

public static class TerminalBackendActionPolicy
{
    public static TerminalBackendActionAvailability Evaluate(
        TerminalBackendDescriptor descriptor,
        TerminalBackendAction action)
    {
        ArgumentNullException.ThrowIfNull(descriptor);

        var required = action switch
        {
            TerminalBackendAction.Launch => TerminalBackendCapability.Launch,
            TerminalBackendAction.Attach =>
                TerminalBackendCapability.Attach | TerminalBackendCapability.Detach,
            TerminalBackendAction.Detach => TerminalBackendCapability.Detach,
            TerminalBackendAction.Resize => TerminalBackendCapability.Resize,
            TerminalBackendAction.SendText => TerminalBackendCapability.SendText,
            TerminalBackendAction.SendSpecialKey =>
                TerminalBackendCapability.SendText | TerminalBackendCapability.SendSpecialKey,
            TerminalBackendAction.ShowNativeMenu => TerminalBackendCapability.NativeMenu,
            TerminalBackendAction.ChangeNativeSettings =>
                TerminalBackendCapability.NativeSettings,
            TerminalBackendAction.Reconnect => TerminalBackendCapability.Reconnect,
            TerminalBackendAction.ApplyPalette => TerminalBackendCapability.Palette,
            _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
        };

        return new TerminalBackendActionAvailability(
            action,
            required,
            descriptor.Supports(required));
    }
}

public enum TerminalBackendSelectionStatus
{
    Selected,
    Defaulted,
    Unavailable,
}

public sealed record TerminalBackendSelection(
    string? RequestedId,
    TerminalBackendSelectionStatus Status,
    TerminalBackendDescriptor? Backend)
{
    public bool CanLaunch => Backend is { } backend
        && TerminalBackendActionPolicy
            .Evaluate(backend, TerminalBackendAction.Launch)
            .IsAvailable;
}

public static class TerminalBackendSelectionPolicy
{
    public static TerminalBackendSelection Select(
        TerminalBackendCatalog catalog,
        string? requestedId)
    {
        ArgumentNullException.ThrowIfNull(catalog);

        if (string.IsNullOrWhiteSpace(requestedId))
        {
            return new TerminalBackendSelection(
                requestedId,
                TerminalBackendSelectionStatus.Defaulted,
                catalog.Default);
        }

        if (requestedId.Length > TerminalBackendDescriptor.MaximumIdentifierInputLength)
        {
            return new TerminalBackendSelection(
                requestedId,
                TerminalBackendSelectionStatus.Unavailable,
                null);
        }

        if (catalog.TryGet(requestedId, out var backend))
        {
            return new TerminalBackendSelection(
                requestedId,
                TerminalBackendSelectionStatus.Selected,
                backend);
        }

        return new TerminalBackendSelection(
            requestedId,
            TerminalBackendSelectionStatus.Unavailable,
            null);
    }
}

public sealed record TerminalBackendDescriptor
{
    public const int MaximumIdentifierInputLength = 128;
    public const int MaximumDisplayNameInputLength = 160;
    public const int MaximumWindowClassNameInputLength = 256;

    private static readonly Regex IdentifierPattern = new(
        "^[a-z0-9](?:[a-z0-9.-]{0,62}[a-z0-9])?$",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private const TerminalBackendCapability KnownCapabilities =
        TerminalBackendCapability.Launch
        | TerminalBackendCapability.Attach
        | TerminalBackendCapability.Detach
        | TerminalBackendCapability.Resize
        | TerminalBackendCapability.SendText
        | TerminalBackendCapability.SendSpecialKey
        | TerminalBackendCapability.NativeMenu
        | TerminalBackendCapability.Reconnect
        | TerminalBackendCapability.Palette
        | TerminalBackendCapability.NativeSettings;

    public TerminalBackendDescriptor(
        string id,
        string displayName,
        TerminalBackendCapability capabilities,
        string? windowClassName = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);

        if (id.Length > MaximumIdentifierInputLength)
        {
            throw new ArgumentOutOfRangeException(
                nameof(id),
                $"Backend identifier input cannot exceed {MaximumIdentifierInputLength} characters.");
        }

        if (displayName.Length > MaximumDisplayNameInputLength)
        {
            throw new ArgumentOutOfRangeException(
                nameof(displayName),
                $"Backend display-name input cannot exceed {MaximumDisplayNameInputLength} characters.");
        }

        if (windowClassName?.Length >
            MaximumWindowClassNameInputLength)
        {
            throw new ArgumentOutOfRangeException(
                nameof(windowClassName),
                $"Window-class input cannot exceed " +
                $"{MaximumWindowClassNameInputLength} characters.");
        }

        var normalizedId = id.Trim().ToLowerInvariant();
        if (!IdentifierPattern.IsMatch(normalizedId))
        {
            throw new ArgumentException(
                "Backend identifiers must contain only lower-case letters, digits, dots, or hyphens.",
                nameof(id));
        }

        var normalizedDisplayName = displayName.Trim();
        if (normalizedDisplayName.Length > 80)
        {
            throw new ArgumentOutOfRangeException(
                nameof(displayName),
                "Backend display names cannot exceed 80 characters.");
        }

        if ((capabilities & ~KnownCapabilities) != 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(capabilities),
                "The descriptor contains an unknown terminal capability.");
        }

        if (capabilities.HasFlag(TerminalBackendCapability.Attach)
            && !capabilities.HasFlag(TerminalBackendCapability.Detach))
        {
            throw new ArgumentException(
                "A backend that can attach must also support non-destructive detach.",
                nameof(capabilities));
        }

        if (capabilities.HasFlag(TerminalBackendCapability.SendSpecialKey)
            && !capabilities.HasFlag(TerminalBackendCapability.SendText))
        {
            throw new ArgumentException(
                "Special-key delivery requires the terminal text-delivery channel.",
                nameof(capabilities));
        }

        string? normalizedWindowClassName = null;
        if (windowClassName is not null)
        {
            normalizedWindowClassName = windowClassName.Trim();
            if (normalizedWindowClassName.Length == 0 ||
                normalizedWindowClassName.Any(char.IsControl))
            {
                throw new ArgumentException(
                    "A native window class must be a non-empty, " +
                    "single-line value.",
                    nameof(windowClassName));
            }
        }

        Id = normalizedId;
        DisplayName = normalizedDisplayName;
        Capabilities = capabilities;
        WindowClassName = normalizedWindowClassName;
    }

    public string Id { get; }

    public string DisplayName { get; }

    public TerminalBackendCapability Capabilities { get; }

    public string? WindowClassName { get; }

    public bool Supports(TerminalBackendCapability required)
    {
        return required != TerminalBackendCapability.None
            && (required & ~KnownCapabilities) == 0
            && (Capabilities & required) == required;
    }

    public override string ToString() => $"{DisplayName} ({Id})";
}

public sealed class TerminalBackendCatalog
{
    public const int MaximumBackends = 32;

    private readonly ReadOnlyDictionary<string, TerminalBackendDescriptor> _byId;
    private readonly ReadOnlyCollection<TerminalBackendDescriptor> _all;

    public TerminalBackendCatalog(
        IEnumerable<TerminalBackendDescriptor> descriptors,
        string defaultBackendId)
    {
        ArgumentNullException.ThrowIfNull(descriptors);
        ArgumentException.ThrowIfNullOrWhiteSpace(defaultBackendId);

        if (defaultBackendId.Length > TerminalBackendDescriptor.MaximumIdentifierInputLength)
        {
            throw new ArgumentOutOfRangeException(
                nameof(defaultBackendId),
                $"Default backend identifier cannot exceed {TerminalBackendDescriptor.MaximumIdentifierInputLength} characters.");
        }

        var byId = new Dictionary<string, TerminalBackendDescriptor>(
            StringComparer.OrdinalIgnoreCase);
        var ordered = new List<TerminalBackendDescriptor>();

        foreach (var descriptor in descriptors)
        {
            ArgumentNullException.ThrowIfNull(descriptor);
            if (byId.Count >= MaximumBackends)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(descriptors),
                    $"No more than {MaximumBackends} terminal backends can be registered.");
            }

            if (!byId.TryAdd(descriptor.Id, descriptor))
            {
                throw new ArgumentException(
                    $"Terminal backend '{descriptor.Id}' is registered more than once.",
                    nameof(descriptors));
            }

            ordered.Add(descriptor);
        }

        if (byId.Count == 0)
        {
            throw new ArgumentException(
                "At least one terminal backend must be registered.",
                nameof(descriptors));
        }

        if (!byId.TryGetValue(defaultBackendId.Trim(), out var defaultBackend))
        {
            throw new ArgumentException(
                $"Default terminal backend '{defaultBackendId}' is not registered.",
                nameof(defaultBackendId));
        }

        _byId = new ReadOnlyDictionary<string, TerminalBackendDescriptor>(byId);
        _all = ordered.AsReadOnly();
        Default = defaultBackend;
    }

    public TerminalBackendDescriptor Default { get; }

    public IReadOnlyList<TerminalBackendDescriptor> All => _all;

    public bool TryGet(
        string? backendId,
        out TerminalBackendDescriptor descriptor)
    {
        if (string.IsNullOrWhiteSpace(backendId))
        {
            descriptor = Default;
            return true;
        }

        return _byId.TryGetValue(backendId.Trim(), out descriptor!);
    }

    public TerminalBackendDescriptor GetRequired(string? backendId)
    {
        if (TryGet(backendId, out var descriptor))
        {
            return descriptor;
        }

        throw new KeyNotFoundException(
            $"Terminal backend '{backendId}' is not registered.");
    }
}
