using DisplayCore.Application.Displays;
using DisplayCore.Core.Displays;

namespace DisplayCore.Application.Presentation;

/// <summary>Ephemeral UI state. Windows remains the source of truth.</summary>
public sealed class DisplaySettingsCandidate
{
    private readonly DisplaySettingsSnapshot _baseline;

    public DisplaySettingsCandidate(DisplaySettingsSnapshot baseline)
    {
        _baseline = baseline ?? throw new ArgumentNullException(nameof(baseline));
        Resolution = baseline.Resolution;
        RefreshRate = baseline.RefreshRate;
        Orientation = baseline.Orientation;
        ScalePercent = baseline.Scale?.IsSupported == true ? baseline.Scale.CurrentPercent : null;
    }

    public DisplayIdentity DisplayId => _baseline.DisplayId;
    public DisplayResolution Resolution { get; private set; }
    public RefreshRate RefreshRate { get; private set; }
    public DisplayOrientation Orientation { get; private set; }
    public uint? ScalePercent { get; private set; }
    public uint? BaselineScalePercent => _baseline.Scale?.CurrentPercent;
    public uint? RecommendedScalePercent => _baseline.Scale?.RecommendedPercent;
    public string? ScaleRouteToken => _baseline.Scale?.RouteToken;
    public string? ScaleSourceRouteToken => _baseline.Scale?.SourceRouteToken;
    public IReadOnlyList<uint> SupportedScalePercents => _baseline.Scale?.Options ?? [];
    public bool HasEditableScale => _baseline.Scale is { IsSupported: true, CurrentPercent: not null,
        RecommendedPercent: not null, RouteToken: not null } && SupportedScalePercents.Count > 0;
    public DisplayAdvancedInfo Advanced => _baseline.Advanced;
    public IReadOnlyList<DisplayResolution> Resolutions => _baseline.ModeCatalog.Modes
        .Select(mode => mode.Resolution).Distinct().OrderByDescending(mode => mode.Width * (ulong)mode.Height)
        .ThenByDescending(mode => mode.Width).ToArray();
    public IReadOnlyList<RefreshRate> RefreshRates => _baseline.ModeCatalog.Modes
        .Where(mode => mode.Resolution == Resolution).Select(mode => mode.RefreshRate).Distinct()
        .OrderByDescending(rate => rate.Hertz).ToArray();
    public bool ModeIsDirty => Resolution != _baseline.Resolution || RefreshRate != _baseline.RefreshRate
        || Orientation != _baseline.Orientation;
    public bool ScaleIsDirty => HasEditableScale && ScalePercent != BaselineScalePercent;
    public bool IsDirty => ModeIsDirty || ScaleIsDirty;

    public bool SetResolution(DisplayResolution resolution)
    {
        if (Resolution == resolution || !Resolutions.Contains(resolution)) return false;
        Resolution = resolution;
        if (!RefreshRates.Contains(RefreshRate))
            RefreshRate = _baseline.ModeCatalog.Modes
                .Where(mode => mode.Resolution == resolution)
                .OrderByDescending(mode => mode.IsPreferred)
                .ThenByDescending(mode => mode.RefreshRate.Hertz)
                .First().RefreshRate;
        return true;
    }

    public bool SetRefreshRate(RefreshRate refreshRate)
    {
        if (RefreshRate == refreshRate || !RefreshRates.Contains(refreshRate)) return false;
        RefreshRate = refreshRate;
        return true;
    }

    public bool SetOrientation(DisplayOrientation orientation)
    {
        if (orientation is DisplayOrientation.Unknown || Orientation == orientation) return false;
        Orientation = orientation;
        return true;
    }

    public bool SetScale(uint percent)
    {
        if (!HasEditableScale || ScalePercent == percent || !SupportedScalePercents.Contains(percent))
            return false;
        ScalePercent = percent;
        return true;
    }

    public void Reset()
    {
        Resolution = _baseline.Resolution;
        RefreshRate = _baseline.RefreshRate;
        Orientation = _baseline.Orientation;
        ScalePercent = BaselineScalePercent;
    }

