using DisplayCore.Core.Displays;

namespace DisplayCore.Core.Profiles;

public sealed record DisplayProfileTarget(
    DisplayIdentity DisplayId,
    bool Enabled,
    bool Primary,
    DesktopPosition Position,
    DisplayResolution Resolution,
    RefreshRate RefreshRate,
    DisplayOrientation Orientation);

public sealed record DisplayProfile(
    Guid Id,
    string Name,
    IReadOnlyList<DisplayProfileTarget> Displays,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public static class DisplayProfileValidator
{
    public static IReadOnlyList<string> Validate(DisplayProfile profile)
    {
        var errors = new List<string>();
        if (profile.Id == Guid.Empty) errors.Add("Profile ID is empty.");
        if (string.IsNullOrWhiteSpace(profile.Name) || profile.Name.Trim().Length > 100)
            errors.Add("Profile name must contain 1-100 characters.");
        if (profile.Displays is null || profile.Displays.Count == 0)
            errors.Add("Profile contains no displays.");
        else
        {
            if (profile.Displays.Select(display => display.DisplayId).Distinct().Count() != profile.Displays.Count)
                errors.Add("Profile contains duplicate display identities.");
            var enabled = profile.Displays.Where(display => display.Enabled).ToArray();
            if (enabled.Length == 0) errors.Add("Profile would disable every display.");
            if (enabled.Count(display => display.Primary) == 0) errors.Add("Profile has no enabled primary display.");
            if (enabled.Count(display => display.Primary) > 1) errors.Add("Profile has multiple enabled primary displays.");
            if (enabled.Any(display => display.Primary && display.Position != new DesktopPosition(0, 0)))
                errors.Add("The enabled primary display must be positioned at the desktop origin (0,0).");
            if (profile.Displays.Any(display => !display.Enabled && display.Primary))
                errors.Add("A disabled display cannot be primary.");
            foreach (var display in profile.Displays)
            {
                if (display.DisplayId.Value == Guid.Empty) errors.Add("Profile contains an empty display identity.");
                if (display.Resolution.Width == 0 || display.Resolution.Height == 0)
                    errors.Add($"Display {display.DisplayId} has an invalid resolution.");
                if (display.RefreshRate.Numerator == 0 || display.RefreshRate.Denominator == 0)
                    errors.Add($"Display {display.DisplayId} has an invalid refresh rate.");
                if (display.Orientation == DisplayOrientation.Unknown)
                    errors.Add($"Display {display.DisplayId} has an unknown orientation.");
            }
        }
        if (profile.CreatedAt == default || profile.UpdatedAt < profile.CreatedAt)
            errors.Add("Profile timestamps are invalid.");
        return errors.Distinct().ToArray();
    }
}
