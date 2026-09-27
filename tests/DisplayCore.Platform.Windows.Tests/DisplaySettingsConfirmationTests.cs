using DisplayCore.Application.Displays;
using DisplayCore.Application.Presentation;
using DisplayCore.Core.Displays;

namespace DisplayCore.Platform.Windows.Tests;

[TestClass]
public sealed class DisplaySettingsConfirmationTests
{
    [TestMethod]
    public void Countdown_survives_notifications_and_times_out_once()
    {
        var state = new DisplaySettingsConfirmationState();
        state.Start(3);

        state.ObserveTopologyNotification();
        Assert.IsFalse(state.Tick());
        state.ObserveTopologyNotification();
        Assert.IsFalse(state.Tick());
        Assert.IsTrue(state.Tick());

        Assert.AreEqual(DisplaySettingsConfirmationDecision.TimeoutRevert, state.Decision);
        Assert.IsFalse(state.Tick());
    }

    [TestMethod]
    public void Enter_keeps_and_escape_reverts()
    {
        var keep = new DisplaySettingsConfirmationState();
        keep.Start(15);
        Assert.IsTrue(keep.Handle(DisplaySettingsConfirmationKey.Enter));
        Assert.AreEqual(DisplaySettingsConfirmationDecision.Keep, keep.Decision);

        var revert = new DisplaySettingsConfirmationState();
        revert.Start(15);
        Assert.IsTrue(revert.Handle(DisplaySettingsConfirmationKey.Escape));
        Assert.AreEqual(DisplaySettingsConfirmationDecision.ManualRevert, revert.Decision);
    }

    [TestMethod]
    public void Provisional_orientation_is_not_promoted_before_keep()
    {
        var candidate = Candidate();
        candidate.SetOrientation(DisplayOrientation.Portrait);
        var state = new DisplaySettingsConfirmationState();
        state.Start(15);

        Assert.IsTrue(candidate.IsDirty);
        Assert.AreEqual(DisplayOrientation.Portrait, candidate.Orientation);
        Assert.IsTrue(state.IsPending);

        state.Keep();
        candidate.PromoteVerified(Verified(candidate));

        Assert.IsFalse(candidate.IsDirty);
        candidate.Reset();
        Assert.AreEqual(DisplayOrientation.Portrait, candidate.Orientation);
    }

    [TestMethod]
    public void Reset_remains_local_and_separate_from_confirmation_revert()
    {
        var candidate = Candidate();
        candidate.SetOrientation(DisplayOrientation.PortraitFlipped);
        var state = new DisplaySettingsConfirmationState();
        state.Start(15);

        candidate.Reset();

        Assert.AreEqual(DisplayOrientation.Landscape, candidate.Orientation);
        Assert.IsTrue(state.IsPending);
    }

    [TestMethod]
    public void Later_change_uses_the_newly_confirmed_baseline()
    {
        var candidate = Candidate();
        candidate.SetOrientation(DisplayOrientation.Portrait);
        candidate.PromoteVerified(Verified(candidate));

        candidate.SetOrientation(DisplayOrientation.Landscape);
        candidate.Reset();

        Assert.AreEqual(DisplayOrientation.Portrait, candidate.Orientation);
        Assert.IsFalse(candidate.IsDirty);
    }

    private static DisplaySettingsCandidate Candidate()
    {
        var id = new DisplayIdentity(Guid.NewGuid());
        var modes = new DisplayModeCatalogResult([new(new(2560, 1440), new(60, 1))]);
        var target = new DisplayLayoutTarget(id, true, true, new(0, 0), new(0, 0),
            new(2560, 1440), new(60, 1), DisplayOrientation.Landscape);
        return new(new(id, new(2560, 1440), new(60, 1), DisplayOrientation.Landscape,
            modes, new(), [target]));
    }

    private static DisplaySettingsSnapshot Verified(DisplaySettingsCandidate candidate)
    {
        var target = new DisplayLayoutTarget(candidate.DisplayId, true, true,
            new(0, 0), new(0, 0), candidate.Resolution, candidate.RefreshRate,
            candidate.Orientation);
        return new(candidate.DisplayId, candidate.Resolution, candidate.RefreshRate,
            candidate.Orientation,
            new([new(new(2560, 1440), new(60, 1))]), new(), [target]);
    }

}
