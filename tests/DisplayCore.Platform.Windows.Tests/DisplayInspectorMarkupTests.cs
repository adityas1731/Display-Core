using System.Xml.Linq;

namespace DisplayCore.Platform.Windows.Tests;

// Presentation contracts only. Display-control behavior is covered by the existing transaction suites.
[TestClass]
public sealed class DisplayInspectorMarkupTests
{
    [TestMethod]
    public void Enable_all_displays_uses_multi_monitor_check_icon_without_changing_the_action()
    {
        var button = Named(Layout(), "RestoreAllDisplaysButton");
        Assert.AreEqual("RestoreAllDisplaysClicked", (string?)button.Attribute("Click"));
        Assert.AreEqual("Enable all displays", (string?)button.Attribute("AutomationProperties.Name"));
        Assert.AreEqual("Enable all connected displays in an extended desktop", (string?)button.Attribute("ToolTipService.ToolTip"));
        var icon = button.Descendants(Ui + "PathIcon").Single();
        Assert.AreEqual("M1,2 H17 V4 H3 V11 H5 V13 H1 Z M6,6 H23 V14 H21 V8 H8 V17 H14 V19 H16 V21 H10 V19 H6 Z M16,17 L18,19 22,15 23.4,16.4 18,21.8 14.6,18.4 Z",
            (string?)icon.Attribute("Data"));
        Assert.AreEqual("20", (string?)icon.Parent!.Attribute("Width"));
    }

    [TestMethod]
    public void Inspector_load_has_visible_feedback_and_preserves_current_values_missing_from_catalog()
    {
        var status = Named(Layout(), "DisplaySettingsLoadStatus");
        Assert.AreEqual("Wrap", (string?)status.Attribute("TextWrapping"));
        var source = File.ReadAllText(RepositoryFile("src/DisplayCore.App/MainWindow.xaml.cs"));
        StringAssert.Contains(source, "_displaySettingsLoad.TryBegin(identity)");
        StringAssert.Contains(source, "_displaySettingsLoad.IsCurrent(identity, version)");
        StringAssert.Contains(source, "finally { _displaySettingsLoad.Complete(version); }");
        StringAssert.Contains(source, "Couldn't load display settings. Refresh to try again.");
        StringAssert.Contains(source, "candidate.Resolutions.Append(candidate.Resolution).Distinct()");
        StringAssert.Contains(source, "candidate.RefreshRates.Append(candidate.RefreshRate).Distinct()");
    }

    [TestMethod]
    public void Transaction_completion_refreshes_captions_without_requiring_a_native_notification()
    {
        var source = File.ReadAllText(RepositoryFile("src/DisplayCore.App/MainWindow.xaml.cs"));
        var start = source.IndexOf("private async Task CompleteOwnedDisplaySettingsTransactionAsync()", StringComparison.Ordinal);
        var end = source.IndexOf("private async Task<bool> PromoteDisplaySettingsBaselineAsync", start, StringComparison.Ordinal);
        var completion = source[start..end];
        StringAssert.Contains(completion, "_displaySettingsNotifications.Complete()");
        StringAssert.Contains(completion, "await RefreshAsync(invalidateDisplaySettings: true)");
        Assert.IsFalse(completion.Contains("if (_displaySettingsNotifications.Complete()", StringComparison.Ordinal));
        StringAssert.Contains(source, "if (manual || settingsTopologyChanged || invalidateSettingsThisPass)");
        Assert.IsFalse(source.Contains("if (manual || settingsTopologyChanged)\n", StringComparison.Ordinal));
        StringAssert.Contains(source, "WindowActivationState.Deactivated");
    }

