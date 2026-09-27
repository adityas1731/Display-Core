using DisplayCore.Application.Diagnostics;
using DisplayCore.Application.Profiles;
using DisplayCore.Core.Displays;
using DisplayCore.Core.Profiles;
using Microsoft.Extensions.Logging;

namespace DisplayCore.Application.Displays;

public sealed record DisplayLayoutTarget(
    DisplayIdentity DisplayId,
    bool OriginalPrimary,
    bool Primary,
    DesktopPosition OriginalPosition,
    DesktopPosition RequestedPosition,
    DisplayResolution Resolution,
    RefreshRate RefreshRate,
    DisplayOrientation Orientation)
{
    public DisplayResolution? RequestedResolution { get; init; }
    public RefreshRate? RequestedRefreshRate { get; init; }
    public DisplayOrientation? RequestedOrientation { get; init; }
    public string? RouteFingerprint { get; init; }

    public DisplayResolution EffectiveResolution => RequestedResolution ?? Resolution;
    public RefreshRate EffectiveRefreshRate => RequestedRefreshRate ?? RefreshRate;
    public DisplayOrientation EffectiveOrientation => RequestedOrientation ?? Orientation;
}

public sealed record DisplayLayoutRequest(IReadOnlyList<DisplayLayoutTarget> Displays);

public sealed record DisplayLayoutResult(ProfileApplyResult ApplyResult)
{
    public bool Succeeded => ApplyResult.Succeeded;
}

public interface IDisplayLayoutService
{
    Task<DisplayLayoutResult> ApplyAsync(DisplayLayoutRequest request,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Applies an ephemeral arrangement through the proven profile topology transaction. No profile is persisted.
/// </summary>
public sealed class DisplayLayoutService(
    IDisplayProvider displays,
    IDisplayProfileApplier applier,
    IProfileTransitionCoordinator transitions,
    ILogger<DisplayLayoutService>? logger = null) : IDisplayLayoutService
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ILogger<DisplayLayoutService> _logger = FailureIsolatedLogger.Wrap(logger);

    public async Task<DisplayLayoutResult> ApplyAsync(DisplayLayoutRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var transactionId = Guid.NewGuid().ToString("N")[..8];
        _logger.LogInformation("LAYOUT txn={TransactionId} requested; displays={DisplayCount}.",
            transactionId, request.Displays.Count);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            request = CanonicalizeNearAdjacentEdges(request, 64);
            var preflight = ValidateRequest(request);
            if (preflight.Count > 0)
                return Finish(transactionId, BeforeMutation(ProfileApplyStatus.FailedBeforeMutation, preflight));

            DisplaySnapshot current;
            try { current = await displays.GetDisplaysAsync(cancellationToken); }
            catch (DisplayDiscoveryException exception)
            {
                return Finish(transactionId, BeforeMutation(ProfileApplyStatus.Unavailable,
                    ["Fresh display discovery failed: " + exception.Message]));
            }

            var active = current.Displays.Where(entry => entry.Display.IsActive).ToArray();
            var fresh = ResolveFreshTargets(active);
            if (fresh.Error is not null)
                return Finish(transactionId, BeforeMutation(fresh.Status, [fresh.Error]));

            var stale = Difference(request.Displays, fresh.Targets!);
            if (stale is not null)
                return Finish(transactionId, BeforeMutation(ProfileApplyStatus.FailedBeforeMutation,
                    ["The connected display arrangement changed while it was being edited. " + stale]));

            var now = DateTimeOffset.UtcNow;
            var primary = request.Displays.Single(target => target.Primary).RequestedPosition;
            var profile = new DisplayProfile(Guid.NewGuid(), "Ephemeral display layout",
                request.Displays.Select(target => new DisplayProfileTarget(
                    target.DisplayId,
                    true,
                    target.Primary,
                    new DesktopPosition(target.RequestedPosition.X - primary.X,
                        target.RequestedPosition.Y - primary.Y),
                    target.EffectiveResolution,
                    target.EffectiveRefreshRate,
                    target.EffectiveOrientation)).ToArray(), now, now);

            var known = current.KnownDisplays.Select(item => item.Display).ToArray();
            if (profile.Displays.Any(target => known.All(item => item.Id != target.DisplayId)))
                return Finish(transactionId, BeforeMutation(ProfileApplyStatus.Unavailable,
                    ["One or more active displays no longer has a trusted persistent identity."]));

            transitions.BeginProfileTransition();
            try
            {
                _logger.LogInformation("LAYOUT txn={TransactionId} preflight succeeded; native transaction starting.",
                    transactionId);
                _logger.LogInformation("LAYOUT txn={TransactionId} candidate topology: {CandidateTopology}",
                    transactionId, FormatCandidate(profile.Displays));
                var result = await applier.ApplyAsync(profile, known,
                    new DisplayProfileApplyContext(transactionId), cancellationToken);
                return Finish(transactionId, result);
            }
            finally { transitions.BeginPostApplyConvergence(); }
        }
        finally { _gate.Release(); }
    }

