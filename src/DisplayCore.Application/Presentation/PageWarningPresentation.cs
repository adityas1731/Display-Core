using DisplayCore.Application.Displays;
using DisplayCore.Core.Displays;
using DisplayCore.Application.Wallpapers;

namespace DisplayCore.Application.Presentation;

public sealed record PageWarningPresentation(IReadOnlyList<string> Displays,
    IReadOnlyList<string> Profiles, IReadOnlyList<string> Wallpapers);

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

        var wallpaperWarnings = snapshot.Displays
            .Where(entry => !string.IsNullOrWhiteSpace(entry.Wallpaper?.Warning))
            .Select(entry => entry.Wallpaper!.RestoreState == WallpaperRestoreState.Blocked
                    && entry.Wallpaper.Warning!.Contains("missing", StringComparison.OrdinalIgnoreCase)
                ? $"The saved wallpaper image for {entry.Display.Name} is unavailable."
                : "Wallpaper information is temporarily unavailable for one or more displays.")
            .Concat(snapshot.Warnings.Any(warning => warning.StartsWith("Wallpaper:", StringComparison.OrdinalIgnoreCase))
                ? ["Wallpaper information is temporarily unavailable for one or more displays."]
                : [])
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        return new(displayWarnings, profileWarnings, wallpaperWarnings);
    }
}
