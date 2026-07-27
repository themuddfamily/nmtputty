using NmTputty.Core.Models;

namespace NmTputty.Core.Services;

public sealed record OpenSessionPersistenceCandidate(
    Guid SessionId,
    Guid ProfileId,
    string Title,
    bool CanRelaunch,
    bool IncludeInBroadcast);

public sealed record OpenSessionPersistenceSnapshot(
    IReadOnlyList<OpenSessionState> Sessions,
    Guid? ActiveSessionId);

public sealed class OpenSessionPersistencePolicy
{
    public OpenSessionPersistenceSnapshot Capture(
        bool restoreOpenSessions,
        IEnumerable<Guid> savedProfileIds,
        IEnumerable<OpenSessionPersistenceCandidate> candidates,
        Guid? selectedSessionId)
    {
        ArgumentNullException.ThrowIfNull(savedProfileIds);
        ArgumentNullException.ThrowIfNull(candidates);
        if (!restoreOpenSessions)
        {
            return new OpenSessionPersistenceSnapshot([], null);
        }

        var savedProfiles = savedProfileIds
            .Where(profileId => profileId != Guid.Empty)
            .ToHashSet();
        var sessions = candidates
            .Where(candidate =>
                candidate.CanRelaunch &&
                candidate.SessionId != Guid.Empty &&
                savedProfiles.Contains(candidate.ProfileId))
            .Select(candidate => new OpenSessionState
            {
                Id = candidate.SessionId,
                ProfileId = candidate.ProfileId,
                Title = candidate.Title,
                IncludeInBroadcast = candidate.IncludeInBroadcast,
            })
            .ToArray();
        var activeSessionId = sessions.Any(session =>
            session.Id == selectedSessionId)
                ? selectedSessionId
                : sessions.LastOrDefault()?.Id;
        return new OpenSessionPersistenceSnapshot(
            sessions,
            activeSessionId);
    }
}
