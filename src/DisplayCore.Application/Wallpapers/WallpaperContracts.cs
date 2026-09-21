using DisplayCore.Application.Displays;
using DisplayCore.Core.Displays;
using DisplayCore.Core.Wallpapers;

namespace DisplayCore.Application.Wallpapers;

public enum WallpaperReadState { Image, NoImage, Unmapped, Transient, Unavailable }
public enum WallpaperDesktopState { Picture, Slideshow, Spotlight, SolidColor, Span, Disabled, RemoteSession, Unknown }
public enum WallpaperRestoreState
{
    Settling, Ineligible, Unavailable, ExternallyManaged, Candidate, Captured, Current, Pending, Restored, Blocked, NoImage,
    Preserved
}

// EnumerationId correlates entries within this single snapshot only. It is never a persisted key or an apply target.
public sealed record WallpaperObservation(int EnumerationId, WallpaperReadState State, string? Path,
    string MappingEvidence, string? Warning = null, string? MonitorId = null);
public sealed record WallpaperInspection(IReadOnlyList<WallpaperObservation> Observations,
    string Position, bool CanManage, string? Warning = null,
    WallpaperDesktopState DesktopState = WallpaperDesktopState.Picture);
public sealed record KnownWallpaperState(string? CurrentPath, WallpaperAssignment? Saved,
    string MappingEvidence, bool Eligible, WallpaperRestoreState RestoreState, string? Warning,
    WallpaperDesktopState DesktopState = WallpaperDesktopState.Picture);

public sealed record WallpaperDecision(
    DateTimeOffset Timestamp,
    DisplayIdentity? DisplayId,
    string? FriendlyName,
    string? IdentityConfidence,
    string Topology,
    string? WallpaperMonitorId,
    string? MappingEvidence,
    string? CurrentPath,
    string? SavedPath,
    WallpaperRestoreState? State,
    string Action,
    string Reason,
    bool TopologyProtectionActive,
    int RestoreAttempts);

public interface IWallpaperDecisionSink
{
    void Write(WallpaperDecision decision);
}

public interface IWallpaperProvider
{
    Task<WallpaperInspection> InspectAsync(IReadOnlyList<DisplayEntry> displays, CancellationToken cancellationToken = default);
    // This is the sole wallpaper mutation boundary. Implementations must revalidate identity and mapping
    // immediately before writing, verify native readback, and never apply to a null/global target.
    // Startup, discovery, profile transitions, and reconciliation must remain inspection-only.
    Task ApplyExplicitAsync(DisplayEntry display, string path, CancellationToken cancellationToken = default);
    bool FileExists(string path);
}

public interface IWallpaperStore
{
    Task<IWallpaperStoreSession> OpenAsync(CancellationToken cancellationToken = default);
}
public interface IWallpaperStoreSession : IAsyncDisposable
{
    IReadOnlyList<WallpaperAssignment> Assignments { get; }
    Task SaveAsync(IReadOnlyList<WallpaperAssignment> assignments, CancellationToken cancellationToken = default);
}
public class WallpaperException(string message, Exception? innerException = null) : Exception(message, innerException);
public sealed class WallpaperModeException(WallpaperDesktopState desktopState, string message)
    : WallpaperException(message)
{
    public WallpaperDesktopState DesktopState { get; } = desktopState;
}
public sealed class WallpaperTransientException(string message, Exception? innerException = null)
    : WallpaperException(message, innerException);
