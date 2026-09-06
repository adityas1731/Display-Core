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

    private static DisplayProfileTarget Target(bool primary, int x, DisplayOrientation orientation) =>
        new(DisplayIdentity.Create(), true, primary, new(x, 0), new(1920, 1080), new(60000, 1000), orientation);
    private static DisplayProfile Profile(params DisplayProfileTarget[] targets) =>
        new(Guid.NewGuid(), "Fixture", targets, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
}
