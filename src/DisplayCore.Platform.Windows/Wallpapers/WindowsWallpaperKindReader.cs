using Microsoft.Win32;

namespace DisplayCore.Platform.Windows.Wallpapers;

internal interface IWindowsWallpaperKindReader
{
    int? ReadBackgroundType();
}

/// <summary>
/// Reads the shell's per-user background-kind marker without modifying it. IDesktopWallpaper exposes slideshow
/// flags but has no Spotlight value, so this supplements COM inspection only when Windows publishes the marker.
/// Unknown or unavailable values remain conservative.
/// </summary>
internal sealed class WindowsWallpaperKindReader : IWindowsWallpaperKindReader
{
    private const string WallpapersKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Wallpapers";

    public int? ReadBackgroundType()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(WallpapersKey, writable: false);
            return key?.GetValue("BackgroundType") switch
            {
                int value => value,
                long value when value is >= int.MinValue and <= int.MaxValue => (int)value,
                _ => null
            };
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or System.Security.SecurityException
                                               or IOException)
        {
            return null;
        }
    }
}
