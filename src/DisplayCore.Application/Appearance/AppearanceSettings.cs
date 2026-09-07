namespace DisplayCore.Application.Appearance;

public enum AppearancePreference
{
    System,
    Light,
    Dark
}

public sealed record AppearanceOption(AppearancePreference Value, string Label);

public static class AppearancePresentation
{
    public static IReadOnlyList<AppearanceOption> Options { get; } = Array.AsReadOnly<AppearanceOption>([
        new(AppearancePreference.System, "System"),
        new(AppearancePreference.Light, "Light"),
        new(AppearancePreference.Dark, "Dark")
    ]);

    public static int ToIndex(AppearancePreference preference) => preference switch
    {
        AppearancePreference.Light => 1,
        AppearancePreference.Dark => 2,
        _ => 0
    };

    public static AppearancePreference FromIndex(int index) => index switch
    {
        1 => AppearancePreference.Light,
        2 => AppearancePreference.Dark,
        _ => AppearancePreference.System
    };

    public static AppearancePreference Parse(string? value) =>
        Enum.TryParse<AppearancePreference>(value, ignoreCase: true, out var parsed)
        && Enum.IsDefined(parsed) ? parsed : AppearancePreference.System;
}

public interface IAppearancePreferenceStore
{
    Task<string?> LoadAsync(CancellationToken cancellationToken = default);
    Task SaveAsync(string preference, CancellationToken cancellationToken = default);
}

public sealed class AppearanceSettings(IAppearancePreferenceStore store)
{
    public AppearancePreference Current { get; private set; } = AppearancePreference.System;

    public async Task<AppearancePreference> LoadAsync(CancellationToken cancellationToken = default)
    {
        Current = AppearancePresentation.Parse(await store.LoadAsync(cancellationToken));
        return Current;
    }

    public async Task SetAsync(AppearancePreference preference, CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(preference)) throw new ArgumentOutOfRangeException(nameof(preference));
        await store.SaveAsync(preference.ToString(), cancellationToken);
        Current = preference;
    }
}

public sealed class AppearanceSettingsException(string message, Exception? innerException = null)
    : Exception(message, innerException);
