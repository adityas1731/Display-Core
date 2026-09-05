using DisplayCore.Application.Displays;

namespace DisplayCore.Application.Wallpapers;

/// <summary>While the window is open, bounded polling observes manual wallpaper changes and completes pending confirmation.</summary>
public sealed class WallpaperRefreshSource : IDisplayChangeSource
{
    private readonly IDisplayChangeSource _native;
    private readonly IWallpaperDecisionSink? _decisions;
    private readonly Timer _poll;
    private readonly Timer _topologyFollowup;
    private int _remainingTopologyFollowups;
    private int _disposed;
    public WallpaperRefreshSource(IDisplayChangeSource native, IWallpaperDecisionSink? decisions = null)
    {
        _native = native;
        _decisions = decisions;
        _poll = new Timer(_ => RaiseChanged("Wallpaper observation poll."), null, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(3));
        _topologyFollowup = new Timer(_ => OnTopologyFollowup());
        native.Changed += OnNativeChanged;
    }
    public event EventHandler? Changed;
    private void OnNativeChanged(object? sender, EventArgs args)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        Interlocked.Exchange(ref _remainingTopologyFollowups, 3);
        _topologyFollowup.Change(TimeSpan.FromMilliseconds(750), TimeSpan.FromMilliseconds(750));
        RaiseChanged("Native display notification.");
    }
    private void OnTopologyFollowup()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        var remaining = Interlocked.Decrement(ref _remainingTopologyFollowups);
        if (remaining < 0) { _topologyFollowup.Change(Timeout.Infinite, Timeout.Infinite); return; }
        RaiseChanged("Bounded topology follow-up.");
        if (remaining == 0) _topologyFollowup.Change(Timeout.Infinite, Timeout.Infinite);
    }
    private void RaiseChanged(string reason)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        try
        {
            _decisions?.Write(new(DateTimeOffset.UtcNow, null, null, null, "{}", null, null, null, null, null,
                "Refresh callback", reason, false, 0));
        }
        catch { /* diagnostics must never affect refresh */ }
        Changed?.Invoke(this, EventArgs.Empty);
    }
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _poll.Dispose();
        _topologyFollowup.Dispose();
        _native.Changed -= OnNativeChanged;
        _native.Dispose();
    }
}
