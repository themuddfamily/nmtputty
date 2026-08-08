using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using NmTputty.App.Interop;
using NmTputty.Core.Models;
using NmTputty.Core.Services;
using NmTputty.Core.Terminal;

namespace NmTputty.App.Services;

public interface ITerminalBackendAdapter
{
    TerminalBackendDescriptor Descriptor { get; }

    string SuggestedExecutableFileName { get; }

    string BuildLaunchPreview(ConnectionProfile profile);

    ILifecycleTerminalHost CreateOwnedHost(
        string executablePath,
        ConnectionProfile profile);

    ILifecycleTerminalHost AttachExisting(
        Process process,
        IntPtr windowHandle);
}

public sealed record TerminalBackendAdapterRegistration(
    TerminalBackendDescriptor Descriptor,
    string SuggestedExecutableFileName,
    ITerminalBackendAdapter Adapter)
{
    public const int MaximumLaunchPreviewLength = 32_768;

    public string BuildLaunchPreview(ConnectionProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        RequireCapability(TerminalBackendCapability.Launch);
        var preview = Adapter.BuildLaunchPreview(profile.Copy()) ??
            throw new InvalidOperationException(
                $"Terminal backend '{Descriptor.Id}' returned a null preview.");
        if (preview.Length > MaximumLaunchPreviewLength ||
            preview.Any(character =>
                char.IsControl(character) &&
                character is not '\t'))
        {
            throw new InvalidOperationException(
                $"Terminal backend '{Descriptor.Id}' returned an invalid " +
                "launch preview.");
        }

        return preview;
    }

    public ILifecycleTerminalHost CreateOwnedHost(
        string executablePath,
        ConnectionProfile profile)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        ArgumentNullException.ThrowIfNull(profile);
        RequireCapability(TerminalBackendCapability.Launch);
        return Adapter.CreateOwnedHost(
                executablePath,
                profile.Copy()) ??
            throw new InvalidOperationException(
                $"Terminal backend '{Descriptor.Id}' returned no lifecycle host.");
    }

    public ILifecycleTerminalHost AttachExisting(
        Process process,
        IntPtr windowHandle)
    {
        ArgumentNullException.ThrowIfNull(process);
        if (windowHandle == IntPtr.Zero)
        {
            throw new ArgumentException(
                "The terminal window handle is empty.",
                nameof(windowHandle));
        }

        RequireCapability(TerminalBackendCapability.Attach);
        return Adapter.AttachExisting(process, windowHandle) ??
            throw new InvalidOperationException(
                $"Terminal backend '{Descriptor.Id}' returned no lifecycle host.");
    }

    private void RequireCapability(TerminalBackendCapability capability)
    {
        if (!Descriptor.Supports(capability))
        {
            throw new InvalidOperationException(
                $"Terminal backend '{Descriptor.Id}' does not support " +
                $"{capability}.");
        }
    }
}

public sealed class TerminalBackendAdapterCatalog
{
    public const int MaximumSuggestedExecutableFileNameLength = 128;

    private readonly ReadOnlyCollection<TerminalBackendAdapterRegistration>
        _all;
    private readonly ReadOnlyDictionary<string, TerminalBackendAdapterRegistration>
        _byId;
    private readonly ReadOnlyDictionary<string, TerminalBackendAdapterRegistration>
        _byWindowClassName;

    public TerminalBackendAdapterCatalog(
        IEnumerable<ITerminalBackendAdapter> adapters,
        string defaultBackendId)
    {
        ArgumentNullException.ThrowIfNull(adapters);

        var registrations = new List<TerminalBackendAdapterRegistration>();
        var byId = new Dictionary<string, TerminalBackendAdapterRegistration>(
            StringComparer.OrdinalIgnoreCase);
        var byWindowClassName =
            new Dictionary<string, TerminalBackendAdapterRegistration>(
                StringComparer.OrdinalIgnoreCase);

        foreach (var adapter in adapters)
        {
            ArgumentNullException.ThrowIfNull(adapter);
            var descriptor = adapter.Descriptor ??
                throw new ArgumentException(
                    "A terminal backend adapter returned a null descriptor.",
                    nameof(adapters));
            if (registrations.Count >= TerminalBackendCatalog.MaximumBackends)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(adapters),
                    $"No more than {TerminalBackendCatalog.MaximumBackends} " +
                    "terminal backend adapters can be registered.");
            }

            var executableFileName = NormalizeSuggestedExecutableFileName(
                adapter.SuggestedExecutableFileName);
            var registration = new TerminalBackendAdapterRegistration(
                descriptor,
                executableFileName,
                adapter);
            if (!byId.TryAdd(descriptor.Id, registration))
            {
                throw new ArgumentException(
                    $"Terminal backend adapter '{descriptor.Id}' is " +
                    "registered more than once.",
                    nameof(adapters));
            }

