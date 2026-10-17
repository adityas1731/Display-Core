using Windows.UI.ViewManagement;

namespace DisplayCore.Platform.Windows.Remote;

public static class WindowsRemoteAppearance
{
    // Read on demand so an accent change also reaches tray-hosted remote pages.
    public static string GetAccentColor()
    {
        var color = new UISettings().GetColorValue(UIColorType.Accent);
        return $"#{color.R:X2}{color.G:X2}{color.B:X2}";
    }
}
