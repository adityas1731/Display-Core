using DisplayCore.Application.Presentation;
using System.Xml.Linq;

namespace DisplayCore.Platform.Windows.Tests;

[TestClass]
public sealed class ProfilesLayoutTests
{
    [DataTestMethod]
    [DataRow(800d, 800d, 0d)]
    [DataRow(1100d, 1100d, 0d)]
    [DataRow(1600d, 1100d, 250d)]
    [DataRow(2500d, 1100d, 700d)]
    public void Closed_list_is_responsive_and_centered_outside_the_cards(double available, double width, double left)
    {
        var layout = ProfilesListLayout.Measure(available, 0, false);
        Assert.AreEqual(width, layout.Width, .001);
        Assert.AreEqual(left, layout.Left, .001);
    }

    [DataTestMethod]
    [DataRow(1040d, 686.4d)]
    [DataRow(1320d, 871.2d)]
    [DataRow(1600d, 1056d)]
    [DataRow(2000d, 1100d)]
    public void Open_list_stays_compact_and_aligned_within_the_centered_workspace(double available, double width)
    {
        var layout = ProfilesListLayout.Measure(available, ProfilesListLayout.EditorShare, true);
        Assert.AreEqual(width, layout.Width, .001);
        Assert.AreEqual(0, layout.Left, .001);
        Assert.IsTrue(layout.Width <= available * (1 - ProfilesListLayout.EditorShare) + .001);
        Assert.AreEqual(22, ProfilesListLayout.EditorGap);
    }

    [TestMethod]
    public void Repeated_open_close_and_resizes_produce_stable_bounded_geometry()
    {
        foreach (var available in new[] { 1040d, 2200, 1300, 700, 1800, 1100 })
        {
            var closed = ProfilesListLayout.Measure(available, 0, false);
            var opened = ProfilesListLayout.Measure(available, ProfilesListLayout.EditorShare, true);
            for (var index = 0; index <= 20; index++)
            {
                var progress = MotionPresentation.EaseInOut(index / 20d);
                var width = closed.Width + (opened.Width - closed.Width) * progress;
                var left = closed.Left * (1 - progress);
                var paneWidth = available * (1 - ProfilesListLayout.EditorShare * progress);
                Assert.IsTrue(width + left <= paneWidth + .001, "The interpolated list must fit its moving column.");
            }
            Assert.AreEqual(closed, ProfilesListLayout.Measure(available, 0, false));
        }
    }

    [DataTestMethod]
    [DataRow(0d)]
    [DataRow(-1d)]
    [DataRow(double.NaN)]
    [DataRow(double.PositiveInfinity)]
    public void Unmeasured_viewports_have_a_finite_initial_width(double available)
    {
        var result = ProfilesListLayout.Measure(available, 0, false);
        Assert.AreEqual(1100, result.Width);
        Assert.AreEqual(0, result.Left);
    }

