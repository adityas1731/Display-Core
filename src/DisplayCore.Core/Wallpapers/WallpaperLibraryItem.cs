namespace DisplayCore.Core.Wallpapers;

public enum WallpaperOrientation { Landscape, Portrait, Square }

public sealed record WallpaperLibraryItem(Guid Id, string Path, string FileName,
    uint Width, uint Height, DateTimeOffset ImportedAt)
{
    public WallpaperOrientation Orientation => Width == Height ? WallpaperOrientation.Square
        : Width > Height ? WallpaperOrientation.Landscape : WallpaperOrientation.Portrait;
}
