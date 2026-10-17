namespace DisplayCore.Application.Displays;

/// <summary>One display mutation owner, including a desktop's provisional confirmation window.</summary>
public sealed class DisplayMutationCoordinator
{
    private int _owned;
    private long _revision;
    public long Revision => Interlocked.Read(ref _revision);
    public bool IsBusy => Volatile.Read(ref _owned) != 0;
    public IDisposable? TryAcquire()
    {
        if (Interlocked.CompareExchange(ref _owned, 1, 0) != 0) return null;
        Interlocked.Increment(ref _revision);
        return new Lease(this);
    }

    private sealed class Lease(DisplayMutationCoordinator owner) : IDisposable
    {
        private DisplayMutationCoordinator? _owner = owner;
        public void Dispose()
        {
            var value = Interlocked.Exchange(ref _owner, null);
            if (value is not null) Volatile.Write(ref value._owned, 0);
        }
    }
}
