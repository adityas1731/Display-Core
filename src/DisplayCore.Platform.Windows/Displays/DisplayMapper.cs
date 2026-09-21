using DisplayCore.Application.Displays;
using DisplayCore.Core.Displays;

namespace DisplayCore.Platform.Windows.Displays;

internal static class DisplayMapper
{
    internal static int WindowsDisplayNumber(string? sourceName, int fallback)
    {
        const string prefix = @"\\.\DISPLAY";
        if (!string.IsNullOrWhiteSpace(sourceName)
            && sourceName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            && int.TryParse(sourceName[prefix.Length..], out var number)
            && number > 0)
            return number;
        return fallback;
    }

    internal static DisplayOrientation Orientation(uint rotation) => rotation switch
    {
        1 => DisplayOrientation.Landscape,
        2 => DisplayOrientation.Portrait,
        3 => DisplayOrientation.LandscapeFlipped,
        4 => DisplayOrientation.PortraitFlipped,
        _ => DisplayOrientation.Unknown
    };

    internal static DisplayConnection Connection(uint technology) => technology switch
    {
        0 => DisplayConnection.Vga,
        1 or 2 or 3 or 14 => DisplayConnection.AnalogVideo,
        4 => DisplayConnection.Dvi,
        5 => DisplayConnection.Hdmi,
        6 or 11 or 13 or 0x80000000 => DisplayConnection.Internal,
        10 or 18 => DisplayConnection.DisplayPort,
        12 => DisplayConnection.Udi,
        15 => DisplayConnection.Miracast,
        16 => DisplayConnection.IndirectWired,
        17 => DisplayConnection.IndirectVirtual,
        _ => DisplayConnection.Unknown
    };

    internal static string TechnologyName(uint value) => value switch
    {
        0 => "HD15 / VGA", 1 => "S-Video", 2 => "Composite", 3 => "Component",
        4 => "DVI", 5 => "HDMI", 6 => "LVDS", 8 => "D-JPN", 9 => "SDI",
        10 => "DisplayPort external", 11 => "DisplayPort embedded", 12 => "UDI external",
        13 => "UDI embedded", 14 => "SDTV dongle", 15 => "Miracast",
        16 => "Indirect wired", 17 => "Indirect virtual", 18 => "DisplayPort USB tunnel",
        0x80000000 => "Internal", _ => "Unknown / other"
    };

    internal static CcdNative.SourceMode SourceMode(CcdNative.PathInfo path, CcdNative.ModeInfo[] modes)
    {
        var virtualMode = (path.Flags & 8) != 0;
        var index = virtualMode ? path.Source.ModeIndex >> 16 : path.Source.ModeIndex;
        if (index == (virtualMode ? 0xffffu : uint.MaxValue) || index >= modes.Length)
            throw new DisplayDiscoveryException("Windows returned an active display without a valid source mode. Refresh after the topology settles.");
        var mode = modes[index];
        if (mode.Type != 1 || mode.Id != path.Source.Id || !mode.Adapter.Equals(path.Source.Adapter)
            || mode.Source.Width == 0 || mode.Source.Height == 0)
            throw new DisplayDiscoveryException("Windows returned inconsistent display source mode data. Refresh after the topology settles.");
        return mode.Source;
    }

    internal static DetectedDisplay Map(int id, CcdNative.PathInfo path, CcdNative.SourceMode mode,
        string? friendlyName, string? devicePath, string? sourceName, DesktopGeometry? desktop = null)
    {
        // The PnP monitor hardware ID is evidence for a future identity design, not a stable ID.
        var hardwareId = devicePath?.Split('#').ElementAtOrDefault(1);
        var manufacturer = hardwareId is { Length: >= 3 } && hardwareId[..3].All(char.IsAsciiLetter)
            ? hardwareId[..3].ToUpperInvariant() : null;
        var name = !string.IsNullOrWhiteSpace(friendlyName) ? friendlyName.Trim()
            : !string.IsNullOrWhiteSpace(hardwareId) ? $"Monitor {hardwareId}"
            : !string.IsNullOrWhiteSpace(sourceName) ? $"Display {sourceName}"
            : $"Display {id}";
        var active = (path.Flags & 1) != 0;
        return new(id, name, string.IsNullOrWhiteSpace(devicePath) ? null : devicePath,
            active, active && (desktop?.IsPrimary ?? (mode.X == 0 && mode.Y == 0)),
            new(desktop?.Width ?? mode.Width, desktop?.Height ?? mode.Height), new(path.Target.RefreshRate.Numerator, path.Target.RefreshRate.Denominator),
            new(desktop?.X ?? mode.X, desktop?.Y ?? mode.Y), Orientation(path.Target.Rotation), Connection(path.Target.Technology),
            manufacturer, hardwareId);
    }
}
