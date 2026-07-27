using NmTputty.Core.Terminal;

namespace NmTputty.App.Services;

public static class BuiltInTerminalBackends
{
    public const string PuttyBackendId = "putty";
    public const string KittyBackendId = "kitty";

    private const TerminalBackendCapability PuttyCompatibleCapabilities =
        TerminalBackendCapability.Launch
        | TerminalBackendCapability.Attach
        | TerminalBackendCapability.Detach
        | TerminalBackendCapability.Resize
        | TerminalBackendCapability.SendText
        | TerminalBackendCapability.SendSpecialKey
        | TerminalBackendCapability.NativeMenu
        | TerminalBackendCapability.NativeSettings
        | TerminalBackendCapability.Reconnect;

    public static TerminalBackendAdapterCatalog Adapters { get; } =
        CreateAdapterCatalog();

    public static TerminalBackendCatalog Catalog => Adapters.Descriptors;

    public static TerminalBackendSelection Select(string? backendId) =>
        TerminalBackendSelectionPolicy.Select(Catalog, backendId);

    public static TerminalBackendSelection Select(
        NmTputty.Core.Models.ConnectionProfile profile) =>
        profile.ResolveTerminalBackend(Catalog);

    public static bool TryFindByWindowClassName(
        string? windowClassName,
        out TerminalBackendDescriptor descriptor)
    {
        if (!string.IsNullOrWhiteSpace(windowClassName))
        {
            if (Adapters.TryFindByWindowClassName(
                    windowClassName,
                    out var registration))
            {
                descriptor = registration.Descriptor;
                return true;
            }
        }

        descriptor = null!;
        return false;
    }

    public static TerminalBackendCatalog CreateCatalog() =>
        CreateAdapterCatalog().Descriptors;

    public static TerminalBackendAdapterCatalog CreateAdapterCatalog()
    {
        var putty = new TerminalBackendDescriptor(
            PuttyBackendId,
            "PuTTY",
            PuttyCompatibleCapabilities,
            "PuTTY");
        var kitty = new TerminalBackendDescriptor(
            KittyBackendId,
            "KiTTY",
            PuttyCompatibleCapabilities,
            "KiTTY");
        return new TerminalBackendAdapterCatalog(
            [
                new PuttyCompatibleTerminalBackendAdapter(
                    putty,
                    "putty.exe"),
                new PuttyCompatibleTerminalBackendAdapter(
                    kitty,
                    "kitty.exe"),
            ],
            PuttyBackendId);
    }
}
