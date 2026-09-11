using DisplayCore.Core.Displays;
using DisplayCore.Core.Profiles;

namespace DisplayCore.Core.Tests;

[TestClass]
public sealed class DisplayProfileTests
{
    [TestMethod]
    public void Negative_positions_and_all_explicit_orientations_are_valid()
    {
        var profile = Profile(Target(primary: true, x: 0, DisplayOrientation.Landscape),
            Target(primary: false, x: -1080, DisplayOrientation.Portrait),
            Target(primary: false, x: 1920, DisplayOrientation.PortraitFlipped));
        Assert.AreEqual(0, DisplayProfileValidator.Validate(profile).Count);
    }

    [TestMethod]
    public void Duplicate_identities_are_rejected()
    {
        var target = Target(primary: true, x: 0, DisplayOrientation.Landscape);
        Assert.IsTrue(DisplayProfileValidator.Validate(Profile(target, target with { Primary = false })).Any(error => error.Contains("duplicate")));
    }

    [TestMethod]
    public void Zero_enabled_displays_are_rejected()
    {
        var target = Target(primary: false, x: 0, DisplayOrientation.Landscape) with { Enabled = false };
        Assert.IsTrue(DisplayProfileValidator.Validate(Profile(target)).Any(error => error.Contains("disable every")));
    }

    [DataTestMethod]
    [DataRow(0)]
    [DataRow(2)]
    public void Zero_or_multiple_primary_displays_are_rejected(int primaryCount)
    {
        var targets = Enumerable.Range(0, Math.Max(2, primaryCount)).Select(index =>
            Target(index < primaryCount, index * 1920, DisplayOrientation.Landscape)).ToArray();
        Assert.IsTrue(DisplayProfileValidator.Validate(Profile(targets)).Any(error => error.Contains("primary")));
    }

    [TestMethod]
    public void Invalid_resolution_refresh_and_orientation_are_rejected()
    {
        var target = Target(true, 0, DisplayOrientation.Unknown) with { Resolution = new(0, 1080), RefreshRate = new(0, 1) };
        var errors = DisplayProfileValidator.Validate(Profile(target));
        Assert.IsTrue(errors.Any(error => error.Contains("resolution")));
        Assert.IsTrue(errors.Any(error => error.Contains("refresh")));
        Assert.IsTrue(errors.Any(error => error.Contains("orientation")));
    }

    [TestMethod]
    public void Canonical_topology_ignores_collection_order_and_uniform_translation()
    {
        var a = DisplayIdentity.Create(); var b = DisplayIdentity.Create();
        var first = DisplayProfileTopology.Create([
            Target(a, true, 0, 0), Target(b, false, 1920, 120)]);
        var translatedAndReordered = DisplayProfileTopology.Create([
            Target(b, false, 2920, 620), Target(a, true, 1000, 500)]);

        Assert.IsTrue(first.IsEquivalentTo(translatedAndReordered));
    }

    [TestMethod]
    public void Non_contiguous_subset_compacts_only_the_excluded_middle_display()
    {
        var a = DisplayIdentity.Create(); var b = DisplayIdentity.Create(); var c = DisplayIdentity.Create();
        var raw = new[]
        {
            Target(a, true, 0, 0),
            Target(b, false, 1920, 0) with { Enabled = false },
            Target(c, false, 3840, 0)
        };

        var normalized = DisplayProfileTopology.NormalizeTargets(raw);

        Assert.AreEqual(new DesktopPosition(1920, 0), normalized.Single(target => target.DisplayId == c).Position);
        Assert.AreEqual(new DesktopPosition(1920, 0), normalized.Single(target => target.DisplayId == b).Position);
        var observed = DisplayProfileTopology.Create([Target(a, true, -1080, 0), Target(c, false, 840, 0)]);
        Assert.IsTrue(DisplayProfileTopology.Create(raw).IsEquivalentTo(observed));
    }

    [TestMethod]
    public void Canonical_topology_preserves_meaningful_spacing_and_overlap()
    {
        var a = DisplayIdentity.Create(); var b = DisplayIdentity.Create();
        var expected = DisplayProfileTopology.Create([Target(a, true, 0, 0), Target(b, false, 1920, 0)]);

        Assert.IsFalse(expected.IsEquivalentTo(DisplayProfileTopology.Create([
            Target(a, true, 0, 0), Target(b, false, 2040, 0)])));
        Assert.IsFalse(expected.IsEquivalentTo(DisplayProfileTopology.Create([
            Target(a, true, 0, 0), Target(b, false, 1800, 0)])));
    }

    [TestMethod]
    public void Canonical_topology_preserves_vertical_relationship_and_ordering()
    {
        var a = DisplayIdentity.Create(); var b = DisplayIdentity.Create();
        var expected = DisplayProfileTopology.Create([Target(a, true, 0, 0), Target(b, false, 1920, 0)]);

        Assert.IsFalse(expected.IsEquivalentTo(DisplayProfileTopology.Create([
            Target(a, true, 0, 0), Target(b, false, 1920, 100)])));
        Assert.IsFalse(expected.IsEquivalentTo(DisplayProfileTopology.Create([
            Target(a, true, 0, 0), Target(b, false, -1920, 0)])));
    }

    [TestMethod]
    public void Canonical_topology_preserves_membership_primary_orientation_and_mode()
    {
        var a = DisplayIdentity.Create(); var b = DisplayIdentity.Create();
        var expected = DisplayProfileTopology.Create([Target(a, true, 0, 0), Target(b, false, 1920, 0)]);

        Assert.IsFalse(expected.IsEquivalentTo(DisplayProfileTopology.Create([Target(a, true, 0, 0)])));
        Assert.IsFalse(expected.IsEquivalentTo(DisplayProfileTopology.Create([
            Target(a, false, 0, 0), Target(b, true, 1920, 0)])));
        Assert.IsFalse(expected.IsEquivalentTo(DisplayProfileTopology.Create([
            Target(a, true, 0, 0), Target(b, false, 1920, 0) with { Orientation = DisplayOrientation.Portrait }])));
        Assert.IsFalse(expected.IsEquivalentTo(DisplayProfileTopology.Create([
            Target(a, true, 0, 0), Target(b, false, 1920, 0) with { Resolution = new(2560, 1440) }])));
    }

    [TestMethod]
    public void Canonical_topology_normalizes_equivalent_refresh_fractions()
    {
        var id = DisplayIdentity.Create();
        var first = DisplayProfileTopology.Create([Target(id, true, 0, 0) with { RefreshRate = new(60000, 1000) }]);
        var second = DisplayProfileTopology.Create([Target(id, true, 500, 200) with { RefreshRate = new(60, 1) }]);

        Assert.IsTrue(first.IsEquivalentTo(second));
    }

    private static DisplayProfileTarget Target(bool primary, int x, DisplayOrientation orientation) =>
        new(DisplayIdentity.Create(), true, primary, new(x, 0), new(1920, 1080), new(60000, 1000), orientation);
    private static DisplayProfileTarget Target(DisplayIdentity id, bool primary, int x, int y) =>
        new(id, true, primary, new(x, y), new(1920, 1080), new(60000, 1000), DisplayOrientation.Landscape);
    private static DisplayProfile Profile(params DisplayProfileTarget[] targets) =>
        new(Guid.NewGuid(), "Fixture", targets, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
}
