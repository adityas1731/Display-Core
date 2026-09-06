using DisplayCore.Application.Diagnostics;
using DisplayCore.Application.Hotkeys;
using DisplayCore.Application.Profiles;
using DisplayCore.Application.Startup;
using DisplayCore.Application.Tray;
using DisplayCore.Core.Profiles;
using Microsoft.Extensions.Logging;

namespace DisplayCore.Application.Background;

public interface IUiDispatcher
{
    bool TryEnqueue(Action action);
}

public sealed class BackgroundUtilityController(
    IDisplayProfileService profiles,
    ProfileCommandService commands,
    ITrayIcon tray,
    IStartupRegistration startup,
    HotkeyService hotkeys,
    IUiDispatcher dispatcher,
    IBackgroundWindow window,
    Action exit,
    ILogger<BackgroundUtilityController>? logger = null) : IDisposable
{
    private readonly ILogger<BackgroundUtilityController> _logger = FailureIsolatedLogger.Wrap(logger);
    private readonly CancellationTokenSource _lifetime = new();
    private IReadOnlyList<DisplayProfile> _profiles = [];
    private bool _startupEnabled;
    private Guid? _lastApplied;
    private int _applying;
    private bool _disposed;

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        tray.OpenRequested += OnOpenRequested;
        tray.ExitRequested += OnExitRequested;
        tray.StartupToggleRequested += OnStartupToggleRequested;
        tray.ProfileRequested += OnProfileRequested;
        hotkeys.Pressed += OnHotkeyPressed;

        await ReloadProfilesAsync(cancellationToken);
        try { _startupEnabled = startup.IsEnabled(); }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Could not query Start with Windows registration.");
            SafeNotify("Start with Windows unavailable",
                "DisplayCore could not read the current startup setting.", UserNotificationSeverity.Warning);
        }
        try
        {
            var hotkeyResult = await hotkeys.InitializeAsync(_profiles.Select(profile => profile.Id), cancellationToken);
            ReportHotkeyWarnings(hotkeyResult);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Global hotkey configuration could not be loaded.");
            SafeNotify("Hotkeys unavailable",
                "DisplayCore could not load the saved hotkey configuration. See the DisplayCore log for details.",
                UserNotificationSeverity.Warning);
        }
        UpdateTray();
        _logger.LogInformation("DisplayCore tray initialized with {ProfileCount} saved profiles.", _profiles.Count);
    }

    public async Task ProfilesChangedAsync(CancellationToken cancellationToken = default)
    {
        await ReloadProfilesAsync(cancellationToken);
        var result = await hotkeys.RefreshProfilesAsync(_profiles.Select(profile => profile.Id), cancellationToken);
        ReportHotkeyWarnings(result);
        UpdateTray();
    }

    private void ReportHotkeyWarnings(HotkeyConfigurationResult result)
    {
        if (!result.Succeeded)
            SafeNotify("Some hotkeys are unavailable",
                "One or more saved profile hotkeys could not be registered. See the DisplayCore log for details.",
                UserNotificationSeverity.Warning);
    }

    private async Task ReloadProfilesAsync(CancellationToken cancellationToken)
    {
        _profiles = await profiles.ListAsync(cancellationToken);
    }

    private void OnOpenRequested(object? sender, EventArgs args) =>
        dispatcher.TryEnqueue(window.ShowAndActivate);

    private void OnExitRequested(object? sender, EventArgs args) => dispatcher.TryEnqueue(exit);

    private void OnStartupToggleRequested(object? sender, EventArgs args) => dispatcher.TryEnqueue(ToggleStartup);

    private void OnProfileRequested(object? sender, TrayProfileEventArgs args) =>
        dispatcher.TryEnqueue(() => _ = ApplyProfileAsync(args.ProfileId, ProfileCommandSource.Tray));

    private void OnHotkeyPressed(object? sender, ProfileHotkeyEventArgs args) =>
        dispatcher.TryEnqueue(() => _ = ApplyProfileAsync(args.ProfileId, ProfileCommandSource.Hotkey));

    private void ToggleStartup()
    {
        if (_disposed) return;
        try
        {
            startup.SetEnabled(!_startupEnabled);
            _startupEnabled = startup.IsEnabled();
            _logger.LogInformation("Start with Windows {StartupState}.", _startupEnabled ? "enabled" : "disabled");
            UpdateTray();
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Could not change Start with Windows registration.");
            SafeNotify("Unable to change startup setting",
                "DisplayCore could not update Start with Windows.", UserNotificationSeverity.Error);
        }
    }

    private async Task ApplyProfileAsync(Guid profileId, ProfileCommandSource source)
    {
        if (_disposed || Interlocked.CompareExchange(ref _applying, 1, 0) != 0) return;
        try
        {
            var profile = _profiles.SingleOrDefault(item => item.Id == profileId);
            if (profile is null)
            {
                SafeNotify("Profile unavailable", "The selected profile no longer exists.", UserNotificationSeverity.Warning);
                return;
            }
            UpdateTray();
            var outcome = await commands.ApplyAsync(profile.Id, profile.Name, source, _lifetime.Token);
            if (outcome.Result?.Succeeded == true) _lastApplied = profile.Id;
            if (outcome.Feedback is { } feedback)
                SafeNotify(feedback.Title, feedback.Message, feedback.Severity);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        finally
        {
            Volatile.Write(ref _applying, 0);
            UpdateTray();
        }
    }

    private void UpdateTray()
    {
        if (_disposed) return;
        try
        {
            tray.Update(new(_profiles.Select(profile => new TrayProfile(profile.Id, profile.Name)).ToArray(),
                _startupEnabled, _lastApplied, Volatile.Read(ref _applying) != 0));
        }
        catch (Exception exception) { _logger.LogError(exception, "Tray menu update failed."); }
    }

    private void SafeNotify(string title, string message, UserNotificationSeverity severity)
    {
        try { tray.ShowNotification(title, message, severity); }
        catch (Exception exception) { _logger.LogError(exception, "Tray notification failed."); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _lifetime.Cancel();
        tray.OpenRequested -= OnOpenRequested;
        tray.ExitRequested -= OnExitRequested;
        tray.StartupToggleRequested -= OnStartupToggleRequested;
        tray.ProfileRequested -= OnProfileRequested;
        hotkeys.Pressed -= OnHotkeyPressed;
        hotkeys.Dispose();
        tray.Dispose();
        _lifetime.Dispose();
    }
}
