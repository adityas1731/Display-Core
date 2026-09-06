using DisplayCore.Application.Displays;

namespace DisplayCore.Platform.Windows.Tests;

[TestClass]
public sealed class DisplayDiscoveryServiceTests
{
    [TestMethod]
    public async Task Burst_notifications_are_coalesced_and_unsubscribed_on_dispose()
    {
        var changes = new FakeChanges();
        using var service = new DisplayDiscoveryService(new FakeProvider(), changes);
        var notification = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var count = 0;
        service.DisplaysChanged += (_, _) => { Interlocked.Increment(ref count); notification.TrySetResult(); };
        for (var i = 0; i < 20; i++) changes.Raise();
        await notification.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(1, count);
        service.Dispose();
        Assert.IsTrue(changes.Disposed);
        Assert.AreEqual(0, changes.SubscriberCount);
        changes.Raise();
        Assert.AreEqual(1, count);
    }

    [TestMethod]
    public async Task Empty_snapshot_and_provider_error_are_preserved_for_the_ui()
    {
        var provider = new FakeProvider();
        using var service = new DisplayDiscoveryService(provider, new FakeChanges());
        Assert.AreEqual(0, (await service.RefreshAsync()).Displays.Count);
        provider.Fail = true;
        var error = await Assert.ThrowsExceptionAsync<DisplayDiscoveryException>(() => service.RefreshAsync());
        Assert.AreEqual("Native error evidence", error.Message);
    }

    [TestMethod]
    public async Task Manual_refresh_always_invokes_provider_without_a_change_notification()
    {
        var provider = new FakeProvider();
        var changes = new FakeChanges();
        using var service = new DisplayDiscoveryService(provider, changes);

        await service.RefreshAsync();
        await service.RefreshAsync();

        Assert.AreEqual(2, provider.Calls);
        Assert.AreEqual(2, changes.BeginCalls);
    }

    private sealed class FakeChanges : IDisplayChangeSource, IDisplayConvergenceSource
    {
        public event EventHandler? Changed;
        public bool Disposed { get; private set; }
        public int BeginCalls { get; private set; }
        public int SubscriberCount => Changed?.GetInvocationList().Length ?? 0;
        public void Raise() => Changed?.Invoke(this, EventArgs.Empty);
        public void BeginConvergence() => BeginCalls++;
        public void Reconciled(DisplaySnapshot snapshot) { }
        public void Dispose() => Disposed = true;
    }

    private sealed class FakeProvider : IDisplayProvider
    {
        public bool Fail { get; set; }
        public int Calls { get; private set; }
        public Task<DisplaySnapshot> GetDisplaysAsync(CancellationToken cancellationToken = default)
        {
            Calls++;
            return Fail ? Task.FromException<DisplaySnapshot>(new DisplayDiscoveryException("Native error evidence"))
                : Task.FromResult(new DisplaySnapshot(DateTimeOffset.Now, [], []));
        }
    }
}