    private static string Source(string relative)
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
            if (File.Exists(Path.Combine(folder.FullName, "DisplayCore.sln")))
                return File.ReadAllText(Path.Combine(folder.FullName, relative));
        throw new InvalidOperationException("Source checkout was not found.");
    }

    [TestMethod]
    public void Profiles_heading_matches_other_pages_and_cards_keep_a_compact_centered_workspace()
    {
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        var document = XDocument.Parse(Source("src/DisplayCore.App/MainWindow.xaml"));
        XElement Named(string name) => document.Descendants().Single(node => (string?)node.Attribute(xaml + "Name") == name);
        var host = Named("ProfileListHost");
        Assert.AreEqual("1100", (string?)host.Attribute("MaxWidth"));
        Assert.AreEqual("Center", (string?)host.Attribute("HorizontalAlignment"));
        Assert.AreEqual("ProfilePreviewHostSizeChanged", (string?)host.Attribute("SizeChanged"));
        Assert.IsNull(Named("ProfilesPage").Attribute("MaxWidth"));
        Assert.AreEqual("1320", (string?)Named("ProfileBody").Attribute("MaxWidth"));
        Assert.AreEqual("Center", (string?)Named("ProfileBody").Attribute("HorizontalAlignment"));
        Assert.AreEqual("ProfilesPageSizeChanged", (string?)Named("ProfilesPage").Attribute("SizeChanged"));
        StringAssert.Contains(Source("src/DisplayCore.App/MainWindow.Editors.cs"), "ProfileBody.Width = Math.Min(1320, Math.Max(0, args.NewSize.Width))");
        Assert.AreEqual(Named("DashboardPage").Parent, Named("ProfilesPage").Parent);
        Assert.AreEqual((string?)Named("DashboardPage").Attribute("Grid.Row"), (string?)Named("ProfilesPage").Attribute("Grid.Row"));
        Assert.AreEqual("Stretch", (string?)Named("ProfilesPage").Attribute("HorizontalAlignment"));
        Assert.AreEqual("NewProfileClicked", (string?)Named("NewProfileButton").Attribute("Click"));
    }

    [TestMethod]
    public void Profile_editor_is_compact_without_changing_creation_callbacks()
    {
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        var document = XDocument.Parse(Source("src/DisplayCore.App/MainWindow.xaml"));
        XElement Named(string name) => document.Descendants().Single(node => (string?)node.Attribute(xaml + "Name") == name);
        foreach (var name in new[] { "ProfileDisplaysSection", "ProfileNameSection" })
        {
            Assert.AreEqual("400", (string?)Named(name).Attribute("MaxWidth"));
            Assert.AreEqual("12", (string?)Named(name).Attribute("Padding"));
        }
        Assert.AreEqual("360", (string?)Named("ProfileName").Attribute("MaxWidth"));
        Assert.AreEqual("100", (string?)Named("ProfileName").Attribute("MaxLength"));
        Assert.AreEqual("Center", (string?)Named("ProfileDrawer").Attribute("VerticalAlignment"));
        StringAssert.Contains(Source("src/DisplayCore.App/MainWindow.Editors.cs"), "drawer.Margin = new Thickness(ProfilesListLayout.EditorGap, 0, 0, 0)");
        Assert.IsTrue(ProfilesListLayout.MaximumWidth * ProfilesListLayout.EditorShare < 450);
    }

    [TestMethod]
    public void Drawer_uses_existing_easing_and_reduced_motion_with_continuous_list_geometry()
    {
        var source = Source("src/DisplayCore.App/MainWindow.Editors.cs");
        var drawer = source[source.IndexOf("private async Task SetDrawerAsync", StringComparison.Ordinal)..];
        StringAssert.Contains(drawer, "var duration = MotionPresentation.PageDuration");
        Assert.AreEqual(220, MotionPresentation.PageDuration.TotalMilliseconds);
        StringAssert.Contains(drawer, "MotionPresentation.EaseInOut(progress)");
        StringAssert.Contains(drawer, "animate && new UISettings().AnimationsEnabled");
        StringAssert.Contains(drawer, "fromWidth + (targetList.Width - fromWidth) * eased");
        StringAssert.Contains(drawer, "fromLeft + (targetList.Left - fromLeft) * eased");
        StringAssert.Contains(drawer, "_drawerVersions[drawer] != version");
        StringAssert.Contains(drawer, "list.MaxWidth = ProfilesListLayout.MaximumWidth");
        StringAssert.Contains(drawer, "list.HorizontalAlignment = HorizontalAlignment.Left");
        StringAssert.Contains(drawer, "var besideEditor = open && !narrow");
        StringAssert.Contains(drawer, "ProfilesListLayout.Measure(availableWidth, to, alignLeft: besideEditor)");
        StringAssert.Contains(drawer, "list.HorizontalAlignment = besideEditor ? HorizontalAlignment.Left : HorizontalAlignment.Center");
    }

    [TestMethod]
    public void Profile_actions_are_anchored_to_corners_and_cards_are_shorter()
    {
        var source = Source("src/DisplayCore.App/MainWindow.Editors.cs");
        StringAssert.Contains(source, "apply.VerticalAlignment = VerticalAlignment.Bottom");
        StringAssert.Contains(source, "apply.HorizontalAlignment = HorizontalAlignment.Right");
        StringAssert.Contains(source, "Grid.SetRow(apply, 1)");
        StringAssert.Contains(source, "editActions.Children.Add(rename)");
        StringAssert.Contains(source, "editActions.Children.Add(delete)");
        StringAssert.Contains(source, "actions.RowDefinitions.Add(new() { Height = GridLength.Auto })");
        Assert.AreEqual(96, ProfilePreviewPresentation.ProfilesHeight);
        Assert.IsTrue(ProfilesListLayout.MaximumWidth <= 1100);
        foreach (var available in new[] { 700d, 1100d, 2000d })
        {
            var closed = ProfilesListLayout.Measure(available, 0, false);
            Assert.AreEqual((available - closed.Width) / 2, closed.Left);
            Assert.IsTrue(closed.Width <= Math.Min(available, 1100));
        }
    }

    [TestMethod]
    public void Current_profile_keeps_apply_collapsed_and_existing_action_callbacks()
    {
        var source = Source("src/DisplayCore.App/MainWindow.Editors.cs");
        StringAssert.Contains(source, "apply.Visibility = item.MatchesCurrent ? Visibility.Collapsed : Visibility.Visible");
        StringAssert.Contains(source, "apply.Click += ApplyProfileClicked");
        StringAssert.Contains(source, "profile.Id, RenameProfileClicked");
        StringAssert.Contains(source, "profile.Id, DeleteProfileClicked");
        StringAssert.Contains(source, "preview.Show(item.Preview, _topology.Displays)");
        StringAssert.Contains(source, "PopulateProfileHotkeyHost(shortcut, profile.Id)");
    }
}