    private DisplayLayoutResult Finish(string transactionId, ProfileApplyResult result)
    {
        _logger.Log(result.Status == ProfileApplyStatus.RollbackFailed ? LogLevel.Critical
                : result.Succeeded ? LogLevel.Information : LogLevel.Warning,
            "LAYOUT txn={TransactionId} outcome={Outcome}; nativeMutationAttempted={NativeMutationAttempted}; rollbackAttempted={RollbackAttempted}; rollbackSucceeded={RollbackSucceeded}; finalTopologyVerified={FinalTopologyVerified}.",
            transactionId, result.Status, result.NativeMutationAttempted, result.RollbackAttempted,
            result.RollbackSucceeded, result.FinalTopologyVerified);
        return new(result);
    }

    private static IReadOnlyList<string> ValidateRequest(DisplayLayoutRequest request)
    {
        var errors = new List<string>();
        if (request.Displays.Count == 0) errors.Add("The layout contains no displays.");
        if (request.Displays.Select(target => target.DisplayId).Distinct().Count() != request.Displays.Count)
            errors.Add("The layout contains duplicate display identities.");
        if (request.Displays.Count(target => target.Primary) != 1)
            errors.Add("The layout must retain exactly one primary display.");
        if (request.Displays.Any(target => target.DisplayId.Value == Guid.Empty))
            errors.Add("Every display must have a trusted persistent identity.");
        if (DisplayLayoutGeometry.HasOverlaps(request.Displays.Select(ToRectangle)))
            errors.Add("Displays cannot overlap.");
        else if (!DisplayLayoutGeometry.IsContiguous(request.Displays.Select(ToRectangle)))
            errors.Add("Every display must touch the rest of the desktop.");
        return errors;
    }

    private static DisplayLayoutRequest CanonicalizeNearAdjacentEdges(DisplayLayoutRequest request,
        int threshold)
    {
        if (request.Displays.Count < 2) return request;
        var targets = request.Displays.ToArray();
        var anchor = Array.FindIndex(targets, target => target.Primary);
        for (var offset = 1; offset < targets.Length; offset++)
        {
            var index = (Math.Max(anchor, 0) + offset) % targets.Length;
            var target = targets[index];
            var rectangle = ToRectangle(target);
            var others = targets.Where((_, candidate) => candidate != index).Select(ToRectangle);
            var position = DisplayLayoutGeometry.SnapAdjacentEdge(rectangle, others, threshold);
            targets[index] = target with { RequestedPosition = position };
        }
        return new(targets);
    }

    private static DisplayLayoutRectangle ToRectangle(DisplayLayoutTarget target)
    {
        var size = DisplayLayoutGeometry.LogicalSize(target.EffectiveResolution, target.EffectiveOrientation);
        return new(target.DisplayId, target.RequestedPosition.X, target.RequestedPosition.Y,
            size.Width, size.Height);
    }

    private static (IReadOnlyList<DisplayLayoutTarget>? Targets, ProfileApplyStatus Status, string? Error)
        ResolveFreshTargets(IReadOnlyList<DisplayEntry> active)
    {
        var targets = new List<DisplayLayoutTarget>();
        foreach (var entry in active)
        {
            if (entry.Identity is not { Id: { } id, Result: IdentityResult.New or IdentityResult.Matched,
                    Confidence: IdentityConfidence.Strong or IdentityConfidence.Exact })
                return (null, entry.Identity?.Result == IdentityResult.Ambiguous
                        ? ProfileApplyStatus.Ambiguous : ProfileApplyStatus.Unavailable,
                    $"Active display '{entry.Display.Name}' does not have a unique trusted persistent identity.");
            targets.Add(new(id, entry.Display.IsPrimary, entry.Display.IsPrimary,
                entry.Display.Position, entry.Display.Position,
                entry.Display.Resolution, entry.Display.RefreshRate, entry.Display.Orientation)
            {
                RouteFingerprint = DisplayRouteFingerprint.Create(entry.ConnectionEvidence)
            });
        }
        return (targets, ProfileApplyStatus.Applied, null);
    }

