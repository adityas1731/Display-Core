namespace DisplayCore.Core.Displays;

public enum DisplayOrientation { Unknown, Landscape, Portrait, LandscapeFlipped, PortraitFlipped }
public enum DisplayConnection { Unknown, Internal, Vga, Dvi, Hdmi, DisplayPort, Udi, AnalogVideo, Miracast, IndirectWired, IndirectVirtual }

public readonly record struct DisplayResolution(uint Width, uint Height);
public readonly record struct DesktopPosition(int X, int Y);

/// <summary>A rational frequency; zero numerator or denominator means unavailable.</summary>
public readonly record struct RefreshRate(uint Numerator, uint Denominator)
{
    public double? Hertz => Numerator == 0 || Denominator == 0 ? null : (double)Numerator / Denominator;
}

/// <summary>EnumerationId is local to a snapshot, not a persistent monitor identity.</summary>
public sealed record DetectedDisplay(
    int EnumerationId,
    string Name,
    string? DeviceIdentity,
    bool IsActive,
    bool IsPrimary,
    DisplayResolution Resolution,
    RefreshRate RefreshRate,
    DesktopPosition Position,
    DisplayOrientation Orientation,
    DisplayConnection Connection,
    string? ManufacturerCode,
    string? ModelCode);
