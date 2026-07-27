using NmTputty.Core.Models;

namespace NmTputty.Core.Terminal;

public static class ConnectionProfileTerminalBackendExtensions
{
    public static TerminalBackendSelection ResolveTerminalBackend(
        this ConnectionProfile profile,
        TerminalBackendCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(catalog);

        return TerminalBackendSelectionPolicy.Select(
            catalog,
            profile.TerminalBackendId);
    }
}
