using DisplayCore.Application.Displays;
using DisplayCore.Application.Diagnostics;
using Microsoft.Extensions.Logging;

namespace DisplayCore.Application.Wallpapers;

/// <summary>Runs a bounded convergence sequence after startup or a relevant native event, then remains idle.</summary>
public sealed class WallpaperRefreshSource : IDisplayChangeSource, IDisplayConvergenceSource
{
    private static readonly TimeSpan InitialFollowupDelay = TimeSpan.FromMilliseconds(750);
    private static readonly TimeSpan FollowupInterval = TimeSpan.FromMilliseconds(1500);
    private static readonly TimeSpan MinimumConvergenceWindow = TimeSpan.FromSeconds(10);
    private const int RequiredStableObservations = 3;
    private const int MaximumFollowups = 11;
    private readonly IDisplayChangeSource _native;
    private readonly IDisplayChangeSource? _wallpaperSettings;
    private readonly IWallpaperDecisionSink? _decisions;
    private readonly TimeProvider _time;
    private readonly TimeSpan _initialDelay;
    private readonly TimeSpan _followupInterval;
    private readonly TimeSpan _minimumWindow;
    private readonly int _requiredStableObservations;
    private readonly int _maximumFollowups;
    private readonly Timer _followup;
    private readonly object _gate = new();
    private readonly ILogger<WallpaperRefreshSource> _logger;
    private long _windowStarted;
    private int _followups;
    private int _stableObservations;
    private long _epochSequence;
    private long _activeEpoch;
    private bool _active;
    private bool _connectionProtectionAnnounced;
    private bool _disposed;

    public WallpaperRefreshSource(IDisplayChangeSource native, IWallpaperDecisionSink? decisions = null,
        ILogger<WallpaperRefreshSource>? logger = null)
        : this(native, null, decisions, TimeProvider.System, InitialFollowupDelay, FollowupInterval,
            MinimumConvergenceWindow, RequiredStableObservations, MaximumFollowups, logger) { }

    public WallpaperRefreshSource(IDisplayChangeSource native, IDisplayChangeSource wallpaperSettings,
        IWallpaperDecisionSink? decisions = null, ILogger<WallpaperRefreshSource>? logger = null)
        : this(native, wallpaperSettings, decisions, TimeProvider.System, InitialFollowupDelay, FollowupInterval,
            MinimumConvergenceWindow, RequiredStableObservations, MaximumFollowups, logger) { }

