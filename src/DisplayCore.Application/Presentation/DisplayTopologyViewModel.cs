using DisplayCore.Application.Displays;
using DisplayCore.Core.Displays;

namespace DisplayCore.Application.Presentation;

public sealed record DisplayPresentation(
    DisplayIdentity? Identity,
    string Name,
    bool IsActive,
    bool IsPrimary,
    DisplayResolution Resolution,
    RefreshRate RefreshRate,
    DesktopPosition Position,
    DisplayOrientation Orientation,
    DisplayConnection Connection,
    string? WallpaperFileName,
    string? WallpaperState)
{
    public int DisplayNumber { get; init; }
    public string DetectedName { get; init; } = Name;
    public string? CurrentWallpaperPath { get; init; }
    public bool CurrentWallpaperAvailable { get; init; }
}

public sealed record KnownDisplayPresentation(DisplayIdentity Identity, string Name,
    bool IsAvailable, IdentityConfidence Confidence);

public sealed record DisplayDetailsPresentation(string Name, string Status, string Resolution,
    string RefreshRate, string Orientation, string Position, string Connection,
    string PersistentIdentity, string Wallpaper);

public sealed record NormalizedDisplayTile(DisplayPresentation Display,
    double X, double Y, double Width, double Height);

public sealed class DisplayTopologyViewModel
{
    private DisplayPresentation[] _discovered = [];
    private KnownDisplayPresentation[] _known = [];
    private string[] _warnings = [];
    private readonly Dictionary<DisplayIdentity, DesktopPosition> _pendingPositions = [];
    private DisplayIdentity? _pendingPrimaryIdentity;

    public DisplayIdentity? SelectedIdentity { get; private set; }
    public int Revision { get; private set; }
    public DisplayIdentity? PendingPrimaryIdentity => _pendingPrimaryIdentity;
    public bool HasPendingChanges => _pendingPositions.Count > 0 || _pendingPrimaryIdentity is not null;
    public bool CanApplyPendingLayout => HasPendingChanges && Displays.All(display => display.Identity is not null)
        && IsPendingLayoutValid;
    public bool ExposePendingLayoutEditing => _discovered.Length > 0;
    public bool IsPendingLayoutValid => !DisplayLayoutGeometry.HasOverlaps(LayoutRectangles(Displays))
        && DisplayLayoutGeometry.IsContiguous(LayoutRectangles(Displays));
    public IReadOnlyList<string> Warnings => Array.AsReadOnly(_warnings);
    public IReadOnlyList<KnownDisplayPresentation> KnownDisplays => Array.AsReadOnly(_known);
    public IReadOnlyList<DisplayPresentation> DiscoveredDisplays => Array.AsReadOnly(_discovered);

    public IReadOnlyList<DisplayPresentation> Displays => _discovered
        .Select(display => display.Identity is { } id && _pendingPositions.TryGetValue(id, out var position)
            ? display with { Position = position }
            : display)
        .ToArray();

    public DisplayPresentation? SelectedDisplay => SelectedIdentity is { } id
        ? Displays.SingleOrDefault(display => display.Identity == id)
        : null;
    public DisplayDetailsPresentation? SelectedDetails => SelectedDisplay is { } display
        ? ToDetails(display)
        : null;

    public bool Update(DisplaySnapshot snapshot, DisplayAliases? aliases = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var next = snapshot.Displays.Where(entry => entry.Display.IsActive).Select(ToPresentation)
            .Select(display => display with
            {
                Name = aliases?.Resolve(display.Identity, display.Name) ?? display.Name,
                DisplayNumber = aliases?.ResolveNumber(display.Identity, display.DisplayNumber) ?? display.DisplayNumber
            })
            .OrderBy(display => display.Position.X).ThenBy(display => display.Position.Y)
            .ThenBy(display => display.Identity?.Value).ToArray();
        var known = snapshot.KnownDisplays.Select(item => new KnownDisplayPresentation(item.Display.Id,
                aliases?.Resolve(item.Display.Id, item.Display.FriendlyName) ?? item.Display.FriendlyName, item.IsAvailable, item.Display.Confidence))
            .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase).ThenBy(item => item.Identity.Value).ToArray();
        var warnings = snapshot.Warnings.ToArray();
        // Wallpaper convergence intentionally moves through internal states such as
        // Settling and Candidate. Those state-only observations must update the model,
        // but must not invalidate every visual tree on Dashboard, Displays, Profiles,
        // and Wallpapers. Real topology, wallpaper path, and availability changes are
        // still material and advance the revision normally.
        var presentationChanged = !MateriallyEquivalent(_discovered, next) || !_known.SequenceEqual(known);
        var observationChanged = !_discovered.SequenceEqual(next);
        var warningsChanged = !_warnings.SequenceEqual(warnings);
        if (!presentationChanged && !warningsChanged && !observationChanged)
            return false;

