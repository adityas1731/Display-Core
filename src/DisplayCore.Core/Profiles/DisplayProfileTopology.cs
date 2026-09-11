using DisplayCore.Core.Displays;

namespace DisplayCore.Core.Profiles;

public sealed record CanonicalDisplayProfileTarget(
    DisplayIdentity DisplayId,
    bool Primary,
    DesktopPosition Position,
    DisplayResolution Resolution,
    RefreshRate RefreshRate,
    DisplayOrientation Orientation);

/// <summary>
/// Identity-based profile topology with collection order and common desktop translation removed.
/// Disabled displays may compact a captured subset only when their complete bounds lie between
/// the selected primary and another selected display.
/// </summary>
public sealed class DisplayProfileTopology
{
    private DisplayProfileTopology(IReadOnlyList<CanonicalDisplayProfileTarget> displays) => Displays = displays;

    public IReadOnlyList<CanonicalDisplayProfileTarget> Displays { get; }

    public static DisplayProfileTopology Create(IEnumerable<DisplayProfileTarget> source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var targets = source.ToArray();
        var enabled = targets.Where(target => target.Enabled).ToArray();
        if (enabled.Length == 0) return new([]);
        var anchor = enabled.SingleOrDefault(target => target.Primary)
            ?? enabled.OrderBy(target => target.DisplayId.Value).First();
        var excluded = targets.Where(target => !target.Enabled).ToArray();
        var canonical = enabled.Select(target => new CanonicalDisplayProfileTarget(
                target.DisplayId,
                target.Primary,
                NormalizePosition(anchor, target, excluded),
                target.Resolution,
                Normalize(target.RefreshRate),
                target.Orientation))
            .OrderBy(target => target.DisplayId.Value)
            .ToArray();
        return new(canonical);
    }

    public static IReadOnlyList<DisplayProfileTarget> NormalizeTargets(
        IEnumerable<DisplayProfileTarget> source)
    {
        var targets = source.ToArray();
        var positions = Create(targets).Displays.ToDictionary(target => target.DisplayId, target => target.Position);
        return targets.Select(target => target.Enabled && positions.TryGetValue(target.DisplayId, out var position)
                ? target with { Position = position }
                : target)
            .ToArray();
    }

    public bool IsEquivalentTo(DisplayProfileTopology other) => DifferenceFrom(other) is null;

    public string? DifferenceFrom(DisplayProfileTopology other)
    {
        ArgumentNullException.ThrowIfNull(other);
        var expectedIds = Displays.Select(target => target.DisplayId).ToArray();
        var actualIds = other.Displays.Select(target => target.DisplayId).ToArray();
        if (!expectedIds.SequenceEqual(actualIds)) return "enabled display membership differs";
        for (var index = 0; index < Displays.Count; index++)
        {
            var expected = Displays[index];
            var actual = other.Displays[index];
            if (expected.Primary != actual.Primary) return $"display={expected.DisplayId} primary state differs";
            if (expected.Position != actual.Position)
                return $"display={expected.DisplayId} requestedRelative=({expected.Position.X},{expected.Position.Y}) "
                    + $"observedRelative=({actual.Position.X},{actual.Position.Y}) reason=relative position differs";
            if (expected.Resolution != actual.Resolution)
                return $"display={expected.DisplayId} resolution differs";
            if (expected.Orientation != actual.Orientation)
                return $"display={expected.DisplayId} orientation differs";
            if (expected.RefreshRate != actual.RefreshRate)
                return $"display={expected.DisplayId} refresh rate differs";
        }
        return null;
    }

    public override string ToString() => string.Join("; ", Displays.Select(target =>
        $"{target.DisplayId}:primary={target.Primary},relative=({target.Position.X},{target.Position.Y}),"
        + $"mode={target.Resolution.Width}x{target.Resolution.Height}@{target.RefreshRate.Numerator}/{target.RefreshRate.Denominator},"
        + $"orientation={target.Orientation}"));

    public static string FormatRaw(IEnumerable<DisplayProfileTarget> targets) => string.Join("; ", targets
        .Where(target => target.Enabled)
        .OrderBy(target => target.DisplayId.Value)
        .Select(target => $"{target.DisplayId}:primary={target.Primary},position=({target.Position.X},{target.Position.Y}),"
            + $"mode={target.Resolution.Width}x{target.Resolution.Height}@{target.RefreshRate.Numerator}/{target.RefreshRate.Denominator},"
            + $"orientation={target.Orientation}"));

    private static DesktopPosition NormalizePosition(DisplayProfileTarget anchor,
        DisplayProfileTarget target, IReadOnlyList<DisplayProfileTarget> excluded)
    {
        var x = checked(target.Position.X - anchor.Position.X);
        var y = checked(target.Position.Y - anchor.Position.Y);
        if (target.DisplayId == anchor.DisplayId) return new(0, 0);

        foreach (var hidden in excluded)
        {
            var hiddenSize = EffectiveSize(hidden);
            if (BetweenHorizontally(anchor, target, hidden, hiddenSize.Width))
                x = checked(x - Math.Sign(x) * hiddenSize.Width);
            if (BetweenVertically(anchor, target, hidden, hiddenSize.Height))
                y = checked(y - Math.Sign(y) * hiddenSize.Height);
        }
        return new(x, y);
    }

    private static bool BetweenHorizontally(DisplayProfileTarget anchor, DisplayProfileTarget target,
        DisplayProfileTarget hidden, int hiddenWidth)
    {
        if (target.Position.X > anchor.Position.X)
            return hidden.Position.X >= checked(anchor.Position.X + EffectiveSize(anchor).Width)
                && checked(hidden.Position.X + hiddenWidth) <= target.Position.X;
        if (target.Position.X < anchor.Position.X)
            return hidden.Position.X >= checked(target.Position.X + EffectiveSize(target).Width)
                && checked(hidden.Position.X + hiddenWidth) <= anchor.Position.X;
        return false;
    }

    private static bool BetweenVertically(DisplayProfileTarget anchor, DisplayProfileTarget target,
        DisplayProfileTarget hidden, int hiddenHeight)
    {
        if (target.Position.Y > anchor.Position.Y)
            return hidden.Position.Y >= checked(anchor.Position.Y + EffectiveSize(anchor).Height)
                && checked(hidden.Position.Y + hiddenHeight) <= target.Position.Y;
        if (target.Position.Y < anchor.Position.Y)
            return hidden.Position.Y >= checked(target.Position.Y + EffectiveSize(target).Height)
                && checked(hidden.Position.Y + hiddenHeight) <= anchor.Position.Y;
        return false;
    }

    private static (int Width, int Height) EffectiveSize(DisplayProfileTarget target) =>
        target.Orientation is DisplayOrientation.Portrait or DisplayOrientation.PortraitFlipped
            ? (checked((int)target.Resolution.Height), checked((int)target.Resolution.Width))
            : (checked((int)target.Resolution.Width), checked((int)target.Resolution.Height));

    private static RefreshRate Normalize(RefreshRate rate)
    {
        if (rate.Numerator == 0 || rate.Denominator == 0) return rate;
        var divisor = GreatestCommonDivisor(rate.Numerator, rate.Denominator);
        return new(rate.Numerator / divisor, rate.Denominator / divisor);
    }

    private static uint GreatestCommonDivisor(uint left, uint right)
    {
        while (right != 0) (left, right) = (right, left % right);
        return left;
    }
}
