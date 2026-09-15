namespace DisplayCore.Application.Presentation;

/// <summary>Keeps unchanged items attached while applying additions, removals and ordering.</summary>
public static class RetainedCollection
{
    public static void Synchronize<T>(IList<T> current, IReadOnlyList<T> next) where T : class
    {
        var wanted = new HashSet<T>(next, ReferenceEqualityComparer.Instance);
        for (var index = current.Count - 1; index >= 0; index--)
            if (!wanted.Contains(current[index])) current.RemoveAt(index);
        for (var index = 0; index < next.Count; index++)
        {
            if (index < current.Count && ReferenceEquals(current[index], next[index])) continue;
            var existing = current.IndexOf(next[index]);
            if (existing >= 0) current.RemoveAt(existing);
            current.Insert(index, next[index]);
        }
    }
}
