using DisplayCore.Core.Displays;

namespace DisplayCore.Core.Wallpapers;

/// <summary>A null path records an observed choice of no image; it never means a failed query.</summary>
public sealed record WallpaperAssignment(DisplayIdentity DisplayId, string? Path,
    DateTimeOffset FirstAssigned, DateTimeOffset LastConfirmed, DateTimeOffset? LastRestored);