    internal WallpaperRefreshSource(IDisplayChangeSource native, IDisplayChangeSource? wallpaperSettings,
        IWallpaperDecisionSink? decisions, TimeProvider time,
        TimeSpan initialDelay, TimeSpan followupInterval, TimeSpan minimumWindow,
        int requiredStableObservations, int maximumFollowups, ILogger<WallpaperRefreshSource>? logger = null)
    {
        if (initialDelay <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(initialDelay));
        if (followupInterval <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(followupInterval));
        if (minimumWindow < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(minimumWindow));
        ArgumentOutOfRangeException.ThrowIfLessThan(requiredStableObservations, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(maximumFollowups, 1);
        _native = native;
        _wallpaperSettings = wallpaperSettings;
        _decisions = decisions;
        _time = time;
        _initialDelay = initialDelay;
        _followupInterval = followupInterval;
        _minimumWindow = minimumWindow;
        _requiredStableObservations = requiredStableObservations;
        _maximumFollowups = maximumFollowups;
        _logger = FailureIsolatedLogger.Wrap(logger);
        _followup = new Timer(_ => OnFollowup());
        native.Changed += OnNativeChanged;
        if (wallpaperSettings is not null) wallpaperSettings.Changed += OnWallpaperSettingChanged;
        if (native is IDisplayConnectionChangeSource connectionChanges)
            connectionChanges.ConnectionChanged += OnConnectionChanged;
    }

    private void OnWallpaperSettingChanged(object? sender, EventArgs args)
    {
        lock (_gate)
        {
            if (_disposed) return;
            StartConvergence("WallpaperSettingChanged", protectionRequested: false);
        }
        RaiseChanged("Windows wallpaper setting changed.");
    }

    public event EventHandler? Changed;
    public event EventHandler? ConnectionTransitionStarted;
    public event EventHandler? FinalAttemptStarting;

    private void OnConnectionChanged(object? sender, EventArgs args)
    {
        lock (_gate)
        {
            if (_disposed || _connectionProtectionAnnounced) return;
            _connectionProtectionAnnounced = true;
        }

        NotifySafely(ConnectionTransitionStarted, "connection transition");
    }

    private void OnNativeChanged(object? sender, EventArgs args)
    {
        lock (_gate)
        {
            if (_disposed) return;
            StartConvergence("DisplayTopologyChanged", _connectionProtectionAnnounced);
        }
        RaiseChanged("Native display notification.");
    }

    private void StartConvergence(string trigger, bool protectionRequested)
    {
        if (_active)
            _logger.LogDebug(
                "WALLPAPER epoch={EpochId} extended; trigger={Trigger}; protectionRequested={ProtectionRequested}.",
                _activeEpoch, trigger, protectionRequested);
        else
        {
            _activeEpoch = ++_epochSequence;
            _logger.LogInformation(
                "WALLPAPER epoch={EpochId} convergence started; trigger={Trigger}; protectionRequested={ProtectionRequested}.",
                _activeEpoch, trigger, protectionRequested);
        }
        _active = true;
        _windowStarted = _time.GetTimestamp();
        _followups = 0;
        _stableObservations = 0;
        _followup.Change(_initialDelay, Timeout.InfiniteTimeSpan);
    }

    public void BeginConvergence()
    {
        lock (_gate)
        {
            if (!_disposed && !_active) StartConvergence("Requested", protectionRequested: false);
        }
    }

    public void RestartConvergence(string trigger = "Requested", bool protectionRequested = false)
    {
        lock (_gate)
        {
            if (!_disposed) StartConvergence(trigger, protectionRequested);
        }
    }

    private void OnFollowup()
    {
        var finalAttempt = false;
        lock (_gate)
        {
            if (_disposed || !_active) return;
            _followups++;
            finalAttempt = _followups >= _maximumFollowups;
            if (_followups < _maximumFollowups)
                _followup.Change(_followupInterval, Timeout.InfiniteTimeSpan);
        }
        if (finalAttempt)
        {
            _logger.LogWarning("WALLPAPER epoch={EpochId} is starting its final bounded follow-up.", _activeEpoch);
            NotifySafely(FinalAttemptStarting, "final convergence attempt");
        }
        RaiseChanged("Bounded convergence follow-up.");
    }

    public void Reconciled(DisplaySnapshot snapshot)
    {
        lock (_gate)
        {
            if (_disposed || !_active) return;
            var stable = snapshot.Displays.Count > 0 && snapshot.Displays.All(entry => entry.Wallpaper?.RestoreState is
                WallpaperRestoreState.Current or WallpaperRestoreState.Restored or WallpaperRestoreState.Captured
                    or WallpaperRestoreState.ExternallyManaged or WallpaperRestoreState.NoImage
                    or WallpaperRestoreState.Preserved);
            _stableObservations = stable ? _stableObservations + 1 : 0;
            if (_followups >= _maximumFollowups
                || (_time.GetElapsedTime(_windowStarted) >= _minimumWindow
                    && _stableObservations >= _requiredStableObservations))
            {
                _active = false;
                _connectionProtectionAnnounced = false;
                _followup.Change(Timeout.Infinite, Timeout.Infinite);
                _logger.LogInformation(
                    "WALLPAPER epoch={EpochId} convergence completed; followUps={FollowupCount}; stableObservations={StableObservationCount}.",
                    _activeEpoch, _followups, _stableObservations);
                WriteDecision("Convergence complete; follow-up scheduling stopped.");
            }
        }
    }

    private void RaiseChanged(string reason)
    {
        lock (_gate) { if (_disposed) return; }
        _logger.LogDebug("Wallpaper refresh requested: {Reason}", reason);
        WriteDecision(reason);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void WriteDecision(string reason)
    {
        try
        {
            _decisions?.Write(new(DateTimeOffset.UtcNow, null, null, null, "{}", null, null, null, null, null,
                "Refresh callback", reason, false, 0));
        }
        catch { /* diagnostics must never affect refresh */ }
    }

    private void NotifySafely(EventHandler? handler, string notification)
    {
        if (handler is null) return;
        foreach (EventHandler subscriber in handler.GetInvocationList())
        {
            try { subscriber(this, EventArgs.Empty); }
            catch (Exception exception)
            {
                _logger.LogWarning(exception,
                    "A wallpaper {Notification} observer failed; convergence will continue.", notification);
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _active = false;
            _native.Changed -= OnNativeChanged;
            if (_wallpaperSettings is not null)
                _wallpaperSettings.Changed -= OnWallpaperSettingChanged;
            if (_native is IDisplayConnectionChangeSource connectionChanges)
                connectionChanges.ConnectionChanged -= OnConnectionChanged;
            _followup.Dispose();
        }
        _wallpaperSettings?.Dispose();
        _native.Dispose();
    }
}
