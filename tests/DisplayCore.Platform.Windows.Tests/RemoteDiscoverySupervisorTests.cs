using System.Net;
using System.Net.Sockets;
using DisplayCore.Platform.Windows.Remote;
using DisplayCore.Remote;

namespace DisplayCore.Platform.Windows.Tests;

public sealed partial class RemoteControlTests
{
    private sealed class DiscoveryTime : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => _now;
        internal void Advance(int seconds) => _now = _now.AddSeconds(seconds);
    }

    [TestMethod]
    public async Task Discovery_same_address_network_epoch_recovers_without_restarting_HTTP_or_pairing()
    {
        var f = await Fixture.Create(); var paired = await f.Pair();
        var discovery = new Discovery(); var listener = new Listener();
        await using var controller = new RemoteControlController(f.Authority, listener, new Networks { Items = [Lan()] }, discovery: discovery);
        await controller.InitializeAsync(); await controller.InitializeAsync();
        var hostname = controller.Hostname; var origin = controller.Address; var starts = listener.Starts; var stops = listener.Stops;
        var identity = f.Authority.Preferences.ServerId;
        discovery.NetworkGeneration++;
        await Task.WhenAll(controller.ReconcileAsync(), controller.ReconcileAsync(), controller.ReconcileAsync());
        Assert.AreEqual(2, discovery.Attempts.Count);
        Assert.AreEqual(starts, listener.Starts); Assert.AreEqual(stops, listener.Stops);
        Assert.AreEqual(hostname, controller.Hostname); Assert.AreEqual(origin, controller.Address);
        Assert.AreEqual(identity, f.Authority.Preferences.ServerId);
        Assert.IsNotNull(await f.Authority.AuthenticateAsync(paired.Cookie));
        await f.Authority.RevokeAsync(paired.Device.Id);
        discovery.NetworkGeneration++; await controller.ReconcileAsync();
        Assert.IsNull(await f.Authority.AuthenticateAsync(paired.Cookie));
    }

    [TestMethod]
    public async Task Discovery_epoch_revalidates_Private_network_before_republishing()
    {
        var f = await Fixture.Create(); var discovery = new Discovery(); var listener = new Listener();
        var networks = new Networks { Items = [Lan()] };
        await using var controller = new RemoteControlController(f.Authority, listener, networks, discovery: discovery);
        await controller.InitializeAsync();
        discovery.NetworkGeneration++; networks.Items = [Lan() with { PrivateNetwork = false }];
        await controller.ReconcileAsync();
        Assert.AreEqual(1, discovery.Attempts.Count); Assert.IsFalse(listener.Running); Assert.IsNull(discovery.Current);
    }

    [TestMethod]
    public async Task Discovery_event_during_registration_is_not_marked_reconciled()
    {
        var f = await Fixture.Create(); var discovery = new Discovery();
        discovery.BeforeResult = () => { discovery.NetworkGeneration++; discovery.BeforeResult = null; };
        await using var controller = new RemoteControlController(f.Authority, new Listener(), new Networks { Items = [Lan()] }, discovery: discovery);
        await controller.InitializeAsync(); await controller.ReconcileAsync();
        Assert.AreEqual(2, discovery.Attempts.Count);
        await controller.ReconcileAsync(); Assert.AreEqual(2, discovery.Attempts.Count);
    }

    [TestMethod]
    public async Task Discovery_health_requires_consecutive_misses_and_recovers_only_once_per_epoch()
    {
        var f = await Fixture.Create(); var discovery = new Discovery { Health = RemoteDiscoveryHealth.NoResponse };
        var listener = new Listener(); var time = new DiscoveryTime();
        await using var controller = new RemoteControlController(f.Authority, listener, new Networks { Items = [Lan()] }, discovery: discovery, timeProvider: time);
        await controller.InitializeAsync(); var origin = controller.Address; var starts = listener.Starts;
        time.Advance(30); await controller.ReconcileAsync();
        time.Advance(5); await controller.ReconcileAsync();
        Assert.AreEqual(1, discovery.Attempts.Count); Assert.IsTrue(controller.HostnameAdvertised);
        discovery.Health = RemoteDiscoveryHealth.Responding; time.Advance(5); await controller.ReconcileAsync();
        discovery.Health = RemoteDiscoveryHealth.NoResponse;
        for (var i = 0; i < 3; i++) { time.Advance(30); await controller.ReconcileAsync(); }
        Assert.AreEqual(2, discovery.Attempts.Count);
        for (var i = 0; i < 8; i++) { time.Advance(30); await controller.ReconcileAsync(); }
        Assert.AreEqual(2, discovery.Attempts.Count); Assert.AreEqual(starts, listener.Starts); Assert.AreEqual(origin, controller.Address);
        discovery.NetworkGeneration++; await controller.ReconcileAsync();
        for (var i = 0; i < 3; i++) { time.Advance(30); await controller.ReconcileAsync(); }
        Assert.AreEqual(4, discovery.Attempts.Count);
    }

    [DataTestMethod]
    [DataRow(RemoteDiscoveryHealth.OtherResponderPresent)] [DataRow(RemoteDiscoveryHealth.Unknown)]
    public async Task Discovery_health_uncertainty_and_other_exact_owner_do_not_withdraw_or_rename(RemoteDiscoveryHealth health)
    {
        var f = await Fixture.Create(); var discovery = new Discovery { Health = health }; var time = new DiscoveryTime();
        await using var controller = new RemoteControlController(f.Authority, new Listener(), new Networks { Items = [Lan()] }, discovery: discovery, timeProvider: time);
        await controller.InitializeAsync(); var name = controller.Hostname;
        for (var i = 0; i < 6; i++) { time.Advance(30); await controller.ReconcileAsync(); }
        Assert.AreEqual(1, discovery.Attempts.Count); Assert.AreEqual(name, controller.Hostname); Assert.IsTrue(controller.HostnameAdvertised);
    }

    [TestMethod]
    public async Task Discovery_failed_health_recovery_waits_for_network_epoch_instead_of_republishing_forever()
    {
        var f = await Fixture.Create(); var discovery = new Discovery { Health = RemoteDiscoveryHealth.NoResponse }; var time = new DiscoveryTime();
        await using var controller = new RemoteControlController(f.Authority, new Listener(), new Networks { Items = [Lan()] }, discovery: discovery, timeProvider: time);
        await controller.InitializeAsync(); var name = controller.Hostname;
        discovery.Fails = true;
        for (var i = 0; i < 10; i++) { time.Advance(60); await controller.ReconcileAsync(); }
        Assert.AreEqual(2, discovery.Attempts.Count); Assert.AreEqual(name, controller.Hostname);
        discovery.Fails = false; discovery.NetworkGeneration++; await controller.ReconcileAsync();
        Assert.AreEqual(3, discovery.Attempts.Count); Assert.IsTrue(controller.HostnameAdvertised);
    }

    [TestMethod]
    public void Discovery_network_epoch_coalesces_bursts_and_retains_pending_same_address_event()
    {
        var time = new DiscoveryTime(); var epoch = new RemoteDiscoveryNetworkEpoch(time);
        epoch.Signal(); epoch.Signal(); Assert.AreEqual(0L, epoch.Generation);
        time.Advance(1); Assert.AreEqual(1L, epoch.Generation); Assert.AreEqual(1L, epoch.Generation);
        epoch.Signal(); time.Advance(1); Assert.AreEqual(2L, epoch.Generation);
    }

    [TestMethod]
    public void Discovery_Windows_notification_registration_and_repeated_disposal_are_supported()
    {
        // Subscribe/unsubscribe only. No network, power or service state is changed.
        using var watch = new WindowsDiscoveryNetworkWatch(1, 1, () => { });
        watch.Dispose();
    }

    [TestMethod]
    public void Discovery_notification_filters_interfaces_and_resume_and_ignores_callbacks_after_disposal()
    {
        var observed = 0;
        using var watch = new WindowsDiscoveryNetworkWatch(12345, 12346, () => observed++);
        watch.Notify(0); watch.Notify(42); watch.NotifyPower(4);
        Assert.AreEqual(0, observed);
        watch.Notify(12345); watch.Notify(12346); watch.NotifyPower(7); watch.NotifyPower(18);
        Assert.AreEqual(4, observed);
        watch.Dispose();
        watch.Notify(12345); watch.NotifyPower(18);
        Assert.AreEqual(4, observed);
    }

    [TestMethod]
    public async Task Discovery_health_observer_failure_does_not_stop_HTTP_or_withdraw_publication()
    {
        var f = await Fixture.Create(); var discovery = new Discovery { HealthThrows = true };
        var listener = new Listener(); var time = new DiscoveryTime();
        await using var controller = new RemoteControlController(f.Authority, listener, new Networks { Items = [Lan()] }, discovery: discovery, timeProvider: time);
        await controller.InitializeAsync(); var starts = listener.Starts; var stops = listener.Stops;
        for (var i = 0; i < 6; i++) { time.Advance(30); await controller.ReconcileAsync(); }
        Assert.AreEqual(6, discovery.HealthChecks); Assert.AreEqual(1, discovery.Attempts.Count);
        Assert.IsTrue(controller.HostnameAdvertised); Assert.IsTrue(listener.Running);
        Assert.AreEqual(starts, listener.Starts); Assert.AreEqual(stops, listener.Stops);
    }

    [TestMethod]
    public void Discovery_health_rejects_unsolicited_cached_wrong_source_and_wrong_address_answers()
    {
        var address = IPAddress.Parse("192.168.50.10"); var name = RemoteHostname.For(Guid.NewGuid());
        UdpReceiveResult Reply(ushort id, IPAddress source, IPAddress answer, uint ttl = 120) =>
            new(RemoteMdnsPacket.Answer(name, answer, ttl, id), new IPEndPoint(source, 5353));
        Assert.IsTrue(RemoteDiscoveryHealthProbe.Matches(Reply(413, address, address), address, name, 413));
        Assert.IsFalse(RemoteDiscoveryHealthProbe.Matches(Reply(0, address, address), address, name, 413));
        Assert.IsFalse(RemoteDiscoveryHealthProbe.Matches(Reply(414, address, address), address, name, 413));
        Assert.IsFalse(RemoteDiscoveryHealthProbe.Matches(Reply(413, IPAddress.Loopback, address), address, name, 413));
        Assert.IsFalse(RemoteDiscoveryHealthProbe.Matches(Reply(413, address, IPAddress.Parse("192.168.50.57")), address, name, 413));
        Assert.IsFalse(RemoteDiscoveryHealthProbe.Matches(Reply(413, address, address, 0), address, name, 413));
    }
}
