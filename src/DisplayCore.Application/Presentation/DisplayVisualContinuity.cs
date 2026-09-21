namespace DisplayCore.Application.Presentation;

/// <summary>
/// Matches an existing presentation tile during a transient identity gap. This is
/// visual continuity only: the new observation retains its own (possibly null)
/// identity, so no persistent-identity or command authority is inferred.
/// </summary>
public static class DisplayVisualContinuity
{
    /// <summary>
    /// Plans reuse for the complete topology before any tile is consumed. Persistent identities
    /// are matched first, then mutually unique topology slots. A final single unmatched pair may
    /// be retained only across an identity gap. This prevents enumeration order from replacing a
    /// healthy tile while another endpoint is temporarily missing identity evidence.
    /// </summary>
    public static IReadOnlyList<int> MatchReusableIndices(
        IReadOnlyList<DisplayPresentation> existing,
        IReadOnlyList<DisplayPresentation> next)
    {
        var matches = Enumerable.Repeat(-1, next.Count).ToArray();
        var used = new bool[existing.Count];

        // Persistent identity is authoritative and must win before anonymous endpoints are
        // considered for visual continuity.
        for (var nextIndex = 0; nextIndex < next.Count; nextIndex++)
        {
            if (next[nextIndex].Identity is not { } identity) continue;
            var candidates = Enumerable.Range(0, existing.Count)
                .Where(index => !used[index] && existing[index].Identity == identity)
                .ToArray();
            if (candidates.Length != 1) continue;
            matches[nextIndex] = candidates[0];
            used[candidates[0]] = true;
        }

        // Only accept a topology fallback when it is unique from both sides. This avoids
        // collapsing two overlapping identical displays into one visual.
        while (true)
        {
            var candidatesByNext = Enumerable.Range(0, next.Count)
                .Where(index => matches[index] < 0)
                .ToDictionary(index => index, index => Enumerable.Range(0, existing.Count)
                    .Where(existingIndex => !used[existingIndex]
                        && (existing[existingIndex].Identity is null || next[index].Identity is null)
                        && SameTopologySlot(existing[existingIndex], next[index]))
                    .ToArray());
            var unique = candidatesByNext.FirstOrDefault(pair => pair.Value.Length == 1
                && candidatesByNext.Count(other => other.Value.Contains(pair.Value[0])) == 1);
            if (unique.Value is null) break;
            matches[unique.Key] = unique.Value[0];
            used[unique.Value[0]] = true;
        }

        var unmatchedExisting = Enumerable.Range(0, existing.Count).Where(index => !used[index]).ToArray();
        var unmatchedNext = Enumerable.Range(0, next.Count).Where(index => matches[index] < 0).ToArray();
        if (unmatchedExisting.Length == 1 && unmatchedNext.Length == 1
            && (existing[unmatchedExisting[0]].Identity is null || next[unmatchedNext[0]].Identity is null))
            matches[unmatchedNext[0]] = unmatchedExisting[0];

        return matches;
    }

    public static int FindReusableIndex(IReadOnlyList<DisplayPresentation> existing,
        DisplayPresentation next) => MatchReusableIndices(existing, [next])[0];

    private static bool SameTopologySlot(DisplayPresentation left, DisplayPresentation right) =>
        left.Position == right.Position
        && left.Resolution == right.Resolution
        && left.Orientation == right.Orientation
        && left.Connection == right.Connection;
}
