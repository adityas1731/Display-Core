using DisplayCore.Core.Displays;
using DisplayCore.Application.Diagnostics;
using Microsoft.Extensions.Logging;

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

/// <summary>Distinguishes connection/resume churn from steady-state wallpaper-setting notifications.</summary>
public interface IDisplayConnectionChangeSource
{
    event EventHandler? ConnectionChanged;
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
    private readonly ILogger<DisplayDiscoveryService> _logger;
    private bool _disposed;

    public DisplayDiscoveryService(IDisplayProvider provider, IDisplayChangeSource changes,
        ILogger<DisplayDiscoveryService>? logger = null)
    {
        _provider = provider;
        _changes = changes;
        _logger = FailureIsolatedLogger.Wrap(logger);
        _debounce = new Timer(OnDebouncedChange);
        _changes.Changed += OnChanged;
    }

    public event EventHandler? DisplaysChanged;

    public async Task<DisplaySnapshot> RefreshAsync(CancellationToken cancellationToken = default)
    {
        _logger.LogDebug("Display discovery started.");
        var convergence = _changes as IDisplayConvergenceSource;
        convergence?.BeginConvergence();
        try
        {
            var snapshot = await _provider.GetDisplaysAsync(cancellationToken);
            convergence?.Reconciled(snapshot);
            _logger.LogDebug("Display discovery completed with {ActiveDisplayCount} active displays and {WarningCount} warnings.",
                snapshot.Displays.Count(display => display.Display.IsActive), snapshot.Warnings.Count);
            if (snapshot.Warnings.Count > 0)
            {
                _logger.LogWarning("Display discovery completed with {WarningCount} warnings; component diagnostics contain details.",
                    snapshot.Warnings.Count);
                foreach (var warning in snapshot.Warnings)
                    _logger.LogWarning("Display discovery warning detail: {Warning}", warning);
            }
            return snapshot;
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Display discovery failed.");
            throw;
        }
    }

    private void OnChanged(object? sender, EventArgs args)
    {
        _logger.LogDebug("Relevant display or wallpaper notification received; scheduling debounced discovery.");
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