    private static string? Difference(IReadOnlyList<DisplayLayoutTarget> expected,
        IReadOnlyList<DisplayLayoutTarget> actual)
    {
        if (expected.Count != actual.Count) return "The active display count changed.";
        foreach (var target in expected)
        {
            var current = actual.SingleOrDefault(item => item.DisplayId == target.DisplayId);
            if (current is null) return $"Display {target.DisplayId} is no longer active.";
            if (current.Primary != target.OriginalPrimary || current.OriginalPosition != target.OriginalPosition
                || current.Resolution != target.Resolution || current.RefreshRate != target.RefreshRate
                || current.Orientation != target.Orientation
                || target.RouteFingerprint is not null
                && !string.Equals(target.RouteFingerprint, current.RouteFingerprint,
                    StringComparison.OrdinalIgnoreCase))
                return $"Display {target.DisplayId} changed mode, position, orientation, or primary state.";
        }
        return null;
    }

    private static ProfileApplyResult BeforeMutation(ProfileApplyStatus status,
        IReadOnlyList<string> diagnostics) => new(status,
        ["No native mutation was attempted by DisplayCore.", .. diagnostics]);

    private static string FormatCandidate(IEnumerable<DisplayProfileTarget> targets) => string.Join("; ",
        targets.Select(target =>
            $"{target.DisplayId}=({target.Position.X},{target.Position.Y},{target.Resolution.Width}x{target.Resolution.Height},primary={target.Primary})"));
}

public readonly record struct DisplayLayoutRectangle(DisplayIdentity DisplayId,
    int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
}

/// <summary>
/// Maps signed native desktop coordinates into a bounded preview viewport without
/// changing the candidate topology. A preferred scale keeps active drags stable;
/// it is reduced only when the expanded topology can no longer fit.
/// </summary>
public readonly record struct DisplayTopologyViewportTransform(
    double Scale, double OriginX, double OriginY)
{
    public static DisplayTopologyViewportTransform Create(
        IEnumerable<DisplayLayoutRectangle> rectangles,
        double viewportWidth,
        double viewportHeight,
        double outerMargin,
        double? preferredScale = null)
    {
        var items = rectangles.ToArray();
        if (items.Length == 0) return new(1, outerMargin, outerMargin);
        if (!double.IsFinite(viewportWidth) || viewportWidth <= 0)
            throw new ArgumentOutOfRangeException(nameof(viewportWidth));
        if (!double.IsFinite(viewportHeight) || viewportHeight <= 0)
            throw new ArgumentOutOfRangeException(nameof(viewportHeight));
        if (!double.IsFinite(outerMargin) || outerMargin < 0)
            throw new ArgumentOutOfRangeException(nameof(outerMargin));

        var minX = items.Min(item => (double)item.X);
        var minY = items.Min(item => (double)item.Y);
        var maxX = items.Max(item => (double)item.Right);
        var maxY = items.Max(item => (double)item.Bottom);
        var topologyWidth = Math.Max(1, maxX - minX);
        var topologyHeight = Math.Max(1, maxY - minY);
        var contentWidth = Math.Max(1, viewportWidth - outerMargin * 2);
        var contentHeight = Math.Max(1, viewportHeight - outerMargin * 2);
        var fitScale = Math.Min(contentWidth / topologyWidth, contentHeight / topologyHeight);
        var scale = preferredScale is > 0 and var requested && double.IsFinite(requested)
            ? Math.Min(requested, fitScale)
            : fitScale;
        scale = Math.Max(scale, 0.000001);

        var originX = outerMargin + (contentWidth - topologyWidth * scale) / 2 - minX * scale;
        var originY = outerMargin + (contentHeight - topologyHeight * scale) / 2 - minY * scale;
        return new(scale, originX, originY);
    }

    public (double X, double Y) ToPreview(DesktopPosition position) =>
        (OriginX + position.X * Scale, OriginY + position.Y * Scale);
}

