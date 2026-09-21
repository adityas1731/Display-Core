using System.Runtime.InteropServices;
using DisplayCore.Application.Displays;
using DisplayCore.Core.Displays;
using DisplayCore.Platform.Windows.Displays;

namespace DisplayCore.Platform.Windows.Tests;

[TestClass]
public sealed class DisplayMapperTests
{
    [DataTestMethod]
    [DataRow(@"\\.\DISPLAY1", 9, 1)]
    [DataRow(@"\\.\DISPLAY12", 9, 12)]
    [DataRow(@"\\.\display3", 9, 3)]
    [DataRow("invalid", 9, 9)]
    [DataRow(null, 9, 9)]
    public void Windows_display_number_comes_from_source_device_name(
        string? sourceName, int fallback, int expected) =>
        Assert.AreEqual(expected, DisplayMapper.WindowsDisplayNumber(sourceName, fallback));

    [DataTestMethod]
    [DataRow(1u, DisplayOrientation.Landscape)]
    [DataRow(2u, DisplayOrientation.Portrait)]
    [DataRow(3u, DisplayOrientation.LandscapeFlipped)]
    [DataRow(4u, DisplayOrientation.PortraitFlipped)]
    [DataRow(0u, DisplayOrientation.Unknown)]
    [DataRow(uint.MaxValue, DisplayOrientation.Unknown)]
    public void Rotation_maps_explicitly(uint rotation, DisplayOrientation expected)
        => Assert.AreEqual(expected, DisplayMapper.Orientation(rotation));

    [DataTestMethod]
    [DataRow(16u, DisplayConnection.IndirectWired)]
    [DataRow(17u, DisplayConnection.IndirectVirtual)]
    [DataRow(5u, DisplayConnection.Hdmi)]
    [DataRow(11u, DisplayConnection.Internal)]
    [DataRow(0x80000000u, DisplayConnection.Internal)]
    [DataRow(999u, DisplayConnection.Unknown)]
    public void Connection_preserves_indirect_and_unknown(uint native, DisplayConnection expected)
        => Assert.AreEqual(expected, DisplayMapper.Connection(native));

    [DataTestMethod]
    [DataRow(0, 0, true)]
    [DataRow(-1080, 0, false)]
    [DataRow(0, -1920, false)]
    public void Maps_desktop_pixels_without_double_rotation(int x, int y, bool primary)
    {
        var path = new CcdNative.PathInfo { Flags = 1, Target = new() { Rotation = 2, Technology = 16, RefreshRate = new() { Numerator = 60000, Denominator = 1001 } } };
        var display = DisplayMapper.Map(3, path, new() { Width = 1080, Height = 1920, X = x, Y = y },
            "  Dell  ", @"\\?\DISPLAY#DEL1234#instance", @"\\.\DISPLAY3");
        Assert.AreEqual("Dell", display.Name);
        Assert.AreEqual(new DisplayResolution(1080, 1920), display.Resolution);
        Assert.AreEqual(new DesktopPosition(x, y), display.Position);
        Assert.AreEqual(primary, display.IsPrimary);
        Assert.AreEqual("DEL", display.ManufacturerCode);
        Assert.AreEqual("DEL1234", display.ModelCode);
        Assert.AreEqual(DisplayOrientation.Portrait, display.Orientation);
        Assert.AreEqual(DisplayConnection.IndirectWired, display.Connection);
        Assert.AreEqual(60000u, display.RefreshRate.Numerator);
        Assert.AreEqual(3, display.EnumerationId);
    }

    [TestMethod]
    public void Missing_names_have_honest_fallbacks_and_inactive_is_not_primary()
    {
        var display = DisplayMapper.Map(2, default, default, "", null, @"\\.\DISPLAY2");
        Assert.AreEqual(@"Display \\.\DISPLAY2", display.Name);
        Assert.IsNull(display.DeviceIdentity);
        Assert.IsFalse(display.IsPrimary);
        Assert.AreEqual("Display 2", DisplayMapper.Map(2, default, default, null, null, null).Name);
        Assert.AreEqual("Monitor DEL1234", DisplayMapper.Map(2, default, default, "", @"\\?\DISPLAY#DEL1234#instance", null).Name);
    }

    [TestMethod]
    public void Virtual_mode_index_uses_high_word_not_clone_group()
    {
        var path = new CcdNative.PathInfo { Flags = 9, Source = new() { Id = 7, ModeIndex = (1u << 16) | 0xffff } };
        var modes = new CcdNative.ModeInfo[2];
        modes[1] = new() { Type = 1, Id = 7, Source = new() { Width = 2560, Height = 1600 } };
        Assert.AreEqual(2560u, DisplayMapper.SourceMode(path, modes).Width);
        path.Flags = 1;
        path.Source.ModeIndex = 1;
        Assert.AreEqual(1600u, DisplayMapper.SourceMode(path, modes).Height);
        modes[1].Id = 8;
        Assert.ThrowsException<DisplayDiscoveryException>(() => DisplayMapper.SourceMode(path, modes));
    }

    [TestMethod]
    public void Invalid_mode_indices_fail_with_application_error()
    {
        var path = new CcdNative.PathInfo { Source = new() { ModeIndex = uint.MaxValue } };
        Assert.ThrowsException<DisplayDiscoveryException>(() => DisplayMapper.SourceMode(path, []));
        path.Flags = 8;
        Assert.ThrowsException<DisplayDiscoveryException>(() => DisplayMapper.SourceMode(path, []));
    }

    [TestMethod]
    public void Desktop_bounds_override_rotated_driver_buffer_and_primary_heuristic()
    {
        var path = new CcdNative.PathInfo { Flags = 1, Target = new() { Rotation = 4 } };
        var display = DisplayMapper.Map(1, path, new() { Width = 1920, Height = 1080 },
            "Dell", null, null, new DesktopGeometry(2560, 0, 1080, 1920, false));
        Assert.AreEqual(new DisplayResolution(1080, 1920), display.Resolution);
        Assert.AreEqual(new DesktopPosition(2560, 0), display.Position);
        Assert.IsFalse(display.IsPrimary);
        Assert.AreEqual(DisplayOrientation.PortraitFlipped, display.Orientation);
    }

    [TestMethod]
    public void Native_layout_sizes_match_windows_sdk()
    {
        Assert.AreEqual(72, Marshal.SizeOf<CcdNative.PathInfo>());
        Assert.AreEqual(64, Marshal.SizeOf<CcdNative.ModeInfo>());
        Assert.AreEqual(16, Marshal.OffsetOf<CcdNative.ModeInfo>(nameof(CcdNative.ModeInfo.Source)).ToInt32());
        Assert.AreEqual(420, Marshal.SizeOf<CcdNative.TargetName>());
        Assert.AreEqual(84, Marshal.SizeOf<CcdNative.SourceName>());
        Assert.AreEqual(276, Marshal.SizeOf<CcdNative.AdapterName>());
    }
}
