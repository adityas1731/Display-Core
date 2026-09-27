using Windows.System;
using Windows.Storage;
using DisplayCore.Platform.Windows.Diagnostics;

namespace DisplayCore.Platform.Windows;

public static class WindowsShell
{
    public static Uri DisplaySettingsUri { get; } = new("ms-settings:display");
    public static Uri AdvancedDisplaySettingsUri { get; } = new("ms-settings:display-advanced");
    public static Uri NightLightSettingsUri { get; } = new("ms-settings:nightlight");
    public const string ColorManagementCanonicalName = "Microsoft.ColorManagement";
    public const string DisplayCalibrationExecutable = "dccw.exe";
    public static Uri WallpaperSettingsUri { get; } = new("ms-settings:personalization-background");
    public static async Task OpenDisplaySettingsAsync()
    { if (!await Launcher.LaunchUriAsync(DisplaySettingsUri)) throw new IOException("Windows Settings could not be opened."); }
    public static async Task OpenAdvancedDisplaySettingsAsync()
    { if (!await Launcher.LaunchUriAsync(AdvancedDisplaySettingsUri)) throw new IOException("Advanced Display Settings could not be opened."); }
    public static async Task OpenNightLightSettingsAsync()
    { if (!await Launcher.LaunchUriAsync(NightLightSettingsUri)) throw new IOException("Night light Settings could not be opened."); }
    public static async Task OpenHdrSettingsAsync()
    { if (!await Launcher.LaunchUriAsync(AdvancedDisplaySettingsUri)) throw new IOException("HDR Settings could not be opened."); }
    public static Task OpenColorManagementAsync()
    {
        var start = new System.Diagnostics.ProcessStartInfo("control.exe",
            $"/name {ColorManagementCanonicalName}") { UseShellExecute = true };
        if (System.Diagnostics.Process.Start(start) is null)
            throw new IOException("Color Management could not be opened.");
        return Task.CompletedTask;
    }
    public static Task OpenDisplayCalibrationAsync()
    {
        var start = new System.Diagnostics.ProcessStartInfo(DisplayCalibrationExecutable)
            { UseShellExecute = true };
        if (System.Diagnostics.Process.Start(start) is null)
            throw new IOException("Display Color Calibration could not be opened.");
        return Task.CompletedTask;
    }
    public static async Task OpenWallpaperSettingsAsync()
    { if (!await Launcher.LaunchUriAsync(WallpaperSettingsUri)) throw new IOException("Windows wallpaper settings could not be opened."); }
    public static async Task OpenLogsAsync()
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DisplayCore", "logs");
        if (!Directory.Exists(path)) throw new IOException("No log directory is available yet.");
        if (!await Launcher.LaunchFolderAsync(await StorageFolder.GetFolderFromPathAsync(path))) throw new IOException("The logs location could not be opened.");
    }
}