public static class DisplayLayoutGeometry
{
    public static bool TryReflowInsertion(
        DisplayIdentity movingId,
        DesktopPosition dragOrigin,
        DesktopPosition candidatePosition,
        IEnumerable<DisplayLayoutRectangle> baseline,
        out IReadOnlyDictionary<DisplayIdentity, DesktopPosition> positions)
    {
        var items = baseline.ToArray();
        positions = new Dictionary<DisplayIdentity, DesktopPosition>();
        var moving = items.SingleOrDefault(item => item.DisplayId == movingId);
        if (moving.DisplayId != movingId || items.Length < 2) return false;

        var horizontal = Math.Abs((long)candidatePosition.X - dragOrigin.X)
            >= Math.Abs((long)candidatePosition.Y - dragOrigin.Y);
        var originalOrder = OrderForAxis(items, horizontal).ToArray();
        var originalIndex = Array.FindIndex(originalOrder, item => item.DisplayId == movingId);
        var candidate = moving with { X = candidatePosition.X, Y = candidatePosition.Y };
        var others = items.Where(item => item.DisplayId != movingId).ToArray();
        var candidateCenter = AxisCenter(candidate, horizontal);
        var insertionIndex = others.Count(item => AxisCenter(item, horizontal) < candidateCenter);
        if (insertionIndex == originalIndex) return false;

        var reordered = OrderForAxis(others, horizontal).ToList();
        reordered.Insert(insertionIndex, candidate);
        var cursor = horizontal ? items.Min(item => item.X) : items.Min(item => item.Y);
        var result = new List<DisplayLayoutRectangle>(items.Length);
        foreach (var item in reordered)
        {
            var placed = horizontal
                ? item with { X = cursor, Y = item.DisplayId == movingId ? candidatePosition.Y : item.Y }
                : item with { X = item.DisplayId == movingId ? candidatePosition.X : item.X, Y = cursor };
            result.Add(placed);
            cursor += horizontal ? item.Width : item.Height;
        }

        if (HasOverlaps(result) || !IsContiguous(result)) return false;
        positions = result.ToDictionary(item => item.DisplayId,
            item => new DesktopPosition(item.X, item.Y));
        return true;
    }

    private static IOrderedEnumerable<DisplayLayoutRectangle> OrderForAxis(
        IEnumerable<DisplayLayoutRectangle> rectangles, bool horizontal) => horizontal
        ? rectangles.OrderBy(item => item.X).ThenBy(item => item.Y).ThenBy(item => item.DisplayId.Value)
        : rectangles.OrderBy(item => item.Y).ThenBy(item => item.X).ThenBy(item => item.DisplayId.Value);

    private static double AxisCenter(DisplayLayoutRectangle rectangle, bool horizontal) => horizontal
        ? rectangle.X + rectangle.Width / 2d
        : rectangle.Y + rectangle.Height / 2d;

    public static DesktopPosition ApplyUiDelta(DesktopPosition origin,
        double deltaX, double deltaY, double uiUnitsPerDesktopPixel)
    {
        if (!double.IsFinite(uiUnitsPerDesktopPixel) || uiUnitsPerDesktopPixel <= 0)
            throw new ArgumentOutOfRangeException(nameof(uiUnitsPerDesktopPixel));
        return new(origin.X + (int)Math.Round(deltaX / uiUnitsPerDesktopPixel),
            origin.Y + (int)Math.Round(deltaY / uiUnitsPerDesktopPixel));
    }

    public static (int Width, int Height) LogicalSize(DisplayResolution resolution,
        DisplayOrientation orientation)
    {
        var width = checked((int)Math.Max(1u, resolution.Width));
        var height = checked((int)Math.Max(1u, resolution.Height));
        return orientation is DisplayOrientation.Portrait or DisplayOrientation.PortraitFlipped
            ? (Math.Min(width, height), Math.Max(width, height))
            : (Math.Max(width, height), Math.Min(width, height));
    }

    public static bool HasOverlaps(IEnumerable<DisplayLayoutRectangle> rectangles)
    {
        var items = rectangles.ToArray();
        for (var left = 0; left < items.Length; left++)
        for (var right = left + 1; right < items.Length; right++)
            if (items[left].X < items[right].Right && items[left].Right > items[right].X
                && items[left].Y < items[right].Bottom && items[left].Bottom > items[right].Y)
                return true;
        return false;
    }

    public static bool IsContiguous(IEnumerable<DisplayLayoutRectangle> rectangles)
    {
        var items = rectangles.ToArray();
        if (items.Length <= 1) return items.Length == 1;
        var reached = new HashSet<int> { 0 };
        var queue = new Queue<int>();
        queue.Enqueue(0);
        while (queue.TryDequeue(out var current))
        {
            for (var candidate = 0; candidate < items.Length; candidate++)
            {
                if (reached.Contains(candidate) || !Touches(items[current], items[candidate])) continue;
                reached.Add(candidate);
                queue.Enqueue(candidate);
            }
        }
        return reached.Count == items.Length;
    }

