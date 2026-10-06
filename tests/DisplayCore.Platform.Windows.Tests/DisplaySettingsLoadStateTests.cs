using DisplayCore.Application.Presentation;
using DisplayCore.Core.Displays;

namespace DisplayCore.Platform.Windows.Tests;

[TestClass]
public sealed class DisplaySettingsLoadStateTests
{
    [TestMethod]
    public void Repeated_selection_callbacks_share_one_in_flight_load()
    {
        var state = new DisplaySettingsLoadState();
        var laptop = DisplayIdentity.Create();
        var version = state.TryBegin(laptop)!.Value;
        Assert.IsNull(state.TryBegin(laptop));
        Assert.IsTrue(state.IsCurrent(laptop, version));
        Assert.IsTrue(state.IsLoading);
        Assert.AreEqual(version, state.Version);
    }

    [TestMethod]
    public void Old_selection_completion_cannot_finish_or_publish_new_selection()
    {
        var state = new DisplaySettingsLoadState();
        var laptop = DisplayIdentity.Create();
        var external = DisplayIdentity.Create();
        var oldVersion = state.TryBegin(laptop)!.Value;
        var newVersion = state.TryBegin(external)!.Value;
        state.Complete(oldVersion);
        Assert.IsFalse(state.IsCurrent(laptop, oldVersion));
        Assert.IsTrue(state.IsCurrent(external, newVersion));
        Assert.IsTrue(state.IsLoading);
    }

    [TestMethod]
    public void Laptop_external_laptop_round_trip_rejects_original_laptop_result()
    {
        var state = new DisplaySettingsLoadState();
        var laptop = DisplayIdentity.Create();
        var oldVersion = state.TryBegin(laptop)!.Value;
        state.TryBegin(DisplayIdentity.Create());
        var currentVersion = state.TryBegin(laptop)!.Value;
        Assert.IsFalse(state.IsCurrent(laptop, oldVersion));
        Assert.IsTrue(state.IsCurrent(laptop, currentVersion));
    }

    [TestMethod]
    public void Failed_or_completed_load_can_be_retried_for_the_same_laptop()
    {
        var state = new DisplaySettingsLoadState();
        var laptop = DisplayIdentity.Create();
        var version = state.TryBegin(laptop)!.Value;
        state.Complete(version);
        Assert.IsFalse(state.IsLoading);
        var retryVersion = state.TryBegin(laptop)!.Value;
        Assert.IsTrue(retryVersion > version);
        Assert.IsTrue(state.IsLoading);
    }

    [TestMethod]
    public void Invalidation_rejects_in_flight_result_and_allows_new_load()
    {
        var state = new DisplaySettingsLoadState();
        var laptop = DisplayIdentity.Create();
        var version = state.TryBegin(laptop)!.Value;
        state.Invalidate();
        state.Complete(version);
        Assert.IsFalse(state.IsCurrent(laptop, version));
        Assert.IsFalse(state.IsLoading);
        Assert.IsNull(state.Identity);
        Assert.IsNotNull(state.TryBegin(laptop));
    }
}
