namespace DisplayCore.Application.Background;

public sealed record StartupSettingResult(bool Succeeded, bool Enabled, string? Error = null);

public interface IBackgroundSettings
{
    bool StartupEnabled { get; }
    Task<StartupSettingResult> SetStartupEnabledAsync(bool enabled,
        CancellationToken cancellationToken = default);
}