    public DisplayLayoutRequest CreateRequest()
    {
        var positions = ReflowPositions();
        return new(_baseline.BaselineTopology.Select(target =>
        {
            var next = target with { RequestedPosition = positions[target.DisplayId] };
            return target.DisplayId == DisplayId
                ? next with
                {
                    RequestedResolution = Resolution,
                    RequestedRefreshRate = RefreshRate,
                    RequestedOrientation = Orientation
                }
                : next;
        }).ToArray());
    }

    public DisplayLayoutRequest CreateBaselineRequest() =>
        new(_baseline.BaselineTopology.Select(target => target with
        {
            Primary = target.OriginalPrimary,
            RequestedPosition = target.OriginalPosition,
            RequestedResolution = target.Resolution,
            RequestedRefreshRate = target.RefreshRate,
            RequestedOrientation = target.Orientation
        }).ToArray());

    private IReadOnlyDictionary<DisplayIdentity, DesktopPosition> ReflowPositions()
    {
        var baseline = _baseline.BaselineTopology.ToDictionary(target => target.DisplayId,
            target => Rectangle(target, target.Resolution, target.Orientation, target.OriginalPosition));
        var positions = _baseline.BaselineTopology.ToDictionary(target => target.DisplayId,
            target => target.OriginalPosition);
        if (Resolution == _baseline.Resolution && Orientation == _baseline.Orientation)
            return positions;
        var selected = _baseline.BaselineTopology.Single(target => target.DisplayId == DisplayId);
        var placed = new Dictionary<DisplayIdentity, DisplayLayoutRectangle>
        {
            [DisplayId] = Rectangle(selected, Resolution, Orientation, selected.OriginalPosition)
        };
        var queue = new Queue<DisplayIdentity>();
        queue.Enqueue(DisplayId);
        while (queue.Count > 0)
        {
            var currentId = queue.Dequeue();
            var oldCurrent = baseline[currentId];
            var newCurrent = placed[currentId];
            foreach (var neighbor in baseline.Values.Where(item => !placed.ContainsKey(item.DisplayId)))
            {
                if (!TryPlaceAdjacent(oldCurrent, newCurrent, neighbor, out var next)) continue;
                placed[neighbor.DisplayId] = next;
                positions[neighbor.DisplayId] = new(next.X, next.Y);
                queue.Enqueue(neighbor.DisplayId);
            }
        }
        return positions;
    }

    private static DisplayLayoutRectangle Rectangle(DisplayLayoutTarget target,
        DisplayResolution resolution, DisplayOrientation orientation, DesktopPosition position)
    {
        var size = DisplayLayoutGeometry.LogicalSize(resolution, orientation);
        return new(target.DisplayId, position.X, position.Y, size.Width, size.Height);
    }

    private static bool TryPlaceAdjacent(DisplayLayoutRectangle oldCurrent,
        DisplayLayoutRectangle newCurrent, DisplayLayoutRectangle neighbor,
        out DisplayLayoutRectangle placed)
    {
        var verticalOverlap = Math.Min(oldCurrent.Bottom, neighbor.Bottom)
            - Math.Max(oldCurrent.Y, neighbor.Y);
        var horizontalOverlap = Math.Min(oldCurrent.Right, neighbor.Right)
            - Math.Max(oldCurrent.X, neighbor.X);
        if (neighbor.X == oldCurrent.Right && verticalOverlap > 0)
        {
            placed = neighbor with { X = newCurrent.Right,
                Y = newCurrent.Y + neighbor.Y - oldCurrent.Y };
            return true;
        }
        if (neighbor.Right == oldCurrent.X && verticalOverlap > 0)
        {
            placed = neighbor with { X = newCurrent.X - neighbor.Width,
                Y = newCurrent.Y + neighbor.Y - oldCurrent.Y };
            return true;
        }
        if (neighbor.Y == oldCurrent.Bottom && horizontalOverlap > 0)
        {
            placed = neighbor with { X = newCurrent.X + neighbor.X - oldCurrent.X,
                Y = newCurrent.Bottom };
            return true;
        }
        if (neighbor.Bottom == oldCurrent.Y && horizontalOverlap > 0)
        {
            placed = neighbor with { X = newCurrent.X + neighbor.X - oldCurrent.X,
                Y = newCurrent.Y - neighbor.Height };
            return true;
        }
        placed = default;
        return false;
    }
}
