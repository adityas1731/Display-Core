using DisplayCore.Application.Displays;
using DisplayCore.Application.Wallpapers;
using DisplayCore.Core.Displays;
using DisplayCore.Platform.Windows.Displays;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;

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
    public async Task Wallpaper_setting_change_refreshes_without_a_display_notification()
    {
        var native = new FakeChanges();
        var wallpaperSettings = new FakeChanges();
        using var source = CreateSource(native, wallpaperSettings, maximumFollowups: 8);
        var callbacks = 0;
        source.Changed += (_, _) =>
        {
            Interlocked.Increment(ref callbacks);
            source.Reconciled(StableSnapshot());
        };

        wallpaperSettings.Raise();
        await WaitUntilAsync(() => Volatile.Read(ref callbacks) >= 2);
        var stoppedAt = Volatile.Read(ref callbacks);
        await Task.Delay(100);

        Assert.AreEqual(2, stoppedAt);
        Assert.AreEqual(stoppedAt, Volatile.Read(ref callbacks));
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

    [TestMethod]
    public async Task Resume_connection_notification_starts_protected_bounded_convergence()
    {
        var native = new FakeChanges();
        using var source = CreateSource(native, maximumFollowups: 2);
        var protectedStarts = 0;
        var callbacks = 0;
        source.ConnectionTransitionStarted += (_, _) => Interlocked.Increment(ref protectedStarts);
        source.Changed += (_, _) =>
        {
            Interlocked.Increment(ref callbacks);
            source.Reconciled(StableSnapshot());
        };

        native.RaiseConnection();
        await WaitUntilAsync(() => Volatile.Read(ref callbacks) >= 2);

        Assert.AreEqual(1, protectedStarts);
        Assert.AreEqual(2, callbacks);
    }

    [TestMethod]
    public void Repeated_connection_notifications_share_one_protected_epoch()
    {
        var native = new FakeChanges();
        using var source = CreateSource(native, maximumFollowups: 2);
        var protectedStarts = 0;
        source.ConnectionTransitionStarted += (_, _) => protectedStarts++;

        native.RaiseConnection();
        native.RaiseConnection();

        Assert.AreEqual(1, protectedStarts,
            "Duplicate Windows notifications in one convergence window must not restart wallpaper protection.");
    }

    [TestMethod]
    public async Task New_connection_after_convergence_starts_a_new_protected_epoch()
    {
        var native = new FakeChanges();
        using var source = CreateSource(native, maximumFollowups: 2);
        var protectedStarts = 0;
        var callbacks = 0;
        source.ConnectionTransitionStarted += (_, _) => Interlocked.Increment(ref protectedStarts);
        source.Changed += (_, _) =>
        {
            Interlocked.Increment(ref callbacks);
            source.Reconciled(StableSnapshot());
        };

        native.RaiseConnection();
        await WaitUntilAsync(() => Volatile.Read(ref callbacks) >= 2);
        native.RaiseConnection();
        await WaitUntilAsync(() => Volatile.Read(ref callbacks) >= 4);

        Assert.AreEqual(2, protectedStarts,
            "A later connection event must be protected after the previous convergence window completes.");
    }

    [TestMethod]
    public async Task Information_logs_use_one_correlated_start_and_completion_per_epoch()
    {
        var native = new FakeChanges();
        var logger = new RecordingLogger<WallpaperRefreshSource>();
        using var source = CreateSource(native, maximumFollowups: 2, logger);
        var callbacks = 0;
        source.Changed += (_, _) =>
        {
            Interlocked.Increment(ref callbacks);
            source.Reconciled(StableSnapshot());
        };

        native.RaiseConnection();
        native.RaiseConnection();
        await WaitUntilAsync(() => Volatile.Read(ref callbacks) >= 3);

        var information = logger.Entries.Where(entry => entry.Level == LogLevel.Information).ToArray();
        Assert.AreEqual(2, information.Length, "One start and one completion entry should describe the epoch.");
        StringAssert.Contains(information[0].Message,
            "WALLPAPER epoch=1 convergence started; trigger=DisplayTopologyChanged; protectionRequested=True.");
        StringAssert.Contains(information[1].Message,
            "WALLPAPER epoch=1 convergence completed;");
    }

    [TestMethod]
    public async Task Exhausted_convergence_announces_exactly_one_final_attempt_then_stops()
    {
        var native = new FakeChanges();
        using var source = CreateSource(native, maximumFollowups: 2);
        var finalAttempts = 0;
        var callbacks = 0;
        source.FinalAttemptStarting += (_, _) => Interlocked.Increment(ref finalAttempts);
        source.Changed += (_, _) =>
        {
            Interlocked.Increment(ref callbacks);
            source.Reconciled(UnstableSnapshot());
        };

        native.RaiseConnection();
        await WaitUntilAsync(() => Volatile.Read(ref callbacks) == 3);
        await Task.Delay(75);

        Assert.AreEqual(1, finalAttempts);
        Assert.AreEqual(3, callbacks);
    }

    [DataTestMethod]
    [DataRow(0x007eu, 0u, null, true)]
    [DataRow(0x0219u, 7u, null, true)]
    [DataRow(0x001au, 20u, null, true)]
    [DataRow(0x0218u, 0x12u, null, true)]
    [DataRow(0x0218u, 7u, null, true)]
    [DataRow(0x001au, 0u, "Control Panel\\Desktop", true)]
    [DataRow(0x001au, 0u, "Environment", false)]
    public void Native_source_recognizes_display_device_and_wallpaper_events(uint message, uint parameter, string? setting, bool expected)
        => Assert.AreEqual(expected, WindowsDisplayChangeSource.IsRelevantMessage(message, parameter, setting));

    [DataTestMethod]
    [DataRow(0x007eu, 0u, true)]
    [DataRow(0x0219u, 0x8000u, true)]
    [DataRow(0x0218u, 0x12u, true)]
    [DataRow(0x001au, 20u, false)]
    public void Native_source_only_marks_connection_and_resume_messages_as_connection_churn(
        uint message, uint parameter, bool expected) =>
        Assert.AreEqual(expected, WindowsDisplayChangeSource.IsConnectionMessage(message, parameter));

    private static WallpaperRefreshSource CreateSource(FakeChanges native, int maximumFollowups,
        ILogger<WallpaperRefreshSource>? logger = null) =>
        new(native, null, null, TimeProvider.System, TimeSpan.FromMilliseconds(15), TimeSpan.FromMilliseconds(15),
            TimeSpan.Zero, requiredStableObservations: 2, maximumFollowups, logger);

    private static WallpaperRefreshSource CreateSource(FakeChanges native, FakeChanges wallpaperSettings,
        int maximumFollowups) =>
        new(native, wallpaperSettings, null, TimeProvider.System, TimeSpan.FromMilliseconds(15),
            TimeSpan.FromMilliseconds(15), TimeSpan.Zero, requiredStableObservations: 2,
            maximumFollowups, logger: null);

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

    private sealed class FakeChanges : IDisplayChangeSource, IDisplayConnectionChangeSource
    {
        public event EventHandler? Changed;
        public event EventHandler? ConnectionChanged;
        public void Raise() => Changed?.Invoke(this, EventArgs.Empty);
        public void RaiseConnection()
        {
            ConnectionChanged?.Invoke(this, EventArgs.Empty);
            Changed?.Invoke(this, EventArgs.Empty);
        }
        public void Dispose() { }
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public ConcurrentQueue<(LogLevel Level, string Message)> Entries { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Entries.Enqueue((logLevel, formatter(state, exception)));
    }
}
