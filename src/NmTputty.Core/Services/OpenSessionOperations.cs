using NmTputty.Core.Models;

namespace NmTputty.Core.Services;

public sealed class OpenSessionOperations
{
    public const int MaximumTitleLength = 128;
    private const int MaximumIdGenerationAttempts = 32;
    private const int MaximumTitleIndex = 10_000;

    private readonly Func<Guid> _newId;

    public OpenSessionOperations(Func<Guid>? newId = null)
    {
        _newId = newId ?? Guid.NewGuid;
    }

    public OpenSessionState Duplicate(
        OpenSessionState source,
        IEnumerable<OpenSessionState> existingSessions)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(existingSessions);

        var existing = existingSessions
            .OfType<OpenSessionState>()
            .ToArray();

        if (source.Id == Guid.Empty)
        {
            throw new ArgumentException(
                "The source session requires a stable ID.",
                nameof(source));
        }

        if (source.ProfileId == Guid.Empty)
        {
            throw new ArgumentException(
                "Only a session backed by a saved profile can be duplicated.",
                nameof(source));
        }

        var sourceMatches = existing
            .Where(session => session.Id == source.Id)
            .ToArray();
        if (sourceMatches.Length == 0)
        {
            throw new InvalidOperationException(
                "The source session is not part of the current workspace.");
        }

        if (sourceMatches.Length > 1)
        {
            throw new InvalidOperationException(
                $"The current workspace contains duplicate session ID '{source.Id}'.");
        }

        if (sourceMatches[0].ProfileId != source.ProfileId)
        {
            throw new InvalidOperationException(
                "The source session no longer refers to the same saved profile.");
        }

        var existingIds = existing
            .Select(session => session.Id)
            .ToHashSet();
        var duplicateId = CreateUniqueId(existingIds);
        var duplicateTitle = CreateUniqueTitle(
            source.Title,
            existing.Select(session => session.Title));

        return new OpenSessionState
        {
            Id = duplicateId,
            ProfileId = source.ProfileId,
            Title = duplicateTitle,
            IncludeInBroadcast = source.IncludeInBroadcast,
        };
    }

    public string ValidateTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            throw new ArgumentException(
                "A session title cannot be empty.",
                nameof(title));
        }

        var trimmed = title.Trim();
        if (trimmed.Length > MaximumTitleLength)
        {
            throw new ArgumentOutOfRangeException(
                nameof(title),
                $"A session title cannot exceed {MaximumTitleLength} characters.");
        }

        if (trimmed.Any(char.IsControl))
        {
            throw new ArgumentException(
                "A session title cannot contain control characters.",
                nameof(title));
        }

        return trimmed;
    }

    public string CreateUniqueTitle(
        string? sourceTitle,
        IEnumerable<string?> existingTitles)
    {
        ArgumentNullException.ThrowIfNull(existingTitles);

        var safeSourceTitle = NormalizeExistingTitle(sourceTitle);
        var titles = existingTitles
            .Select(NormalizeExistingTitle)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var baseTitle = FindDuplicateBase(safeSourceTitle, titles);

        if (!titles.Contains(baseTitle))
        {
            return baseTitle;
        }

        for (var index = 2; index <= MaximumTitleIndex; index++)
        {
            var suffix = $" ({index})";
            var availableBaseLength = MaximumTitleLength - suffix.Length;
            var truncatedBase = baseTitle.Length <= availableBaseLength
                ? baseTitle
                : baseTitle[..availableBaseLength].TrimEnd();
            var candidate = $"{truncatedBase}{suffix}";

            if (!titles.Contains(candidate))
            {
                return candidate;
            }
        }

        throw new InvalidOperationException(
            $"No unique session title was available after {MaximumTitleIndex} attempts.");
    }

    private Guid CreateUniqueId(IReadOnlySet<Guid> existingIds)
    {
        for (var attempt = 0; attempt < MaximumIdGenerationAttempts; attempt++)
        {
            var candidate = _newId();
            if (candidate != Guid.Empty && !existingIds.Contains(candidate))
            {
                return candidate;
            }
        }

        throw new InvalidOperationException(
            $"A unique session ID could not be generated after " +
            $"{MaximumIdGenerationAttempts} attempts.");
    }

    private static string FindDuplicateBase(
        string sourceTitle,
        IReadOnlySet<string> existingTitles)
    {
        if (!TrySplitIndex(sourceTitle, out var possibleBase, out _))
        {
            return sourceTitle;
        }

        if (existingTitles.Contains(possibleBase))
        {
            return possibleBase;
        }

        foreach (var existingTitle in existingTitles)
        {
            if (string.Equals(
                    existingTitle,
                    sourceTitle,
                    StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (TrySplitIndex(existingTitle, out var existingBase, out _) &&
                string.Equals(
                    possibleBase,
                    existingBase,
                    StringComparison.OrdinalIgnoreCase))
            {
                return possibleBase;
            }
        }

        return sourceTitle;
    }

    private static bool TrySplitIndex(
        string title,
        out string baseTitle,
        out int index)
    {
        baseTitle = title;
        index = 0;

        if (!title.EndsWith(')'))
        {
            return false;
        }

        var openingIndex = title.LastIndexOf(" (", StringComparison.Ordinal);
        if (openingIndex <= 0)
        {
            return false;
        }

        var indexText = title.AsSpan(
            openingIndex + 2,
            title.Length - openingIndex - 3);
        if (!int.TryParse(indexText, out index) ||
            index is < 2 or > MaximumTitleIndex)
        {
            index = 0;
            return false;
        }

        baseTitle = title[..openingIndex].TrimEnd();
        return baseTitle.Length > 0;
    }

    private static string NormalizeExistingTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return "Session";
        }

        var withoutControls = new string(
            title.Where(character => !char.IsControl(character)).ToArray());
        var trimmed = withoutControls.Trim();
        if (trimmed.Length == 0)
        {
            return "Session";
        }

        return trimmed.Length <= MaximumTitleLength
            ? trimmed
            : trimmed[..MaximumTitleLength].TrimEnd();
    }
}