        _warnings = warnings;
        if (!presentationChanged)
        {
            if (observationChanged) _discovered = next;
            return false;
        }

        var previousSelection = SelectedIdentity;
        _discovered = next;
        _known = known;
        _pendingPositions.Clear();
        _pendingPrimaryIdentity = null;
        SelectedIdentity = previousSelection is { } selected
            && next.Any(display => display.Identity == selected)
                ? selected
                : next.FirstOrDefault(display => display.IsPrimary && display.Identity is not null)?.Identity
                    ?? next.FirstOrDefault(display => display.Identity is not null)?.Identity;
        Revision++;
        return true;
    }

    private static bool MateriallyEquivalent(IReadOnlyList<DisplayPresentation> current,
        IReadOnlyList<DisplayPresentation> next)
    {
        if (current.Count != next.Count) return false;
        for (var index = 0; index < current.Count; index++)
        {
            var left = current[index];
            var right = next[index];
            if (left.Identity != right.Identity
                || left.DisplayNumber != right.DisplayNumber
                || left.Name != right.Name
                || left.IsActive != right.IsActive
                || left.IsPrimary != right.IsPrimary
                || left.Resolution != right.Resolution
                || left.RefreshRate != right.RefreshRate
                || left.Position != right.Position
                || left.Orientation != right.Orientation
                || left.Connection != right.Connection
                || left.WallpaperFileName != right.WallpaperFileName
                || left.DetectedName != right.DetectedName
                || !string.Equals(left.CurrentWallpaperPath, right.CurrentWallpaperPath,
                    StringComparison.OrdinalIgnoreCase)
                || left.CurrentWallpaperAvailable != right.CurrentWallpaperAvailable)
                return false;
        }
        return true;
    }

    public bool Select(DisplayIdentity identity)
    {
        if (!_discovered.Any(display => display.Identity == identity) || SelectedIdentity == identity) return false;
        SelectedIdentity = identity;
        return true;
    }

    public bool MovePending(DisplayIdentity identity, DesktopPosition position)
    {
        var display = _discovered.SingleOrDefault(item => item.Identity == identity);
        if (display is null) return false;
        if (position == display.Position) _pendingPositions.Remove(identity);
        else _pendingPositions[identity] = position;
        return true;
    }

    public void SetPendingPositions(IReadOnlyDictionary<DisplayIdentity, DesktopPosition> positions)
    {
        ArgumentNullException.ThrowIfNull(positions);
        foreach (var display in _discovered)
        {
            if (display.Identity is not { } identity || !positions.TryGetValue(identity, out var position))
                continue;
            if (position == display.Position) _pendingPositions.Remove(identity);
            else _pendingPositions[identity] = position;
        }
    }

    public bool SetPendingPrimary(DisplayIdentity identity)
    {
        var display = _discovered.SingleOrDefault(item => item.Identity == identity);
        if (display is null) return false;
        DisplayIdentity? next = display.IsPrimary ? null : identity;
        if (_pendingPrimaryIdentity == next) return false;
        _pendingPrimaryIdentity = next;
        return true;
    }

    public bool CancelPending()
    {
        if (_pendingPositions.Count == 0 && _pendingPrimaryIdentity is null) return false;
        _pendingPositions.Clear();
        _pendingPrimaryIdentity = null;
        return true;
    }

    public bool CompletePendingMove(DisplayIdentity identity, DesktopPosition previousPosition)
    {
        if (IsPendingLayoutValid) return true;
        MovePending(identity, previousPosition);
        return false;
    }

    public DisplayLayoutRequest CreateLayoutRequest()
    {
        if (!CanApplyPendingLayout)
            throw new InvalidOperationException("The pending display layout is not valid and ready to apply.");
        return new(_discovered.Select(display =>
        {
            if (display.Identity is not { } id)
                throw new InvalidOperationException("Every display must have a trusted persistent identity.");
            var requested = _pendingPositions.TryGetValue(id, out var position) ? position : display.Position;
            var primary = _pendingPrimaryIdentity is { } pendingPrimary
                ? id == pendingPrimary
                : display.IsPrimary;
            return new DisplayLayoutTarget(id, display.IsPrimary, primary, display.Position, requested,
                display.Resolution, display.RefreshRate, display.Orientation);
        }).ToArray());
    }

    private static IEnumerable<DisplayLayoutRectangle> LayoutRectangles(IEnumerable<DisplayPresentation> displays) =>
        displays.Where(display => display.Identity is not null).Select(display =>
        {
            var size = DisplayLayoutGeometry.LogicalSize(display.Resolution, display.Orientation);
            return new DisplayLayoutRectangle(display.Identity!.Value, display.Position.X, display.Position.Y,
                size.Width, size.Height);
        });

    public IReadOnlyList<NormalizedDisplayTile> Normalize() => Normalize(Displays);

    public double DesktopExtent() => DesktopExtent(Displays);

    public static double DesktopExtent(IEnumerable<DisplayPresentation> displays)
    {
        var active = displays.Where(display => display.IsActive).ToArray();
        if (active.Length == 0) return 1;
        var bounds = active.Select(display => (Display: display, Size: LogicalSize(display))).ToArray();
        var width = bounds.Max(item => (double)item.Display.Position.X + item.Size.Width)
            - bounds.Min(item => (double)item.Display.Position.X);
        var height = bounds.Max(item => (double)item.Display.Position.Y + item.Size.Height)
            - bounds.Min(item => (double)item.Display.Position.Y);
        return Math.Max(1, Math.Max(width, height));
    }

    public static IReadOnlyList<NormalizedDisplayTile> Normalize(IEnumerable<DisplayPresentation> displays)
    {
        var active = displays.Where(display => display.IsActive).ToArray();
        if (active.Length == 0) return [];
        var bounds = active.Select(display => (Display: display, Size: LogicalSize(display))).ToArray();
        var minX = bounds.Min(item => (double)item.Display.Position.X);
        var minY = bounds.Min(item => (double)item.Display.Position.Y);
        var maxX = bounds.Max(item => (double)item.Display.Position.X + item.Size.Width);
        var maxY = bounds.Max(item => (double)item.Display.Position.Y + item.Size.Height);
        var width = Math.Max(1, maxX - minX);
        var height = Math.Max(1, maxY - minY);
        var extent = Math.Max(width, height);
        return bounds.Select(item => new NormalizedDisplayTile(item.Display,
                (item.Display.Position.X - minX) / extent,
                (item.Display.Position.Y - minY) / extent,
                item.Size.Width / extent,
                item.Size.Height / extent))
            .ToArray();
    }

    public static (double Width, double Height) LogicalSize(DisplayPresentation display)
    {
        var width = Math.Max(1u, display.Resolution.Width);
        var height = Math.Max(1u, display.Resolution.Height);
        var portrait = display.Orientation is DisplayOrientation.Portrait or DisplayOrientation.PortraitFlipped;
        return portrait ? (Math.Min(width, height), Math.Max(width, height))
            : (Math.Max(width, height), Math.Min(width, height));
    }

    private static DisplayPresentation ToPresentation(DisplayEntry entry)
    {
        var wallpaper = entry.Wallpaper;
        var path = wallpaper?.CurrentPath ?? wallpaper?.Saved?.Path;
        return new(entry.Identity?.Id, entry.Display.Name, entry.Display.IsActive, entry.Display.IsPrimary,
            entry.Display.Resolution, entry.Display.RefreshRate, entry.Display.Position, entry.Display.Orientation,
            entry.Display.Connection, string.IsNullOrWhiteSpace(path) ? null : Path.GetFileName(path),
            wallpaper?.RestoreState.ToString())
        {
            // Current Windows presentation number only; persistent identity remains the interaction key.
            DisplayNumber = entry.Display.EnumerationId,
            CurrentWallpaperPath = wallpaper?.CurrentPath,
            CurrentWallpaperAvailable = !string.IsNullOrWhiteSpace(wallpaper?.CurrentPath)
                && File.Exists(wallpaper.CurrentPath)
        };
    }

    private static DisplayDetailsPresentation ToDetails(DisplayPresentation display) => new(
        display.Name,
        display.IsPrimary ? "Active · Primary" : display.IsActive ? "Active" : "Inactive",
        $"{display.Resolution.Width} × {display.Resolution.Height}",
        display.RefreshRate.Hertz is { } hertz ? $"{hertz:0.##} Hz" : "Unavailable",
        display.Orientation switch
        {
            DisplayOrientation.LandscapeFlipped => "Landscape (flipped)",
            DisplayOrientation.PortraitFlipped => "Portrait (flipped)",
            _ => display.Orientation.ToString()
        },
        $"{display.Position.X}, {display.Position.Y}",
        display.Connection switch
        {
            DisplayConnection.IndirectWired => "Indirect wired",
            DisplayConnection.IndirectVirtual => "Indirect virtual",
            DisplayConnection.Internal => "Internal display",
            DisplayConnection.Unknown => "Unknown",
            _ => display.Connection.ToString()
        },
        display.Identity?.ToString() ?? "Identity unavailable",
        $"{display.WallpaperFileName ?? "No confirmed image"} · {display.WallpaperState ?? "Unavailable"}");
}
