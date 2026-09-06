using DisplayCore.Application.Displays;
using DisplayCore.Application.Wallpapers;
using DisplayCore.Core.Displays;
using DisplayCore.Platform.Windows.Displays;

namespace DisplayCore.Platform.Windows.Tests;

[TestClass]
public sealed class WallpaperRefreshSourceTests
{
    [TestMethod]
    public async Task Native_change_starts_bounded_followups_and_stable_state_stops_them()
    {
        var native = new FakeChanges();
        using var source = CreateSource(native, maximumFollowups: 8);

        var callbacks = 0;
        source.Changed += (_, _) =>
        {
            Interlocked.Increment(ref callbacks);
            source.Reconciled(StableSnapshot());
        };

        native.Raise();
        await WaitUntilAsync(() => Volatile.Read(ref callbacks) >= 2);
        var stoppedAt = Volatile.Read(ref callbacks);
        await Task.Delay(100);

        Assert.AreEqual(2, stoppedAt, "The native callback and one stable follow-up should complete two-observation convergence.");
        Assert.AreEqual(stoppedAt, Volatile.Read(ref callbacks), "No permanent idle timer may remain active.");
    }

    [TestMethod]
    public async Task Unstable_state_uses_hard_followup_limit_then_goes_idle()
    {
        var native = new FakeChanges();
        using var source = CreateSource(native, maximumFollowups: 3);
        var callbacks = 0;
        source.Changed += (_, _) =>
        {
            Interlocked.Increment(ref callbacks);
            source.Reconciled(UnstableSnapshot());
        };

        native.Raise();
        await WaitUntilAsync(() => Volatile.Read(ref callbacks) == 4);
        await Task.Delay(100);

        Assert.AreEqual(4, Volatile.Read(ref callbacks), "The native callback and exactly three bounded follow-ups are expected.");
    }

    [TestMethod]
    public async Task Multiple_native_notifications_restart_one_bounded_window()
    {
        var native = new FakeChanges();
        using var source = CreateSource(native, maximumFollowups: 2);
        var callbacks = 0;
        source.Changed += (_, _) => Interlocked.Increment(ref callbacks);

        native.Raise();
        native.Raise();
        await WaitUntilAsync(() => Volatile.Read(ref callbacks) == 4);
        await Task.Delay(75);

        Assert.AreEqual(4, Volatile.Read(ref callbacks), "Two notifications share the restarted window and only its two follow-ups run.");
    }

    [DataTestMethod]
    [DataRow(0x007eu, 0u, null, true)]
    [DataRow(0x0219u, 7u, null, true)]
    [DataRow(0x001au, 20u, null, true)]
    [DataRow(0x001au, 0u, "Control Panel\\Desktop", true)]
    [DataRow(0x001au, 0u, "Environment", false)]
    public void Native_source_recognizes_display_device_and_wallpaper_events(uint message, uint parameter, string? setting, bool expected)
        => Assert.AreEqual(expected, WindowsDisplayChangeSource.IsRelevantMessage(message, parameter, setting));

    private static WallpaperRefreshSource CreateSource(FakeChanges native, int maximumFollowups) =>
        new(native, null, TimeProvider.System, TimeSpan.FromMilliseconds(15), TimeSpan.FromMilliseconds(15),
            TimeSpan.Zero, requiredStableObservations: 2, maximumFollowups);

    private static DisplaySnapshot StableSnapshot() => Snapshot(WallpaperRestoreState.Current);
    private static DisplaySnapshot UnstableSnapshot() => Snapshot(WallpaperRestoreState.Pending);
    private static DisplaySnapshot Snapshot(WallpaperRestoreState state)
    {
        var display = new DetectedDisplay(1, "Fixture", "path", true, true, new(1920, 1080), new(60, 1),
            new(0, 0), DisplayOrientation.Landscape, DisplayConnection.DisplayPort, null, null);
        var entry = new DisplayEntry(display, [])
        {
            Wallpaper = new(null, null, "Fixture mapping", true, state, null)
        };
        return new(DateTimeOffset.UtcNow, [entry], []);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (!condition() && DateTime.UtcNow < deadline) await Task.Delay(5);
        Assert.IsTrue(condition(), "Timed out waiting for bounded scheduler callbacks.");
    }

    private sealed class FakeChanges : IDisplayChangeSource
    {
        public event EventHandler? Changed;
        public void Raise() => Changed?.Invoke(this, EventArgs.Empty);
        public void Dispose() { }
    }
}
