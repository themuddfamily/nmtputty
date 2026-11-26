using NmTputty.Core.Models;

namespace NmTputty.Core.Services;

public static class RecentConnectionHistory
{
    public const int MaximumEntries = 20;

    public static List<RecentConnection> Normalize(IEnumerable<RecentConnection>? entries) => (entries ?? [])
        .Where(entry => entry is not null && Valid(entry.Name) && Valid(entry.Host) && Valid(entry.PuttySessionName) &&
            (entry.TerminalBackendId is null || Valid(entry.TerminalBackendId)) && Enum.IsDefined(entry.Protocol) &&
            (entry.Port is null or >= 1 and <= 65535) && (!string.IsNullOrWhiteSpace(entry.Host) || !string.IsNullOrWhiteSpace(entry.PuttySessionName)))
        .OrderByDescending(entry => entry.ConnectedAt).DistinctBy(Key).Take(MaximumEntries).ToList();

    public static List<RecentConnection> Record(IEnumerable<RecentConnection> entries, ConnectionProfile profile, bool isSaved, DateTimeOffset now)
    {
        var entry = new RecentConnection
        {
            ProfileId = isSaved ? profile.Id : null,
            Name = profile.Name,
            Host = profile.Host,
            Port = profile.Port,
            Protocol = profile.Protocol,
            PuttySessionName = profile.PuttySessionName,
            TerminalBackendId = profile.TerminalBackendId,
            ConnectedAt = now
        };
        return Normalize(new[] { entry }.Concat(entries.Where(previous => Key(previous) != Key(entry))));
    }

    private static bool Valid(string? value) => value is not null && value.Length <= 4096 && !value.Any(char.IsControl);
    private static string Key(RecentConnection entry) => entry.ProfileId is Guid id ? id.ToString() :
        $"{entry.TerminalBackendId}\n{entry.Protocol}\n{entry.Host}\n{entry.Port}\n{entry.PuttySessionName}".ToUpperInvariant();
}
