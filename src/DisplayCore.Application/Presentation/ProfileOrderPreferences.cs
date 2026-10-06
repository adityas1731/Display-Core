namespace DisplayCore.Application.Presentation;

public interface IProfileOrderStore
{
    Task<IReadOnlyList<Guid>> LoadAsync(CancellationToken cancellationToken = default);
    Task SaveAsync(IReadOnlyList<Guid> ids, CancellationToken cancellationToken = default);
}

public sealed class ProfileOrderException(string message, Exception? inner = null) : Exception(message, inner);

// Presentation preference only: never writes profile definitions or applies a topology.
public sealed class ProfileOrderPreferences(IProfileOrderStore store)
{
    public const int MaximumProfiles = 1024;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IReadOnlyList<Guid> _ids = [];

    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var loaded = await store.LoadAsync(cancellationToken);
            Validate(loaded);
            _ids = loaded.ToArray();
        }
        finally { _gate.Release(); }
    }

    public IEnumerable<T> Order<T>(IEnumerable<T> defaults, Func<T, Guid> identity)
    {
        var positions = _ids.Select((id, index) => (id, index)).ToDictionary(pair => pair.id, pair => pair.index);
        // OrderBy is stable: new profiles follow the saved ones in the existing default order.
        return defaults.OrderBy(item => positions.GetValueOrDefault(identity(item), int.MaxValue));
    }

    public async Task<bool> MoveAsync(IReadOnlyList<Guid> visibleIds, Guid id, int destination,
        CancellationToken cancellationToken = default)
    {
        Validate(visibleIds);
        var next = visibleIds.ToList();
        var source = next.IndexOf(id);
        if (source < 0 || destination < 0 || destination >= next.Count || source == destination) return false;
        next.RemoveAt(source);
        next.Insert(destination, id);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await store.SaveAsync(next, cancellationToken);
            _ids = next.ToArray(); // Failed/canceled saves leave the visible order intact.
            return true;
        }
        finally { _gate.Release(); }
    }

    public static int InsertionIndex(double center, IReadOnlyList<double> otherRowCenters) =>
        otherRowCenters.Count(midpoint => midpoint < center);

    public static void Validate(IReadOnlyList<Guid>? ids)
    {
        if (ids is null || ids.Count > MaximumProfiles || ids.Any(id => id == Guid.Empty)
            || ids.Distinct().Count() != ids.Count)
            throw new ProfileOrderException("The saved profile order is invalid.");
    }
}
