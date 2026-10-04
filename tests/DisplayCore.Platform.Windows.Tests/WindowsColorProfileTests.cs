using DisplayCore.Application.Displays;
using DisplayCore.Platform.Windows.Displays;

namespace DisplayCore.Platform.Windows.Tests;

[TestClass]
public sealed class WindowsColorProfileTests
{
    [TestMethod]
    public void Missing_or_unsupported_route_fails_closed()
    {
        var result = WindowsColorProfileService.Map(null);
        Assert.IsFalse(result.IsSupported);
        Assert.IsFalse(result.CanSetDefault);
        Assert.AreEqual(0, result.AssociatedProfiles.Count);
    }

    [TestMethod]
    public void Empty_association_list_is_supported_but_not_editable()
    {
        var result = WindowsColorProfileService.Map(Probe([]));
        Assert.IsTrue(result.IsSupported);
        Assert.AreEqual(0, result.AssociatedProfiles.Count);
        Assert.IsFalse(result.CanSetDefault);
    }

    [TestMethod]
    public void Standard_default_is_classified_without_guessing_other_profiles()
    {
        var result = WindowsColorProfileService.Map(Probe(
            ["display.icm", "other.icc"], standard: "display.icm"));

        Assert.AreEqual(DisplayColorProfileKind.Standard, result.AssociatedProfiles
            .Single(profile => profile.Identifier == "display.icm").Kind);
        Assert.AreEqual(DisplayColorProfileKind.Unknown, result.AssociatedProfiles
            .Single(profile => profile.Identifier == "other.icc").Kind);
    }

    [TestMethod]
    public void Extended_default_remains_separate_from_standard()
    {
        var result = WindowsColorProfileService.Map(Probe(
            ["sdr.icm", "hdr.icm"], "sdr.icm", "hdr.icm"));

        Assert.AreEqual("sdr.icm", result.DefaultStandardProfile);
        Assert.AreEqual("hdr.icm", result.DefaultExtendedProfile);
        Assert.AreEqual(DisplayColorProfileKind.Standard,
            result.AssociatedProfiles.Single(profile => profile.Identifier == "sdr.icm").Kind);
        Assert.AreEqual(DisplayColorProfileKind.Extended,
            result.AssociatedProfiles.Single(profile => profile.Identifier == "hdr.icm").Kind);
    }

    [TestMethod]
    public void Same_default_for_both_modes_is_left_unclassified()
    {
        var result = WindowsColorProfileService.Map(Probe(
            ["shared.icm"], "shared.icm", "shared.icm"));

        Assert.AreEqual(DisplayColorProfileKind.Unknown, result.AssociatedProfiles[0].Kind);
        Assert.IsFalse(result.CanSetDefault);
    }

    [TestMethod]
    public void Duplicate_names_are_collapsed_case_insensitively()
    {
        var result = WindowsColorProfileService.Map(Probe(
            ["Display.icm", "display.icm", "second.icc"]));
        Assert.AreEqual(2, result.AssociatedProfiles.Count);
    }

    [TestMethod]
    public void Scope_and_filename_are_preserved_without_exposing_editability()
    {
        var result = WindowsColorProfileService.Map(new(
            [@"C:\Windows\System32\spool\drivers\color\panel.icm"],
            @"C:\Windows\System32\spool\drivers\color\panel.icm", null,
            DisplayColorProfileScope.CurrentUser, "route"));

        Assert.AreEqual(DisplayColorProfileScope.CurrentUser, result.Scope);
        Assert.AreEqual("panel.icm", result.AssociatedProfiles[0].DisplayName);
        Assert.AreEqual("route", result.RouteToken);
        Assert.IsFalse(result.CanSetDefault);
    }

    private static WindowsColorProfileProbe Probe(IReadOnlyList<string> profiles,
        string? standard = null, string? extended = null) =>
        new(profiles, standard, extended, DisplayColorProfileScope.CurrentUser, "route");
}
