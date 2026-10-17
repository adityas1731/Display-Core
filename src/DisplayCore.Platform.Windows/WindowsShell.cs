using Windows.System;
using Windows.Storage;
using DisplayCore.Platform.Windows.Diagnostics;

namespace DisplayCore.Platform.Windows;

public static class WindowsShell
{
    public static Uri DisplaySettingsUri { get; } = new("ms-settings:display");
    public static Uri WallpaperSettingsUri { get; } = new("ms-settings:personalization-background");
    public static async Task OpenDisplaySettingsAsync()
    { if (!await Launcher.LaunchUriAsync(DisplaySettingsUri)) throw new IOException("Windows Settings could not be opened."); }
    public static async Task OpenWallpaperSettingsAsync()
    { if (!await Launcher.LaunchUriAsync(WallpaperSettingsUri)) throw new IOException("Windows wallpaper settings could not be opened."); }
    public static async Task OpenLogsAsync()
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DisplayCore", "logs");
        if (!Directory.Exists(path)) throw new IOException("No log directory is available yet.");
        if (!await Launcher.LaunchFolderAsync(await StorageFolder.GetFolderFromPathAsync(path))) throw new IOException("The logs location could not be opened.");
    }
}
