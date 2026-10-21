namespace DisplayCore.Remote;

// Query timeouts are observations, not name conflicts. One recovery attempt per
// network epoch bounds disruption even when another process owns direct UDP delivery.
internal sealed class RemoteDiscoverySupervisor
{
    private long _generation = -1;
    private int _misses;
    private bool _recovered;
    private DateTimeOffset _nextCheck;
    internal void Reset() { _generation = -1; _misses = 0; _recovered = false; }
    internal bool NetworkChanged(long generation) => _generation != generation;
    internal void Published(long generation, DateTimeOffset now)
    {
        if (_generation != generation) { _generation = generation; _recovered = false; }
        _misses = 0;
        _nextCheck = now.AddSeconds(30);
    }
    internal bool CheckDue(DateTimeOffset now) => now >= _nextCheck;
    internal bool Observe(RemoteDiscoveryHealth health, DateTimeOffset now)
    {
        _nextCheck = now.AddSeconds(health == RemoteDiscoveryHealth.NoResponse && !_recovered ? 5 : 30);
        if (health != RemoteDiscoveryHealth.NoResponse) { _misses = 0; return false; }
        _misses = Math.Min(_misses + 1, 3);
        if (_misses < 3 || _recovered) return false;
        _recovered = true;
        _nextCheck = now.AddSeconds(30);
        return true;
    }
}
