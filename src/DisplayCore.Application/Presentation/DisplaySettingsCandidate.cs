using DisplayCore.Application.Displays;
using DisplayCore.Core.Displays;

namespace DisplayCore.Application.Presentation;

/// <summary>Ephemeral UI state. Windows remains the source of truth.</summary>
public sealed class DisplaySettingsCandidate
{
    private DisplaySettingsSnapshot _baseline;
    private DisplaySettingsSnapshot? _provisional;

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
    public AdvancedColorCapability AdvancedColor => _baseline.AdvancedColor
        ?? AdvancedColorCapability.Unknown();
    public ColorProfileCapability ColorProfiles => _baseline.ColorProfiles
        ?? ColorProfileCapability.Unsupported();
    public BrightnessCapability Brightness => _baseline.Brightness
        ?? BrightnessCapability.Unsupported();
    public IReadOnlyList<DisplayResolution> Resolutions => _baseline.ModeCatalog.Modes
        .Select(mode => ResolutionForOrientation(mode.Resolution, Orientation)).Distinct()
        .OrderByDescending(mode => mode.Width * (ulong)mode.Height)
        .ThenByDescending(mode => mode.Width).ToArray();
    public IReadOnlyList<RefreshRate> RefreshRates => _baseline.ModeCatalog.Modes
        .Where(mode => ResolutionForOrientation(mode.Resolution, Orientation) == Resolution)
        .Select(mode => mode.RefreshRate).Distinct()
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
                .Where(mode => ResolutionForOrientation(mode.Resolution, Orientation) == resolution)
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
        Resolution = ResolutionForOrientation(Resolution, orientation);
        Orientation = orientation;
        if (!RefreshRates.Contains(RefreshRate))
            RefreshRate = _baseline.ModeCatalog.Modes
                .Where(mode => ResolutionForOrientation(mode.Resolution, orientation) == Resolution)
                .OrderByDescending(mode => mode.IsPreferred)
                .ThenByDescending(mode => mode.RefreshRate.Hertz)
                .First().RefreshRate;
        return true;
    }

    public bool IsSupportedBy(DisplayModeCatalogResult catalog) => catalog.Modes.Any(mode =>
        ResolutionForOrientation(mode.Resolution, Orientation) == Resolution
        && mode.RefreshRate == RefreshRate);

    public bool HasAuthoritativeBaseline(DisplaySettingsSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return DisplaySettingsFingerprint.Create(snapshot)
            == DisplaySettingsFingerprint.Create(_baseline);
    }

    public bool RefreshBrightness(BrightnessCapability? brightness)
    {
        brightness ??= BrightnessCapability.Unsupported();
        if (Brightness == brightness) return false;
        _baseline = _baseline with { Brightness = brightness };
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

    public void PromoteVerified(DisplaySettingsSnapshot verified)
    {
        ArgumentNullException.ThrowIfNull(verified);
        if (verified.DisplayId != DisplayId)
            throw new InvalidOperationException("A display-settings baseline cannot change identity.");
        _baseline = verified;
        Resolution = verified.Resolution;
        RefreshRate = verified.RefreshRate;
        Orientation = verified.Orientation;
        ScalePercent = verified.Scale?.IsSupported == true ? verified.Scale.CurrentPercent : null;
        _provisional = null;
    }

    public void CaptureVerifiedProvisional(DisplaySettingsSnapshot provisional)
    {
        ArgumentNullException.ThrowIfNull(provisional);
        if (provisional.DisplayId != DisplayId)
            throw new InvalidOperationException("A provisional display-settings snapshot cannot change identity.");
        var baselineIds = _baseline.BaselineTopology.Select(target => target.DisplayId).ToHashSet();
        var provisionalIds = provisional.BaselineTopology.Select(target => target.DisplayId).ToHashSet();
        if (!baselineIds.SetEquals(provisionalIds))
            throw new InvalidOperationException("The active display topology changed during provisional verification.");
        _provisional = provisional;
    }

    private static DisplayResolution ResolutionForOrientation(DisplayResolution resolution,
        DisplayOrientation orientation)
    {
        var minimum = Math.Min(resolution.Width, resolution.Height);
        var maximum = Math.Max(resolution.Width, resolution.Height);
        return orientation is DisplayOrientation.Portrait or DisplayOrientation.PortraitFlipped
            ? new(minimum, maximum)
            : new(maximum, minimum);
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

    /// <summary>
    /// Creates a rollback request whose expected state is the provisional configuration that
    /// DisplayCore just applied, while its requested state is the last verified baseline.
    /// This preserves the normal fresh-discovery/stale-state protection during safety reverts.
    /// </summary>
    public DisplayLayoutRequest CreateRevertRequest()
    {
        if (_provisional is not null)
            return CreateVerifiedRevertRequest(_provisional);
        var provisionalPositions = ReflowPositions();
        return new(_baseline.BaselineTopology.Select(target =>
        {
            var isSelected = target.DisplayId == DisplayId;
            return new DisplayLayoutTarget(
                target.DisplayId,
                target.Primary,
                target.OriginalPrimary,
                provisionalPositions[target.DisplayId],
                target.OriginalPosition,
                isSelected ? Resolution : target.Resolution,
                isSelected ? RefreshRate : target.RefreshRate,
                isSelected ? Orientation : target.Orientation)
            {
                RequestedResolution = target.Resolution,
                RequestedRefreshRate = target.RefreshRate,
                RequestedOrientation = target.Orientation,
                RouteFingerprint = target.RouteFingerprint
            };
        }).ToArray());
    }

    private DisplayLayoutRequest CreateVerifiedRevertRequest(DisplaySettingsSnapshot provisional)
    {
        var currentById = provisional.BaselineTopology.ToDictionary(target => target.DisplayId);
        return new(_baseline.BaselineTopology.Select(target =>
        {
            var current = currentById[target.DisplayId];
            return new DisplayLayoutTarget(
                target.DisplayId,
                current.OriginalPrimary,
                target.OriginalPrimary,
                current.OriginalPosition,
                target.OriginalPosition,
                current.Resolution,
                current.RefreshRate,
                current.Orientation)
            {
                RequestedResolution = target.Resolution,
                RequestedRefreshRate = target.RefreshRate,
                RequestedOrientation = target.Orientation,
                RouteFingerprint = current.RouteFingerprint
            };
        }).ToArray());
    }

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

public sealed record DisplaySettingsFingerprint(
    DisplayIdentity DisplayId,
    DisplayResolution Resolution,
    RefreshRate RefreshRate,
    DisplayOrientation Orientation,
    bool ScaleSupported,
    uint? ScalePercent,
    string? ScaleRouteToken,
    string? ScaleSourceRouteToken,
    string EditorData,
    string Topology)
{
    public static DisplaySettingsFingerprint Create(DisplaySettingsSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var topology = string.Join(";", snapshot.BaselineTopology
            .OrderBy(target => target.DisplayId.Value)
            .Select(target => string.Join("|", target.DisplayId, target.OriginalPrimary,
                target.OriginalPosition.X, target.OriginalPosition.Y,
                target.Resolution.Width, target.Resolution.Height,
                target.RefreshRate.Numerator, target.RefreshRate.Denominator,
                target.Orientation, target.RouteFingerprint)));
        var editorData = string.Join(";",
            string.Join(",", snapshot.ModeCatalog.Modes
                .OrderBy(mode => mode.Resolution.Width).ThenBy(mode => mode.Resolution.Height)
                .ThenBy(mode => mode.RefreshRate.Numerator).ThenBy(mode => mode.RefreshRate.Denominator)
                .Select(mode => $"{mode.Resolution.Width}x{mode.Resolution.Height}@{mode.RefreshRate.Numerator}/{mode.RefreshRate.Denominator}:{mode.IsPreferred}")),
            snapshot.Advanced.ScalePercent, snapshot.Advanced.DesktopResolution,
            snapshot.Advanced.ActiveSignalResolution, snapshot.Advanced.BitsPerColorChannel,
            snapshot.Advanced.ColorEncoding, snapshot.Advanced.ColorSpace,
            snapshot.Advanced.AdapterName, snapshot.Advanced.Connector,
            snapshot.Advanced.DynamicRefreshState,
            snapshot.Scale?.RecommendedPercent,
            string.Join(",", snapshot.Scale?.Options ?? []),
            snapshot.AdvancedColor?.IsKnown, snapshot.AdvancedColor?.HdrSupported,
            snapshot.AdvancedColor?.HdrEnabled, snapshot.AdvancedColor?.WideColorSupported,
            snapshot.AdvancedColor?.WideColorEnabled, snapshot.AdvancedColor?.ActiveMode,
            snapshot.AdvancedColor?.SdrWhiteLevelNits,
            snapshot.AdvancedColor?.BitsPerColorChannel,
            snapshot.AdvancedColor?.ColorEncoding, snapshot.AdvancedColor?.ColorSpace,
            snapshot.AdvancedColor?.CanSetHdr, snapshot.AdvancedColor?.RouteToken,
            snapshot.ColorProfiles?.IsSupported, snapshot.ColorProfiles?.Scope,
            snapshot.ColorProfiles?.DefaultStandardProfile,
            snapshot.ColorProfiles?.DefaultExtendedProfile,
            string.Join(",", snapshot.ColorProfiles?.AssociatedProfiles.Select(profile =>
                $"{profile.Kind}:{profile.Identifier}") ?? []),
            snapshot.ColorProfiles?.CanSetDefault, snapshot.ColorProfiles?.RouteToken);
        return new(snapshot.DisplayId, snapshot.Resolution, snapshot.RefreshRate,
            snapshot.Orientation, snapshot.Scale?.IsSupported == true,
            snapshot.Scale?.CurrentPercent, snapshot.Scale?.RouteToken,
            snapshot.Scale?.SourceRouteToken, editorData, topology);
    }
}

public sealed class DisplaySettingsNotificationGate
{
    private bool _active;
    private bool _deferred;

    public void Begin()
    {
        _active = true;
        _deferred = false;
    }

    public bool ShouldRefreshNow()
    {
        if (!_active) return true;
        _deferred = true;
        return false;
    }

    public bool Complete()
    {
        _active = false;
        var deferred = _deferred;
        _deferred = false;
        return deferred;
    }
}
