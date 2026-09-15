using DisplayCore.Application.Presentation;
using DisplayCore.Platform.Windows;

namespace DisplayCore.Platform.Windows.Tests;

[TestClass]
public sealed class WindowSizingTests
{
    [TestMethod]
    public void Minimum_window_dimensions_are_configured_in_dips()
    {
        Assert.AreEqual(1100, WindowSizePolicy.MinimumWidthDips);
        Assert.AreEqual(760, WindowSizePolicy.MinimumHeightDips);
    }

    [DataTestMethod]
    [DataRow(96u, 1100, 760)]
    [DataRow(120u, 1375, 950)]
    [DataRow(144u, 1650, 1140)]
    [DataRow(0u, 1100, 760)]
    public void Minimum_size_converts_dips_to_physical_pixels_once(uint dpi, int width, int height)
    {
        Assert.AreEqual(new WindowPixelSize(width, height), WindowSizePolicy.MinimumPixels(dpi));
    }

    [TestMethod]
    public void Conversion_rounds_up_and_clamp_preserves_valid_larger_dimensions()
    {
        Assert.AreEqual(new WindowPixelSize(127, 127), WindowSizePolicy.Scale(101, 101, 120));
        Assert.AreEqual(new WindowPixelSize(1375, 950),
            WindowSizePolicy.Clamp(new WindowPixelSize(300, 200), 120));
        Assert.AreEqual(new WindowPixelSize(1800, 1200),
            WindowSizePolicy.Clamp(new WindowPixelSize(1800, 1200), 120));
    }

    [DataTestMethod]
    [DataRow(700d, true)]
    [DataRow(1039d, true)]
    [DataRow(1040d, false)]
    [DataRow(1100d, false)]
    [DataRow(1440d, false)]
    [DataRow(1920d, false)]
    [DataRow(2560d, false)]
    public void Drawer_uses_overlay_only_below_its_usable_split_breakpoint(double width, bool expected)
    {
        Assert.AreEqual(expected, DrawerPresentation.UsesOverlay(width));
    }

    [DataTestMethod]
    [DataRow(700d, 400d)]
    [DataRow(900d, 414d)]
    [DataRow(1039d, 477.94d)]
    [DataRow(1400d, 480d)]
    public void Drawer_overlay_width_is_readable_and_bounded(double width, double expected)
    {
        Assert.AreEqual(expected, DrawerPresentation.OverlayWidth(width), .001);
    }
}
