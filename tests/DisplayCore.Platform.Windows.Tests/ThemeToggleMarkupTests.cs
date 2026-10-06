using System.Xml.Linq;

namespace DisplayCore.Platform.Windows.Tests;

[TestClass]
public sealed class ThemeToggleMarkupTests
{
    private static readonly XNamespace Ui = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static string RepositoryFile(string relative)
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
            if (File.Exists(Path.Combine(folder.FullName, "DisplayCore.sln")))
                return Path.Combine(folder.FullName, relative);
        throw new InvalidOperationException("DisplayCore source checkout was not found.");
    }

    [TestMethod]
    public void Celestial_toggle_retains_interaction_and_accessibility_without_the_text_label()
    {
        var document = XDocument.Load(RepositoryFile("src/DisplayCore.App/MainWindow.xaml"));
        var toggle = document.Descendants(Ui + "ToggleButton")
            .Single(element => (string?)element.Attribute(Xaml + "Name") == "GlobalThemeToggle");
        Assert.AreEqual("GlobalThemeToggleClicked", (string?)toggle.Attribute("Click"));
        Assert.AreEqual("Light theme", (string?)toggle.Attribute("AutomationProperties.Name"));
        Assert.IsNotNull(toggle.Attribute("AutomationProperties.HelpText"));
        foreach (var action in new[] { "Entered", "Exited", "Pressed", "Released" })
            Assert.AreEqual("GlobalThemeTogglePointer" + action, (string?)toggle.Attribute("Pointer" + action));
        Assert.IsFalse(toggle.Parent!.Descendants(Ui + "TextBlock").Any());
        foreach (var icon in new[] { "MoonIcon", "SunIcon", "MoonHint", "SunHint" })
            Assert.IsTrue(toggle.Descendants(Ui + "Path")
                .Any(element => (string?)element.Attribute(Xaml + "Name") == "GlobalTheme" + icon));
        Assert.AreEqual("False", (string?)toggle.Descendants(Ui + "Canvas").First().Attribute("IsHitTestVisible"));
    }

    [TestMethod]
    public void Toggle_geometry_keeps_equal_insets_and_clear_space_between_icons()
    {
        var document = XDocument.Load(RepositoryFile("src/DisplayCore.App/MainWindow.xaml"));
        XElement Named(string name) => document.Descendants()
            .Single(element => (string?)element.Attribute(Xaml + "Name") == name);
        double Value(XElement element, string property) => double.Parse(element.Attribute(property)!.Value,
            System.Globalization.CultureInfo.InvariantCulture);
        var track = Named("GlobalThemeTrack");
        var disk = Named("GlobalThemeDisk");
        var moon = Named("GlobalThemeMoonHint");
        var sun = Named("GlobalThemeSunHint");
        Assert.AreEqual(DisplayCore.Application.Appearance.ThemeTogglePresentation.TrackWidth, Value(track, "Width"));
        Assert.AreEqual(DisplayCore.Application.Appearance.ThemeTogglePresentation.TrackHeight, Value(track, "Height"));
        Assert.AreEqual(Value(track, "Height"), Value(disk, "Height") + 2 * Value(disk, "Canvas.Top"));
        Assert.AreEqual(Value(disk, "Canvas.Left") + Value(disk, "Width") / 2,
            Value(moon, "Canvas.Left") + Value(moon, "Width") / 2);
        Assert.AreEqual(Value(track, "Width") - Value(disk, "Canvas.Left") - Value(disk, "Width") / 2,
            Value(sun, "Canvas.Left") + Value(sun, "Width") / 2);
        Assert.IsTrue(Value(sun, "Canvas.Left") - Value(disk, "Canvas.Left") - Value(disk, "Width") >= 12);
        Assert.AreEqual("5", (string?)Named("GlobalThemeSunIcon").Attribute("Canvas.Left"));
        Assert.AreEqual("5", (string?)Named("GlobalThemeMoonIcon").Attribute("Canvas.Left"));
    }

    [TestMethod]
    public void Icon_transition_uses_the_existing_motion_and_reduced_motion_path()
    {
        var source = File.ReadAllText(RepositoryFile("src/DisplayCore.App/MainWindow.xaml.cs"));
        StringAssert.Contains(source, "if (!new UISettings().AnimationsEnabled)");
        StringAssert.Contains(source, "GlobalThemeSunIcon.Opacity = daylight;");
        StringAssert.Contains(source, "GlobalThemeMoonIcon.Opacity = 1 - daylight;");
        StringAssert.Contains(source, "/ ThemeTogglePresentation.DiskTravel, 0, 1)");
        StringAssert.Contains(source, "AppearancePresentation.FromQuickToggle(light)");
    }
}
