namespace DisplayCore.Remote;

/// <summary>Bounded fixed windows. The global pairing budget also prevents distributed code guessing.</summary>
public sealed class RemoteRateLimits(TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Dictionary<string, (DateTimeOffset Start, int Count)> _windows = new();
    private readonly object _sync = new();
    public bool Allow(string key, int maximum, TimeSpan window) => Allow(key, maximum, window, out _);

    public bool Allow(string key, int maximum, TimeSpan window, out TimeSpan retryAfter)
    {
        lock (_sync)
        {
            retryAfter = TimeSpan.Zero;
            var now = _time.GetUtcNow();
            foreach (var expired in _windows.Where(p => now - p.Value.Start > TimeSpan.FromMinutes(2)).Select(p => p.Key).ToArray())
                _windows.Remove(expired);
            if (!_windows.TryGetValue(key, out var value))
            {
                if (_windows.Count >= 256) { retryAfter = window; return false; }
                value = (now, 0);
            }
            if (now - value.Start >= window) value = (now, 0);
            _windows[key] = (value.Start, Math.Min(value.Count, maximum) + 1);
            if (value.Count >= maximum) retryAfter = window - (now - value.Start);
            return value.Count < maximum;
        }
    }
}
