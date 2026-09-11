using DisplayCore.Application.Displays;
using DisplayCore.Application.Wallpapers;
using DisplayCore.Core.Displays;

namespace DisplayCore.Platform.Windows.Wallpapers;

internal sealed record WallpaperMonitor(string Id, string? DeviceInstanceId, bool Attached,
    WallpaperReadState State, string? Path, string? Warning);
internal sealed record WallpaperMonitorMapping(WallpaperMonitor? Monitor, string Evidence, bool IsTransient = false);

internal static class WallpaperMonitorMapper
{
    internal static WallpaperMonitorMapping Map(DisplayEntry endpoint, IReadOnlyList<DisplayEntry> endpoints,
        IReadOnlyList<WallpaperMonitor> monitors, bool nativeEnumerationWasTransient = false)
    {
        var matches = monitors.Where(m => m.Attached && !string.IsNullOrWhiteSpace(m.Id) && Related(endpoint, m)).ToArray();
        if (matches.Length != 1)
            return new(null, nativeEnumerationWasTransient
                ? "Transient: Windows has not exposed a usable wallpaper monitor ID for every enumerated monitor."
                : $"Unresolved: {matches.Length} attached wallpaper monitors match device evidence.",
                nativeEnumerationWasTransient);
        var match = matches[0];
        if (endpoints.Count(e => e.Display.IsActive && Related(e, match)) != 1)
            return new(null, "Ambiguous: wallpaper monitor is shared by multiple active discovery endpoints.");
        var reason = Equal(endpoint.Display.DeviceIdentity, match.Id) ? "Exact monitor interface path" : "SetupAPI device-instance relationship";
        return new(match, $"{reason}; wallpaper monitor ID: {match.Id}");
    }
    private static bool Related(DisplayEntry e, WallpaperMonitor m) => Equal(e.Display.DeviceIdentity, m.Id)
        || Equal(e.IdentityEvidence.DeviceInstanceId, m.DeviceInstanceId);
    private static bool Equal(string? a, string? b) => DisplayIdentityEvidence.Normalize(a) is { } value && value == DisplayIdentityEvidence.Normalize(b);
}