    private static readonly XNamespace Ui = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static string RepositoryFile(string relative)
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
            if (File.Exists(Path.Combine(folder.FullName, "DisplayCore.sln")))
                return Path.Combine(folder.FullName, relative);
        throw new InvalidOperationException("DisplayCore source checkout was not found.");
    }

    private static XDocument Layout() => XDocument.Load(RepositoryFile("src/DisplayCore.App/MainWindow.xaml"));
    private static XElement Named(XDocument document, string name) =>
        document.Descendants().Single(item => (string?)item.Attribute(Xaml + "Name") == name);

    [TestMethod]
    public void Lower_cards_share_a_centered_responsive_content_column()
    {
        var document = Layout();
        var column = Named(document, "DisplaysInspectorContent");
        Assert.AreEqual("1320", (string?)column.Attribute("MaxWidth"));
        Assert.AreEqual("Stretch", (string?)column.Attribute("HorizontalAlignment"));
        Assert.AreEqual(column, Named(document, "DisplaySettingsPanel").Parent);
        var cards = Named(document, "DisplaySettingsColumns");
        foreach (var name in new[] { "DisplayEditableCard", "DisplayAdvancedCard" })
        {
            var card = Named(document, name);
            Assert.AreEqual(cards, card.Parent);
            Assert.AreEqual("24", (string?)card.Attribute("Padding"));
            Assert.AreEqual("{StaticResource DisplayCoreSurfaceStyle}", (string?)card.Attribute("Style"));
        }
    }

    [TestMethod]
    public void Standalone_summary_is_removed_without_removing_primary_or_alias_actions()
    {
        var document = Layout();
        Assert.IsFalse(document.Descendants().Any(item =>
            (string?)item.Attribute(Xaml + "Name") is "DetailDisplayName" or "DisplayDetails"));
        Assert.AreEqual("MakePrimaryDisplayClicked", (string?)Named(document, "MakePrimaryDisplayButton").Attribute("Click"));
        Assert.AreEqual("Collapsed", (string?)Named(document, "MakePrimaryDisplayButton").Attribute("Visibility"));
        Assert.IsTrue(Named(document, "MakePrimaryDisplayButton").Ancestors().Contains(Named(document, "DisplaysHeaderActions")));
        Assert.AreEqual("EditAliasClicked", (string?)Named(document, "RenameDisplayButton").Attribute("Click"));
        Assert.IsTrue(Named(document, "AliasEditor").Ancestors().Contains(Named(document, "DisplaysInspectorContent")));
        var source = File.ReadAllText(RepositoryFile("src/DisplayCore.App/MainWindow.xaml.cs"));
        StringAssert.Contains(source, "SettingsProperty(DisplayAdvancedDetails, \"DisplayCore ID\", candidate.DisplayId.Value.ToString())");
        Assert.IsFalse(source.Contains("SettingsProperty(DisplayColorDetails, \"Profile scope\"", StringComparison.Ordinal));
    }

    [TestMethod]
    public void Editable_fields_keep_original_callbacks_and_compact_responsive_widths()
    {
        var document = Layout();
        foreach (var (name, handler) in new[]
        {
            ("DisplayResolutionSelector", "DisplayResolutionChanged"),
            ("DisplayRefreshSelector", "DisplayRefreshChanged"),
            ("DisplayOrientationSelector", "DisplayOrientationChanged"),
            ("DisplayScaleSelector", "DisplayScaleChanged")
        })
        {
            var control = Named(document, name);
            Assert.AreEqual("0", (string?)control.Attribute("MinWidth"));
            Assert.AreEqual("260", (string?)control.Attribute("MaxWidth"));
            Assert.AreEqual("260", (string?)control.Attribute("Width"));
            Assert.AreEqual("Left", (string?)control.Attribute("HorizontalAlignment"));
            Assert.AreEqual(handler, (string?)control.Attribute("SelectionChanged"));
            Assert.AreEqual("InspectorFieldSizeChanged", (string?)control.Parent!.Attribute("SizeChanged"));
        }
        Assert.AreEqual("5", (string?)Named(document, "DisplayBrightnessSlider").Attribute("Minimum"));
        Assert.AreEqual("100", (string?)Named(document, "DisplayBrightnessSlider").Attribute("Maximum"));
        Assert.AreEqual("ResetDisplaySettingsClicked", (string?)Named(document, "ResetDisplaySettingsButton").Attribute("Click"));
        Assert.AreEqual("ApplyDisplaySettingsClicked", (string?)Named(document, "ApplyDisplaySettingsButton").Attribute("Click"));
    }

    [TestMethod]
    public void Interactive_topology_sizing_and_callbacks_remain_intact()
    {
        var topology = Named(Layout(), "DisplaysTopology");
        foreach (var (attribute, value) in new[]
        {
            ("Height", "420"), ("MaxWidth", "1320"), ("MaximumCompositionWidth", "1320"),
            ("HorizontalAlignment", "Stretch"), ("FitHeightToTopology", "False"),
            ("IsInteractive", "True"), ("SelectionChanged", "TopologySelectionChanged"),
            ("LayoutChanged", "DisplayLayoutChanged"), ("InvalidLayoutRejected", "InvalidDisplayLayoutRejected")
        }) Assert.AreEqual(value, (string?)topology.Attribute(attribute), attribute);
    }

    [TestMethod]
    public void Displays_wallpaper_section_is_removed_but_Wallpapers_page_is_preserved()
    {
        var document = Layout();
        Assert.IsFalse(Named(document, "DisplaysPage").Descendants().Any(item =>
            ((string?)item.Attribute(Xaml + "Name"))?.StartsWith("DisplayWallpaper", StringComparison.Ordinal) == true));
        Assert.IsNotNull(Named(document, "WallpapersPage"));
        var source = File.ReadAllText(RepositoryFile("src/DisplayCore.App/MainWindow.xaml.cs"));
        Assert.IsFalse(source.Contains("RenderDisplayWallpaperAsync", StringComparison.Ordinal));
        Assert.IsTrue(Named(document, "DisplaySettingsAdvancedColumn").Descendants(Ui + "Button")
            .Any(button => (string?)button.Attribute("Click") == "WindowsSettingsClicked"));
    }

    [TestMethod]
    public void Inspector_subsections_have_a_clear_consistent_text_hierarchy()
    {
        var document = Layout();
        var settings = Named(document, "DisplaySettingsPanel");
        foreach (var title in new[] { "Display", "Advanced", "Color" })
        {
            var heading = settings.Descendants(Ui + "TextBlock")
                .Single(item => (string?)item.Attribute("Text") == title);
            Assert.AreEqual("17", (string?)heading.Attribute("FontSize"));
            Assert.AreEqual("SemiBold", (string?)heading.Attribute("FontWeight"));
            Assert.AreEqual("Wrap", (string?)heading.Attribute("TextWrapping"));
        }
        var header = Named(document, "DisplaySettingsHeader");
        var titleBlock = header.Descendants(Ui + "TextBlock")
            .Single(item => (string?)item.Attribute("Text") == "Display settings");
        Assert.AreEqual("28", (string?)titleBlock.Attribute("FontSize"));
        Assert.AreEqual("36", (string?)titleBlock.Attribute("LineHeight"));
        var subtitle = header.Descendants(Ui + "TextBlock")
            .Single(item => (string?)item.Attribute("Text") == "Preview changes here, then apply them safely to Windows.");
        Assert.AreEqual("{StaticResource DisplayCoreBodyTextStyle}", (string?)subtitle.Attribute("Style"));
    }

    [TestMethod]
    public void Settings_cards_share_equal_columns_and_stretch_to_the_same_row_height()
    {
        var document = Layout();
        var columns = Named(document, "DisplaySettingsColumns");
        var widths = columns.Element(Ui + "Grid.ColumnDefinitions")!.Elements()
            .Select(item => (string?)item.Attribute("Width")).ToArray();
        CollectionAssert.AreEqual(new[] { "*", "*" }, widths);
        foreach (var name in new[] { "DisplayEditableCard", "DisplayAdvancedCard" })
        {
            var card = Named(document, name);
            Assert.AreEqual(columns, card.Parent);
            Assert.IsNull(card.Attribute("Grid.Row"));
            Assert.AreEqual("Stretch", (string?)card.Attribute("VerticalAlignment"));
            Assert.IsNull(card.Attribute("Height"));
        }
        var presentation = File.ReadAllText(RepositoryFile("src/DisplayCore.App/MainWindow.DisplaysPresentation.cs"));
        StringAssert.Contains(presentation, "SetInspectorColumns(DisplaySettingsColumns, DisplayAdvancedCard, stacked, 1, 1)");
    }

    [TestMethod]
    public void Displays_workspace_matches_inspector_width_and_is_independent_of_inspector_measurement()
    {
        var document = Layout();
        Assert.AreEqual("DisplaysPageSizeChanged", (string?)Named(document, "DisplaysPage").Attribute("SizeChanged"));
        Assert.AreEqual("DisplaysPageLoaded", (string?)Named(document, "DisplaysPage").Attribute("Loaded"));
        Assert.AreEqual("420", (string?)Named(document, "DisplaysTopology").Attribute("Height"));
        Assert.AreEqual("1320", (string?)Named(document, "TopologySurface").Attribute("MaximumCompositionWidth"));
        Assert.AreEqual((string?)Named(document, "DisplaysInspectorContent").Attribute("MaxWidth"),
            (string?)Named(document, "DisplaysTopology").Attribute("MaxWidth"));
        var presentation = File.ReadAllText(RepositoryFile("src/DisplayCore.App/MainWindow.DisplaysPresentation.cs"));
        StringAssert.Contains(presentation, ".HeightForViewport(page.ActualHeight)");
        Assert.IsFalse(presentation.Contains("DisplaySettingsPanel.ActualHeight", StringComparison.Ordinal));
        Assert.IsFalse(presentation.Contains("DisplaysPage.ActualWidth >= 1040", StringComparison.Ordinal));
        StringAssert.Contains(presentation, "Math.Abs(DisplaysTopology.Height - height) > .5");
        var surface = File.ReadAllText(RepositoryFile("src/DisplayCore.App/Controls/DisplayTopologySurface.cs"));
        StringAssert.Contains(surface, "MaximumCompositionWidth { get; set; } = TopologyViewportPresentation.MaximumCompositionWidth");
    }

    [TestMethod]
    public void Dashboard_and_Displays_use_identical_preview_bounds_at_every_viewport_size()
    {
        var document = Layout();
        var dashboard = Named(document, "TopologySurface");
        var displays = Named(document, "DisplaysTopology");
        foreach (var attribute in new[] { "Height", "MaxWidth", "MaximumCompositionWidth", "FitHeightToTopology", "HorizontalAlignment" })
            Assert.AreEqual((string?)displays.Attribute(attribute), (string?)dashboard.Attribute(attribute), attribute);
        Assert.AreEqual(Ui + "ScrollViewer", Named(document, "DashboardMain").Name);
        Assert.AreEqual("DashboardPageLoaded", (string?)Named(document, "DashboardPage").Attribute("Loaded"));
        Assert.AreEqual("DashboardPageSizeChanged", (string?)Named(document, "DashboardPage").Attribute("SizeChanged"));
        var presentation = File.ReadAllText(RepositoryFile("src/DisplayCore.App/MainWindow.DisplaysPresentation.cs"));
        StringAssert.Contains(presentation, "UpdateTopologyWorkspaceSize(DashboardPage)");
        StringAssert.Contains(presentation, "UpdateTopologyWorkspaceSize(DisplaysPage)");
        StringAssert.Contains(presentation, "Math.Abs(TopologySurface.Height - height) > .5");
        var surface = File.ReadAllText(RepositoryFile("src/DisplayCore.App/Controls/DisplayTopologySurface.cs"));
        StringAssert.Contains(surface, "private double DisplayNumberAreaHeight => NumberBadgeAreaHeight;");
    }
}
