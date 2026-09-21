namespace DisplayCore.Application.Background;

public sealed record StartupSettingResult(bool Succeeded, bool Enabled, string? Error = null);

public interface IBackgroundSettings
{
    bool StartupEnabled { get; }
    bool StartMinimized { get; }
    bool IsRunning { get; }
    Task SetRunningAsync(bool running, CancellationToken cancellationToken = default);
    Task<StartupSettingResult> SetStartupEnabledAsync(bool enabled,
        CancellationToken cancellationToken = default);
    Task<StartupSettingResult> SetStartMinimizedAsync(bool enabled,
        CancellationToken cancellationToken = default);
}

public interface IStartMinimizedPreferenceStore
{
    Task<bool?> LoadAsync(CancellationToken cancellationToken = default);
    Task SaveAsync(bool enabled, CancellationToken cancellationToken = default);
}

public interface IStartMinimizedPreference
{
    bool Enabled { get; }
    Task LoadAsync(CancellationToken cancellationToken = default);
    Task SetEnabledAsync(bool enabled, CancellationToken cancellationToken = default);
}

public sealed class StartMinimizedPreference(IStartMinimizedPreferenceStore store) : IStartMinimizedPreference
{
    private bool _enabled = true;

    public bool Enabled => Volatile.Read(ref _enabled);

    public async Task LoadAsync(CancellationToken cancellationToken = default) =>
        Volatile.Write(ref _enabled, await store.LoadAsync(cancellationToken) ?? true);

    public async Task SetEnabledAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        await store.SaveAsync(enabled, cancellationToken);
        Volatile.Write(ref _enabled, enabled);
    }
}

public sealed class StartMinimizedSettingsException(string message, Exception? innerException = null)
    : Exception(message, innerException);