            if (descriptor.Supports(TerminalBackendCapability.Attach))
            {
                if (descriptor.WindowClassName is null)
                {
                    throw new ArgumentException(
                        $"Attachable terminal backend '{descriptor.Id}' must " +
                        "declare one native window class.",
                        nameof(adapters));
                }

                if (!byWindowClassName.TryAdd(
                        descriptor.WindowClassName,
                        registration))
                {
                    throw new ArgumentException(
                        $"Native window class '{descriptor.WindowClassName}' " +
                        "is claimed by more than one terminal backend.",
                        nameof(adapters));
                }
            }

            registrations.Add(registration);
        }

        Descriptors = new TerminalBackendCatalog(
            registrations.Select(registration => registration.Descriptor),
            defaultBackendId);
        _all = registrations.AsReadOnly();
        _byId = new ReadOnlyDictionary<string, TerminalBackendAdapterRegistration>(
            byId);
        _byWindowClassName =
            new ReadOnlyDictionary<string, TerminalBackendAdapterRegistration>(
                byWindowClassName);
        Default = _byId[Descriptors.Default.Id];
    }

    public TerminalBackendCatalog Descriptors { get; }

    public TerminalBackendAdapterRegistration Default { get; }

    public IReadOnlyList<TerminalBackendAdapterRegistration> All => _all;

    public bool TryGet(
        string? backendId,
        out TerminalBackendAdapterRegistration registration)
    {
        if (string.IsNullOrWhiteSpace(backendId))
        {
            registration = Default;
            return true;
        }

        return _byId.TryGetValue(backendId.Trim(), out registration!);
    }

    public TerminalBackendAdapterRegistration GetRequired(string? backendId)
    {
        if (TryGet(backendId, out var registration))
        {
            return registration;
        }

        throw new KeyNotFoundException(
            $"Terminal backend adapter '{backendId}' is not registered.");
    }

    public bool TryFindByWindowClassName(
        string? windowClassName,
        out TerminalBackendAdapterRegistration registration)
    {
        if (string.IsNullOrWhiteSpace(windowClassName))
        {
            registration = null!;
            return false;
        }

        return _byWindowClassName.TryGetValue(
            windowClassName.Trim(),
            out registration!);
    }

    private static string NormalizeSuggestedExecutableFileName(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        if (value.Length > MaximumSuggestedExecutableFileNameLength)
        {
            throw new ArgumentOutOfRangeException(
                nameof(value),
                $"Suggested executable file names cannot exceed " +
                $"{MaximumSuggestedExecutableFileNameLength} characters.");
        }

        var normalized = value.Trim();
        if (normalized.Length == 0 ||
            normalized.Any(char.IsControl) ||
            normalized.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            !string.Equals(
                normalized,
                Path.GetFileName(normalized),
                StringComparison.Ordinal) ||
            !normalized.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                "A suggested terminal executable must be a single .exe file name.",
                nameof(value));
        }

        return normalized;
    }
}

public sealed class PuttyCompatibleTerminalBackendAdapter :
    ITerminalBackendAdapter
{
    private readonly PuttyCommandBuilder _commandBuilder = new();

    public PuttyCompatibleTerminalBackendAdapter(
        TerminalBackendDescriptor descriptor,
        string suggestedExecutableFileName)
    {
        Descriptor = descriptor ??
            throw new ArgumentNullException(nameof(descriptor));
        SuggestedExecutableFileName =
            suggestedExecutableFileName ??
            throw new ArgumentNullException(nameof(suggestedExecutableFileName));
    }

    public TerminalBackendDescriptor Descriptor { get; }

    public string SuggestedExecutableFileName { get; }

    public string BuildLaunchPreview(ConnectionProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return _commandBuilder.BuildPreview(profile);
    }

    public ILifecycleTerminalHost CreateOwnedHost(
        string executablePath,
        ConnectionProfile profile)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        ArgumentNullException.ThrowIfNull(profile);
        var sessionsPath = string.Equals(
                Descriptor.Id,
                BuiltInTerminalBackends.KittyBackendId,
                StringComparison.OrdinalIgnoreCase)
            ? PuttySessionImporter.DefaultKittySessionsKey
            : PuttySessionImporter.DefaultSessionsKey;
        return new PuttyHost(
            executablePath,
            _commandBuilder.BuildArguments(profile),
            Descriptor.WindowClassName,
            new PuttyCloseWarningSuppression(
                sessionsPath,
                profile.PuttySessionName));
    }

    public ILifecycleTerminalHost AttachExisting(
        Process process,
        IntPtr windowHandle)
    {
        ArgumentNullException.ThrowIfNull(process);
        if (!Descriptor.Supports(TerminalBackendCapability.Attach))
        {
            throw new InvalidOperationException(
                $"Terminal backend '{Descriptor.Id}' cannot attach windows.");
        }

        return PuttyHost.AttachExisting(
            process,
            windowHandle,
            Descriptor.WindowClassName);
    }
}
