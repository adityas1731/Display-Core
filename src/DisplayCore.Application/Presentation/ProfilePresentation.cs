using DisplayCore.Core.Displays;
using DisplayCore.Core.Profiles;

namespace DisplayCore.Application.Presentation;

public sealed record ProfileDisplayPresentation(DisplayIdentity Identity, string Name, bool Enabled,
    bool IsPrimary, DisplayResolution Resolution, RefreshRate RefreshRate, DesktopPosition Position,
    DisplayOrientation Orientation);

public sealed record ProfilePreview(DisplayProfile Profile, IReadOnlyList<ProfileDisplayPresentation> Displays,
    IReadOnlyList<NormalizedDisplayTile> EnabledLayout, int EnabledCount, string? PrimaryName);

public static class ProfilePresentation
{
    public static ProfilePreview CreatePreview(DisplayProfile profile,
        IEnumerable<KnownDisplayPresentation> knownDisplays)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var names = knownDisplays.ToDictionary(item => item.Identity, item => item.Name);
        var displays = profile.Displays.Select(target => new ProfileDisplayPresentation(target.DisplayId,
            names.GetValueOrDefault(target.DisplayId, "Known display"), target.Enabled, target.Primary,
            target.Resolution, target.RefreshRate, target.Position, target.Orientation)).ToArray();
        var layoutSource = displays.Where(display => display.Enabled).Select(display => new DisplayPresentation(
            display.Identity, display.Name, true, display.IsPrimary, display.Resolution, display.RefreshRate,
            display.Position, display.Orientation, DisplayConnection.Unknown, null, null));
        return new(profile, displays, DisplayTopologyViewModel.Normalize(layoutSource),
            displays.Count(display => display.Enabled), displays.SingleOrDefault(display => display.Enabled && display.IsPrimary)?.Name);
    }

    public static bool MatchesCurrent(DisplayProfile profile, IEnumerable<DisplayPresentation> current)
    {
        var allActive = current.Where(display => display.IsActive).ToArray();
        if (allActive.Any(display => display.Identity is null)) return false;
        var active = allActive;
        var enabled = profile.Displays.Where(display => display.Enabled).ToArray();
        if (active.Length != enabled.Length) return false;
        foreach (var target in enabled)
        {
            var display = active.SingleOrDefault(item => item.Identity == target.DisplayId);
            if (display is null || display.IsPrimary != target.Primary || display.Position != target.Position
                || display.Resolution != target.Resolution || display.Orientation != target.Orientation
                || !Equivalent(display.RefreshRate, target.RefreshRate)) return false;
        }
        return true;
    }

    private static bool Equivalent(RefreshRate left, RefreshRate right) =>
        left.Hertz is { } leftHertz && right.Hertz is { } rightHertz && Math.Abs(leftHertz - rightHertz) < 0.05;
}
