using DisplayCore.Application.Displays;
using DisplayCore.Core.Displays;
using DisplayCore.Application.Wallpapers;

namespace DisplayCore.Application.Presentation;

public sealed record PageWarningPresentation(IReadOnlyList<string> Displays,
    IReadOnlyList<string> Profiles, IReadOnlyList<string> Wallpapers,
    bool ShowWallpaperSettingsLink = false, bool ShowWallpaperRestoreAction = false,
    string WallpaperTitle = "");

public static class PageWarningPresenter
{
    public static PageWarningPresentation Create(DisplaySnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var wallpaperDetails = snapshot.Displays.Select(entry => entry.Wallpaper?.Warning)
            .Where(warning => !string.IsNullOrWhiteSpace(warning)).Cast<string>().ToArray();
        var displayWarnings = snapshot.Warnings
            .Where(warning => !warning.StartsWith("Wallpaper:", StringComparison.OrdinalIgnoreCase)
                && !wallpaperDetails.Contains(warning, StringComparer.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        var identityBlocked = snapshot.Displays.Any(entry => entry.Display.IsActive && entry.Identity is not
        {
            Id: not null,
            Result: IdentityResult.New or IdentityResult.Matched,
            Confidence: IdentityConfidence.Strong or IdentityConfidence.Exact
        });
        var profileWarnings = identityBlocked
            ? new[] { "One or more active displays do not have a trusted persistent identity. Profiles requiring them may be unavailable." }
            : [];

        var nonPictureModes = snapshot.Displays
            .Where(entry => entry.Display.IsActive && entry.Wallpaper is not null)
            .Select(entry => entry.Wallpaper!.DesktopState)
            .Where(state => state != WallpaperDesktopState.Picture)
            .Distinct()
            .ToArray();
        var activePictures = snapshot.Displays.Where(entry => entry.Display.IsActive
            && entry.Wallpaper is { DesktopState: WallpaperDesktopState.Picture, Eligible: true }
            && entry.Identity?.Id is not null).ToArray();
        var savedPaths = activePictures.Select(entry => entry.Wallpaper!.Saved?.Path)
            .Where(path => !string.IsNullOrWhiteSpace(path)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var duplicatedCurrentPicture = activePictures
            .Where(entry => !string.IsNullOrWhiteSpace(entry.Wallpaper!.CurrentPath))
            .GroupBy(entry => entry.Wallpaper!.CurrentPath!, StringComparer.OrdinalIgnoreCase)
            .Any(group => group.Count() > 1);
        var savedPictureNeedsRestore = savedPaths.Length > 1 && duplicatedCurrentPicture
            && activePictures.Any(entry => entry.Wallpaper!.Saved?.Path is { } saved
                && !string.Equals(saved, entry.Wallpaper.CurrentPath, StringComparison.OrdinalIgnoreCase));
        var wallpaperTitle = nonPictureModes.Length == 1
            ? NonPictureModeTitle(nonPictureModes[0])
            : nonPictureModes.Length > 1 ? "Picture mode required" : string.Empty;
        var modeWarnings = nonPictureModes.Length > 0
            ? new[] { NonPictureModeWarning(nonPictureModes) }
            : [];
        var wallpaperWarnings = modeWarnings
            .Concat(snapshot.Displays
            .Where(entry => entry.Wallpaper?.DesktopState == WallpaperDesktopState.Picture
                && !string.IsNullOrWhiteSpace(entry.Wallpaper.Warning))
            .Select(entry => entry.Wallpaper!.RestoreState == WallpaperRestoreState.Blocked
                  && entry.Wallpaper.Warning!.Contains("missing", StringComparison.OrdinalIgnoreCase)
                    ? $"The saved wallpaper image for {entry.Display.Name} is unavailable."
                    : "Wallpaper information is temporarily unavailable for one or more displays."))
            .Concat(nonPictureModes.Length == 0
                && snapshot.Warnings.Any(warning => warning.StartsWith("Wallpaper:", StringComparison.OrdinalIgnoreCase))
                ? ["Wallpaper information is temporarily unavailable for one or more displays."]
                : [])
            .Concat(savedPictureNeedsRestore
                ? ["Windows is showing the same wallpaper on multiple displays. Your saved per-display wallpapers can be restored"]
                : [])
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        return new(displayWarnings, profileWarnings, wallpaperWarnings, nonPictureModes.Length > 0,
            savedPictureNeedsRestore, wallpaperTitle);
    }

    private static string NonPictureModeTitle(WallpaperDesktopState state) => state switch
    {
        WallpaperDesktopState.Slideshow => "Slideshow",
        WallpaperDesktopState.Spotlight => "Windows Spotlight",
        WallpaperDesktopState.SolidColor => "Solid color",
        WallpaperDesktopState.Span => "Span",
        WallpaperDesktopState.Disabled => "Background images disabled",
        WallpaperDesktopState.RemoteSession => "Remote session",
        _ => "Picture mode required"
    };

    private static string NonPictureModeWarning(IReadOnlyCollection<WallpaperDesktopState> states)
    {
        if (states.Count == 1 && states.Contains(WallpaperDesktopState.RemoteSession))
            return "DisplayCore can’t manage per-display wallpapers during a remote session. "
                + "Your saved wallpapers are safe. Reconnect locally and use Picture mode to restore them.";
        if (states.Count == 1 && states.Contains(WallpaperDesktopState.Disabled))
            return "Desktop background images are turned off. Your saved wallpapers are safe. "
                + "Enable backgrounds, choose Picture, then restore them.";
        if (states.Count == 1 && states.Contains(WallpaperDesktopState.Unknown))
            return "DisplayCore couldn’t confirm Picture mode. Your saved wallpapers are safe. "
                + "Choose Picture in Windows Background settings, then restore them.";
        return "DisplayCore needs Picture mode to keep a different wallpaper on each display. "
            + "Your saved wallpapers are safe. Switch Windows Background to Picture, then restore them.";
    }
}
