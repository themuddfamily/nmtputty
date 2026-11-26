using NmTputty.App.ViewModels;

namespace NmTputty.App.Services;

public sealed class BroadcastSelectionPersistence
{
    public async Task<bool> ApplyManyAsync(
        IReadOnlyDictionary<TerminalSessionViewModel, bool> selection,
        Action captureWorkspaceState,
        Func<Task<bool>> saveWorkspace)
    {
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentNullException.ThrowIfNull(captureWorkspaceState);
        ArgumentNullException.ThrowIfNull(saveWorkspace);
        var previous = selection.ToDictionary(pair => pair.Key, pair => pair.Key.IncludeInBroadcast);
        foreach (var (session, include) in selection)
        {
            session.IncludeInBroadcast = include;
        }

        var committed = false;
        try
        {
            captureWorkspaceState();
            committed = await saveWorkspace();
            return committed;
        }
        finally
        {
            if (!committed)
            {
                foreach (var (session, include) in previous)
                {
                    session.IncludeInBroadcast = include;
                }

                captureWorkspaceState();
            }
        }
    }

    public async Task<bool> ApplyAsync(
        TerminalSessionViewModel session,
        bool include,
        Action captureWorkspaceState,
        Func<Task<bool>> saveWorkspace)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(captureWorkspaceState);
        ArgumentNullException.ThrowIfNull(saveWorkspace);

        var previous = session.IncludeInBroadcast;
        if (previous == include)
        {
            return true;
        }

        session.IncludeInBroadcast = include;
        captureWorkspaceState();
        try
        {
            if (await saveWorkspace())
            {
                return true;
            }
        }
        catch
        {
            RestorePreviousSelection(
                session,
                previous,
                captureWorkspaceState);
            throw;
        }

        RestorePreviousSelection(
            session,
            previous,
            captureWorkspaceState);
        return false;
    }

    private static void RestorePreviousSelection(
        TerminalSessionViewModel session,
        bool previous,
        Action captureWorkspaceState)
    {
        session.IncludeInBroadcast = previous;
        captureWorkspaceState();
    }
}
