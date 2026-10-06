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

    public static bool ResolveEffectiveLight(AppearancePreference preference, bool systemIsLight) => preference switch
    {
        AppearancePreference.Light => true,
        AppearancePreference.Dark => false,
        _ => systemIsLight
    };

    public static AppearancePreference FromQuickToggle(bool light) =>
        light ? AppearancePreference.Light : AppearancePreference.Dark;
}

public enum ThemeToggleInteraction { Normal, Hover, Pressed }

public readonly record struct ThemeToggleVisualState(
    double DiskX,
    double MaskWidth,
    double MaskHeight,
    double MaskY,
    double MaskRadius,
    uint TrackColor,
    uint DiskColor);

public static class ThemeTogglePresentation
{
    public const double TrackWidth = 64;
    public const double TrackHeight = 32;
    public const double TrackRadius = TrackHeight / 2;
    public const double DiskSize = 24;
    public const double DiskY = 4;
    public const double DarkDiskX = 4;
    public const double LightDiskX = TrackWidth - DarkDiskX - DiskSize;
    public const double DiskTravel = LightDiskX - DarkDiskX;
    public const double MaskRight = 2;
    public const double MaskDarkSize = 32;
    public const double MaskLightSize = 1;
    public const double MaskDarkX = TrackWidth - MaskRight - MaskDarkSize;
    public const double MaskLightX = TrackWidth - MaskRight - MaskLightSize;
    public const double MaskRightEdge = TrackWidth - MaskRight;
    public static readonly TimeSpan Duration = TimeSpan.FromMilliseconds(200);

    public static ThemeToggleVisualState State(bool light,
        ThemeToggleInteraction interaction = ThemeToggleInteraction.Normal) => light
        ? new(LightDiskX, MaskLightSize, MaskLightSize, TrackHeight / 2, .5,
            TrackColor(true, interaction), 0xffdce0e3)
        : new(DarkDiskX, MaskDarkSize, MaskDarkSize, -2, 16,
            TrackColor(false, interaction), 0xff2d2f31);

    public static uint TrackColor(bool light, ThemeToggleInteraction interaction) =>
        (light, interaction) switch
        {
            (true, ThemeToggleInteraction.Hover) => 0xff2d2f31,
            (true, ThemeToggleInteraction.Pressed) => 0xff141516,
            (true, _) => 0xff404346,
            (false, ThemeToggleInteraction.Hover) => 0xfffcfefe,
            (false, ThemeToggleInteraction.Pressed) => 0xffcdd1d5,
            _ => 0xffdce0e3
        };

    public static double EaseInOut(double progress)
    {
        var x = Math.Clamp(progress, 0, 1);
        var lower = 0d;
        var upper = 1d;
        var parameter = x;
        for (var iteration = 0; iteration < 16; iteration++)
        {
            var estimatedX = Cubic(parameter, .42, .58);
            if (Math.Abs(estimatedX - x) < .000001) break;
            if (estimatedX < x) lower = parameter;
            else upper = parameter;
            parameter = (lower + upper) / 2;
        }
        return Cubic(parameter, 0, 1);
    }

    private static double Cubic(double parameter, double firstControl, double secondControl)
    {
        var inverse = 1 - parameter;
        return 3 * inverse * inverse * parameter * firstControl
            + 3 * inverse * parameter * parameter * secondControl
            + parameter * parameter * parameter;
    }
}

public sealed class LatestAppearanceRequest
{
    private int _version;
    public int Begin() => ++_version;
    public bool IsCurrent(int version) => version == _version;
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
