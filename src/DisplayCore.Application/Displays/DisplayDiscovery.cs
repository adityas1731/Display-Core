using DisplayCore.Core.Displays;

namespace DisplayCore.Application.Displays;

// Platform diagnostics are presentation data, not part of the domain identity contract.
public sealed record DiagnosticField(string Name, string Value);
public sealed record DisplayEntry(DetectedDisplay Display, IReadOnlyList<DiagnosticField> Diagnostics)
{
    public DisplayIdentityEvidence IdentityEvidence { get; init; } = new();
    public DisplayConnectionEvidence? ConnectionEvidence { get; init; }
    public DisplayIdentityResolution? Identity { get; init; }
    public DisplayCore.Application.Wallpapers.KnownWallpaperState? Wallpaper { get; init; }
}
public sealed record KnownDisplayState(KnownDisplay Display, bool IsAvailable);
public sealed record DisplaySnapshot(DateTimeOffset CapturedAt, IReadOnlyList<DisplayEntry> Displays, IReadOnlyList<string> Warnings)
{
    public IReadOnlyList<KnownDisplayState> KnownDisplays { get; init; } = [];
}

public interface IDisplayProvider
{
    Task<DisplaySnapshot> GetDisplaysAsync(CancellationToken cancellationToken = default);
}

public interface IDisplayChangeSource : IDisposable
{
    event EventHandler? Changed;
}

/// <summary>Receives completed observations so an event-scoped change source can stop follow-up work once state converges.</summary>
public interface IDisplayConvergenceSource
{
    void BeginConvergence();
    void Reconciled(DisplaySnapshot snapshot);
}

public sealed class DisplayDiscoveryException(string message, Exception? innerException = null)
    : Exception(message, innerException);

/// <summary>Coordinates discovery and coalesces notifications. Events may arrive on a worker thread.</summary>
public sealed class DisplayDiscoveryService : IDisposable
{
    private readonly IDisplayProvider _provider;
    private readonly IDisplayChangeSource _changes;
    private readonly Timer _debounce;
    private readonly object _gate = new();
    private bool _disposed;

    public DisplayDiscoveryService(IDisplayProvider provider, IDisplayChangeSource changes)
    {
        _provider = provider;
        _changes = changes;
        _debounce = new Timer(OnDebouncedChange);
        _changes.Changed += OnChanged;
    }

    public event EventHandler? DisplaysChanged;

    public async Task<DisplaySnapshot> RefreshAsync(CancellationToken cancellationToken = default)
    {
        var convergence = _changes as IDisplayConvergenceSource;
        convergence?.BeginConvergence();
        var snapshot = await _provider.GetDisplaysAsync(cancellationToken);
        convergence?.Reconciled(snapshot);
        return snapshot;
    }

    private void OnChanged(object? sender, EventArgs args)
    {
        lock (_gate)
        {
            if (!_disposed) _debounce.Change(500, Timeout.Infinite);
        }
    }

    private void OnDebouncedChange(object? state)
    {
        lock (_gate)
        {
            if (_disposed) return;
        }
        DisplaysChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _changes.Changed -= OnChanged;
            _debounce.Dispose();
        }
        _changes.Dispose();
    }
}
