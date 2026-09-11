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

    public DisplayIdentity? SelectedIdentity { get; private set; }
    public int Revision { get; private set; }
    public bool HasPendingChanges => _pendingPositions.Count > 0;
    public bool CanApplyPendingLayout => false;
    public bool ExposePendingLayoutEditing => CanApplyPendingLayout;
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
            .Select(display => display with { Name = aliases?.Resolve(display.Identity, display.Name) ?? display.Name })
            .OrderBy(display => display.Position.X).ThenBy(display => display.Position.Y)
            .ThenBy(display => display.Identity?.Value).ToArray();
        var known = snapshot.KnownDisplays.Select(item => new KnownDisplayPresentation(item.Display.Id,
                aliases?.Resolve(item.Display.Id, item.Display.FriendlyName) ?? item.Display.FriendlyName, item.IsAvailable, item.Display.Confidence))
            .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase).ThenBy(item => item.Identity.Value).ToArray();
        var warnings = snapshot.Warnings.ToArray();
        var presentationChanged = !_discovered.SequenceEqual(next) || !_known.SequenceEqual(known);
        var warningsChanged = !_warnings.SequenceEqual(warnings);
        if (!presentationChanged && !warningsChanged)
            return false;

        _warnings = warnings;
        if (!presentationChanged) return false;

        var previousSelection = SelectedIdentity;
        _discovered = next;
        _known = known;
        _pendingPositions.Clear();
        SelectedIdentity = previousSelection is { } selected
            && next.Any(display => display.Identity == selected)
                ? selected
                : next.FirstOrDefault(display => display.IsPrimary && display.Identity is not null)?.Identity
                    ?? next.FirstOrDefault(display => display.Identity is not null)?.Identity;
        Revision++;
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

    public bool CancelPending()
    {
        if (_pendingPositions.Count == 0) return false;
        _pendingPositions.Clear();
        return true;
    }

    public IReadOnlyList<NormalizedDisplayTile> Normalize() => Normalize(Displays);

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

    private static (double Width, double Height) LogicalSize(DisplayPresentation display)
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
