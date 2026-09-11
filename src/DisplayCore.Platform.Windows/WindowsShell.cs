using Windows.System;
using Windows.Storage;
using DisplayCore.Platform.Windows.Diagnostics;

namespace DisplayCore.Platform.Windows;

public static class WindowsShell
{
    public static async Task OpenDisplaySettingsAsync()
    { if (!await Launcher.LaunchUriAsync(new Uri("ms-settings:display"))) throw new IOException("Windows Settings could not be opened."); }
    public static async Task OpenLogsAsync()
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DisplayCore", "logs");
        if (!Directory.Exists(path)) throw new IOException("No log directory is available yet.");
        if (!await Launcher.LaunchFolderAsync(await StorageFolder.GetFolderFromPathAsync(path))) throw new IOException("The logs location could not be opened.");
    }
}
