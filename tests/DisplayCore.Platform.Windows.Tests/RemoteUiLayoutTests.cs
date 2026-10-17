using System.Xml.Linq;

namespace DisplayCore.Platform.Windows.Tests;

[TestClass]
public sealed class RemoteUiLayoutTests
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static string Source(string relative)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "DisplayCore.sln")))
                return File.ReadAllText(Path.Combine(directory.FullName, relative));
        throw new InvalidOperationException("Source checkout was not found.");
    }
    private static XElement Named(XDocument document, string name) =>
        document.Descendants().Single(element => (string?)element.Attribute(Xaml + "Name") == name);

    [TestMethod]
    public void Remote_page_uses_existing_navigation_heading_and_settings_shortcut()
    {
        var document = XDocument.Parse(Source("src/DisplayCore.App/MainWindow.xaml"));
        var page = Named(document, "RemoteControlPage");
        Assert.AreEqual(Named(document, "SettingsPage").Parent, page.Parent);
        Assert.AreEqual("2", (string?)page.Attribute("Grid.Row"));
        Assert.IsTrue(document.Descendants().Any(element => (string?)element.Attribute("Tag") == "RemoteControl"));
        Assert.IsTrue(page.Descendants().Any(element => (string?)element.Attribute("Text") == "Remote Control"
            && (string?)element.Attribute("Style") == "{StaticResource DisplayCorePageTitleTextStyle}"));
        Assert.IsTrue(Named(document, "SettingsPage").Descendants()
            .Any(element => (string?)element.Attribute("Click") == "RemotePageClicked"));
        StringAssert.Contains(Source("src/DisplayCore.App/MainWindow.xaml.cs"), "(RemoteControlPage, \"RemoteControl\")");
    }

    [TestMethod]
    public void Connection_and_devices_use_separate_app_themed_surfaces()
    {
        var document = XDocument.Parse(Source("src/DisplayCore.App/MainWindow.xaml"));
        var section = Named(document, "RemoteControlSection");
        var surfaces = section.Elements().ToArray();
        Assert.AreEqual(2, surfaces.Length);
        foreach (var surface in surfaces)
            Assert.AreEqual("{StaticResource DisplayCoreSurfaceStyle}", (string?)surface.Attribute("Style"));
        Assert.AreEqual("{ThemeResource DisplayCoreAccentBrush}", (string?)Named(document, "RemoteStatusDot").Attribute("Fill"));
        Assert.IsTrue(surfaces[0].Descendants().Contains(Named(document, "RemoteNetworkCombo")));
        Assert.IsTrue(surfaces[1].Descendants().Contains(Named(document, "RemoteDeviceList")));
        foreach (var name in new[] { "RemoteAddress", "RemoteFallbackAddress" })
            Assert.AreEqual("True", (string?)Named(document, name).Attribute("IsTextSelectionEnabled"));
        Assert.AreEqual("RemoteCopyClicked", (string?)Named(document, "RemoteCopyButton").Attribute("Click"));
        Assert.AreEqual("RemoteFallbackCopyClicked", (string?)Named(document, "RemoteFallbackCopyButton").Attribute("Click"));
        var styles = XDocument.Parse(Source("src/DisplayCore.App/Themes/DisplayCoreStyles.xaml"));
        var divider = styles.Descendants().Single(element => (string?)element.Attribute(Xaml + "Key") == "DisplayCoreRemoteDividerStyle");
        Assert.AreEqual("{ThemeResource DisplayCoreBorderBrush}", (string?)divider.Elements()
            .Single(element => (string?)element.Attribute("Property") == "Background").Attribute("Value"));
    }

    [TestMethod]
    public void Narrow_remote_layout_reflows_from_actual_content_width()
    {
        var document = XDocument.Parse(Source("src/DisplayCore.App/MainWindow.xaml"));
        Assert.AreEqual("RemoteLayoutSizeChanged", (string?)Named(document, "RemoteControlSection").Attribute("SizeChanged"));
        var code = Source("src/DisplayCore.App/MainWindow.RemoteControl.cs");
        StringAssert.Contains(code, "args.NewSize.Width < 680");
        StringAssert.Contains(code, "args.NewSize.Width < 520");
        foreach (var name in new[] { "RemotePortBox", "RemoteFallbackField", "RemoteOpenButton", "RemoteRevokeAllButton" })
            StringAssert.Contains(code, $"Grid.SetRow({name},");
    }

    [TestMethod]
    public void Presentation_keeps_live_pairing_confirmation_and_revocation_wiring()
    {
        var document = XDocument.Parse(Source("src/DisplayCore.App/MainWindow.xaml"));
        Assert.AreEqual("RemoteEnabledChanged", (string?)Named(document, "RemoteEnabledToggle").Attribute("Toggled"));
        Assert.AreEqual("RemotePairClicked", (string?)Named(document, "RemotePairButton").Attribute("Click"));
        Assert.AreEqual("RemoteRevokeAllClicked", (string?)Named(document, "RemoteRevokeAllButton").Attribute("Click"));
        var code = Source("src/DisplayCore.App/MainWindow.RemoteControl.cs");
        StringAssert.Contains(code, "preferences.Devices.Where(d => !d.Revoked)");
        StringAssert.Contains(code, "pending.Echo.MobileApproved && !pending.Echo.DesktopApproved");
        StringAssert.Contains(code, "await remote.Authority.ApprovePairingAsync(id)");
        StringAssert.Contains(code, "await remote.Authority.CancelPairingAsync()");
        StringAssert.Contains(code, "DisplayCorePairingRejectButtonStyle");
    }
}