    public static DesktopPosition Snap(DisplayLayoutRectangle moving,
        IEnumerable<DisplayLayoutRectangle> others, int threshold)
    {
        var x = moving.X;
        var y = moving.Y;
        var bestX = threshold + 1;
        var bestY = threshold + 1;
        foreach (var other in others)
        {
            foreach (var candidate in new[] { other.X, other.Right, other.X - moving.Width, other.Right - moving.Width })
            {
                var distance = Math.Abs(candidate - moving.X);
                if (distance <= threshold && distance < bestX) { x = candidate; bestX = distance; }
            }
            foreach (var candidate in new[] { other.Y, other.Bottom, other.Y - moving.Height, other.Bottom - moving.Height })
            {
                var distance = Math.Abs(candidate - moving.Y);
                if (distance <= threshold && distance < bestY) { y = candidate; bestY = distance; }
            }
        }
        return new(x, y);
    }

    public static DesktopPosition SnapAdjacentEdge(DisplayLayoutRectangle moving,
        IEnumerable<DisplayLayoutRectangle> others, int threshold)
    {
        var bestDistance = threshold + 1;
        var position = new DesktopPosition(moving.X, moving.Y);
        foreach (var other in others)
        {
            var verticalOverlap = Math.Min(moving.Bottom, other.Bottom) - Math.Max(moving.Y, other.Y);
            if (verticalOverlap > 0)
            {
                foreach (var x in new[] { other.X - moving.Width, other.Right })
                {
                    var distance = Math.Abs(x - moving.X);
                    if (distance <= threshold && distance < bestDistance)
                    {
                        position = new(x, moving.Y);
                        bestDistance = distance;
                    }
                }
            }
            var horizontalOverlap = Math.Min(moving.Right, other.Right) - Math.Max(moving.X, other.X);
            if (horizontalOverlap <= 0) continue;
            foreach (var y in new[] { other.Y - moving.Height, other.Bottom })
            {
                var distance = Math.Abs(y - moving.Y);
                if (distance <= threshold && distance < bestDistance)
                {
                    position = new(moving.X, y);
                    bestDistance = distance;
                }
            }
        }
        return position;
    }

    private static bool Touches(DisplayLayoutRectangle left, DisplayLayoutRectangle right)
    {
        var verticalEdge = (left.Right == right.X || right.Right == left.X)
            && Math.Min(left.Bottom, right.Bottom) > Math.Max(left.Y, right.Y);
        var horizontalEdge = (left.Bottom == right.Y || right.Bottom == left.Y)
            && Math.Min(left.Right, right.Right) > Math.Max(left.X, right.X);
        return verticalEdge || horizontalEdge;
    }
}

/// <summary>Framework-independent pointer state for one local layout drag.</summary>
public sealed class DisplayLayoutDragSession
{
    private const double StartThreshold = 3;
    public bool IsActive { get; private set; }
    public bool HasMoved { get; private set; }
    public DisplayIdentity DisplayId { get; private set; }
    public DesktopPosition Origin { get; private set; }
    private double _pointerX;
    private double _pointerY;

    public void Begin(DisplayIdentity displayId, DesktopPosition origin, double pointerX, double pointerY)
    {
        DisplayId = displayId;
        Origin = origin;
        _pointerX = pointerX;
        _pointerY = pointerY;
        HasMoved = false;
        IsActive = true;
    }

    public bool TryMove(double pointerX, double pointerY, double uiUnitsPerDesktopPixel,
        out DisplayIdentity displayId, out DesktopPosition position)
    {
        displayId = DisplayId;
        position = Origin;
        if (!IsActive) return false;
        var deltaX = pointerX - _pointerX;
        var deltaY = pointerY - _pointerY;
        if (!HasMoved && Math.Abs(deltaX) + Math.Abs(deltaY) < StartThreshold) return false;
        HasMoved = true;
        position = DisplayLayoutGeometry.ApplyUiDelta(Origin, deltaX, deltaY,
            uiUnitsPerDesktopPixel);
        return true;
    }

    public bool End(out DisplayIdentity displayId, out DesktopPosition origin, out bool moved)
    {
        displayId = DisplayId;
        origin = Origin;
        moved = HasMoved;
        if (!IsActive) return false;
        IsActive = false;
        HasMoved = false;
        return true;
    }

    public bool Cancel(out DisplayIdentity displayId, out DesktopPosition origin)
    {
        displayId = DisplayId;
        origin = Origin;
        if (!IsActive) return false;
        IsActive = false;
        HasMoved = false;
        return true;
    }
}
