using DisplayCore.Application.Displays;
using DisplayCore.Application.Presentation;
using DisplayCore.Core.Displays;

namespace DisplayCore.Platform.Windows.Tests;

[TestClass]
public sealed class DisplaysWorkspaceTests
{
    [DataTestMethod]
    [DataRow(480d, 420d)]
    [DataRow(700d, 420d)]
    [DataRow(800d, 480d)]
    [DataRow(900d, 540d)]
    [DataRow(1000d, 600d)]
    [DataRow(1600d, 600d)]
    public void Restored_and_maximized_viewports_use_one_bounded_height_rule(double viewport, double expected)
        => Assert.AreEqual(expected, DisplaysWorkspacePresentation.HeightForViewport(viewport), .001);

    [TestMethod]
    public void Startup_invalid_measurements_use_the_same_minimum_as_xaml()
    {
        foreach (var height in new[] { 0d, -1d, double.NaN, double.PositiveInfinity, double.NegativeInfinity })
            Assert.AreEqual(420d, DisplaysWorkspacePresentation.HeightForViewport(height));
    }

    [TestMethod]
    public void Height_changes_continuously_without_breakpoint_jumps()
    {
        var previous = DisplaysWorkspacePresentation.HeightForViewport(1);
        for (var viewport = 2; viewport <= 1600; viewport++)
        {
            var next = DisplaysWorkspacePresentation.HeightForViewport(viewport);
            Assert.IsTrue(next >= previous);
            Assert.IsTrue(next - previous <= .600001);
            previous = next;
        }
    }

    [DataTestMethod]
    [DataRow(640d, 500d)]
    [DataRow(1000d, 700d)]
    [DataRow(1039d, 800d)]
    [DataRow(1040d, 800d)]
    [DataRow(1041d, 800d)]
    [DataRow(1260d, 800d)]
    [DataRow(2000d, 1000d)]
    public void Mixed_orientation_topology_stays_visible_at_each_window_size(double width, double height)
    {
        var topology = new[]
        {
            new DisplayLayoutRectangle(new DisplayIdentity(Guid.NewGuid()), -2560, 0, 2560, 1600),
            new DisplayLayoutRectangle(new DisplayIdentity(Guid.NewGuid()), 0, 0, 2560, 1440),
            new DisplayLayoutRectangle(new DisplayIdentity(Guid.NewGuid()), 2560, 0, 1080, 1920)
        };
        var usableWidth = Math.Min(width - 8, 1320);
        var screenHeight = DisplaysWorkspacePresentation.HeightForViewport(height) - 8 - 44 - 58;
        var viewport = DisplayTopologyViewportTransform.Create(topology, usableWidth, screenHeight, 28);
        foreach (var display in topology)
        {
            var position = viewport.ToPreview(new DesktopPosition(display.X, display.Y));
            Assert.IsTrue(position.X >= 28 - .001);
            Assert.IsTrue(position.Y >= 28 - .001);
            Assert.IsTrue(position.X + display.Width * viewport.Scale <= usableWidth - 28 + .001);
            Assert.IsTrue(position.Y + display.Height * viewport.Scale <= screenHeight - 28 + .001);
        }
        Assert.AreEqual(-2560, topology[0].X);
    }

    [TestMethod]
    public void Crossing_inspector_width_breakpoint_does_not_shrink_or_enlarge_the_camera_abruptly()
    {
        var topology = new[] { new DisplayLayoutRectangle(new DisplayIdentity(Guid.NewGuid()), -1920, 0, 3840, 1080) };
        var screenHeight = DisplaysWorkspacePresentation.HeightForViewport(800) - 110;
        var below = DisplayTopologyViewportTransform.Create(topology, 1039 - 8, screenHeight, 28);
        var above = DisplayTopologyViewportTransform.Create(topology, 1041 - 8, screenHeight, 28);
        Assert.IsTrue(above.Scale >= below.Scale);
        Assert.IsTrue(above.Scale - below.Scale <= 2d / 3840 + .000001);
    }
}
