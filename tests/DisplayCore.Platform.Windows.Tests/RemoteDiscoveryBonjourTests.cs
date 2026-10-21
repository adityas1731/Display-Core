using System.Net;
using System.Net.Sockets;
using System.Reflection;
using DisplayCore.Platform.Windows.Remote;
using DisplayCore.Remote;
using Haukcode.Mdns;
using Microsoft.Extensions.Logging.Abstractions;

namespace DisplayCore.Platform.Windows.Tests;

[TestClass]
public sealed class RemoteDiscoveryBonjourTests
{
    private const string Hostname = "displaycore-12345678.local";

    [TestMethod]
    public async Task Single_responder_answers_direct_IPv4_A_and_HTTPS_negative_on_selected_LAN_opt_in()
    {
        if (Environment.GetEnvironmentVariable("DISPLAYCORE_MDNS_IDLE_SMOKE") != "1") return;
        var network = (await new WindowsRemoteNetworkCatalog(NullLogger<WindowsRemoteNetworkCatalog>.Instance).GetAsync()).First();
        var hostname = RemoteHostname.For(Guid.NewGuid());
        using var multicast = new UdpClient(AddressFamily.InterNetwork);
        multicast.Client.ExclusiveAddressUse = false;
        multicast.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        multicast.Client.Bind(new IPEndPoint(IPAddress.Any, 5353));
        multicast.JoinMulticastGroup(IPAddress.Parse("224.0.0.251"), network.Address);
        using var client = new UdpClient(new IPEndPoint(network.Address, 0)); client.Client.Ttl = 255;
        var discovery = new WindowsRemoteDiscovery();
        try
        {
            Assert.AreEqual(RemoteDiscoveryOutcome.Announced, (await discovery.AnnounceAsync(network, hostname, 48729)).Outcome);
            var native = typeof(WindowsRemoteDiscovery).GetField("_bonjour", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(discovery);
            var managed = typeof(WindowsRemoteDiscovery).GetField("_publication", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(discovery);
            Assert.IsTrue((native is null) != (managed is null), "Exactly one discovery backend must own the publication.");
            // Admission callback precedes the daemon's initial announcement. The
            // removed resolver call used to introduce an accidental warm-up here.
            // Observe real publication rather than depend on that cache lookup.
            using (var initial = new CancellationTokenSource(TimeSpan.FromSeconds(4)))
                while (true)
                {
                    var packet = await multicast.ReceiveAsync(initial.Token);
                    if (!DnsParser.TryParse(packet.Buffer, out var announcement) || !announcement!.IsResponse) continue;
                    if (announcement.Answers.Concat(announcement.Additionals).Any(r => RemoteMdnsPacket.Matches(r.Name, hostname)
                        && r.Type == DnsRecordType.A && r.Ttl > 0 && r.Data.SequenceEqual(network.Address.GetAddressBytes()))) break;
                }
            var query = new DnsMessage { Id = 60101 };
            query.Questions.Add(new(hostname, DnsRecordType.A, DnsClass.IN));
            await client.SendAsync(DnsEncoder.Encode(query), new IPEndPoint(network.Address, 5353));
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2)))
                while (true)
                {
                    var packet = await client.ReceiveAsync(timeout.Token);
                    if (!DnsParser.TryParse(packet.Buffer, out var reply) || !reply!.IsResponse || reply.Id != query.Id) continue;
                    Assert.IsTrue(reply.Answers.Any(r => RemoteMdnsPacket.Matches(r.Name, hostname) && r.Type == DnsRecordType.A
                        && r.Data.SequenceEqual(network.Address.GetAddressBytes())));
                    break;
                }
            // Drain initial announcements, then check the separately generated negative reply.
            await Task.Delay(1100);
            while (multicast.Available > 0) await multicast.ReceiveAsync();
            query = new DnsMessage { Id = 60165 };
            query.Questions.Add(new(hostname, (DnsRecordType)65, DnsClass.IN_Unicast));
            await client.SendAsync(DnsEncoder.Encode(query), new IPEndPoint(network.Address, 5353));
            // Legacy Bonjour sends a multicast ID-zero NSEC even for a direct legacy
            // query. Observe that socket too; an ephemeral-port-only probe misses it.
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2)))
                while (true)
                {
                    var packet = await multicast.ReceiveAsync(timeout.Token);
                    if (!DnsParser.TryParse(packet.Buffer, out var reply) || !reply!.IsResponse) continue;
                    if (!reply.Answers.Concat(reply.Additionals).Any(r => RemoteMdnsPacket.Matches(r.Name, hostname)
                        && r.Type == DnsRecordType.NSEC && r.Ttl > 0 && r.Data.TakeLast(3).SequenceEqual(new byte[] { 0, 1, 0x40 }))) continue;
                    Assert.IsNull(discovery.Failure); break;
                }
            await discovery.WithdrawAsync();
            Assert.IsNull(typeof(WindowsRemoteDiscovery).GetField("_bonjour", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(discovery));
            Assert.IsNull(typeof(WindowsRemoteDiscovery).GetField("_publication", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(discovery));
            query = new DnsMessage { Id = 60201 }; query.Questions.Add(new(hostname, DnsRecordType.A, DnsClass.IN));
            await client.SendAsync(DnsEncoder.Encode(query), new IPEndPoint(network.Address, 5353));
            using var withdrawn = new CancellationTokenSource(750);
            try
            {
                while (true)
                {
                    var packet = await client.ReceiveAsync(withdrawn.Token);
                    if (!DnsParser.TryParse(packet.Buffer, out var reply) || !reply!.IsResponse || reply.Id != query.Id) continue;
                    Assert.IsFalse(reply.Answers.Any(r => RemoteMdnsPacket.Matches(r.Name, hostname) && r.Ttl > 0),
                        "Withdrawing must remove the daemon's registration too.");
                }
            }
            catch (OperationCanceledException) when (withdrawn.IsCancellationRequested) { }
            Assert.AreEqual(RemoteDiscoveryOutcome.Announced, (await discovery.AnnounceAsync(network, hostname, 48729)).Outcome,
                "The same stable name must be reusable after withdrawal.");
        }
        finally { await discovery.WithdrawAsync(); }
    }

    [TestMethod]
    public async Task Bonjour_optional_absence_releases_resources_without_requiring_installation()
    {
        var api = new Api { Available = false };
        Assert.IsNull(await Start(api));
        Assert.IsTrue(api.Disposed);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Discovery_stale_resolver_cache_does_not_withdraw_current_address_opt_in(bool builtIn)
    {
        if (Environment.GetEnvironmentVariable("DISPLAYCORE_MDNS_IDLE_SMOKE") != "1") return;
        var network = (await new WindowsRemoteNetworkCatalog(NullLogger<WindowsRemoteNetworkCatalog>.Instance).GetAsync()).First();
        var adapter = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces().Single(n => n.Id == network.Id);
        var index = adapter.GetIPProperties().GetIPv4Properties().Index;
        var hostname = RemoteHostname.For(Guid.NewGuid());
        var alternate = network.Address.GetAddressBytes(); alternate[3] ^= 1;
        // Synthetic DNS record only: never assign an adapter address or contact another host.
        await using (var old = await BonjourRemoteRegistration.StartAsync(hostname, index, alternate, default))
        {
            Assert.IsNotNull(old, "This opt-in comparison requires installed Bonjour.");
            var resolved = await Dns.GetHostAddressesAsync(hostname).WaitAsync(TimeSpan.FromSeconds(4));
            Assert.IsTrue(resolved.Contains(new IPAddress(alternate)));
        }
        var discovery = builtIn
            ? new WindowsRemoteDiscovery((_, _, _, _) => Task.FromResult<BonjourRemoteRegistration?>(null))
            : new WindowsRemoteDiscovery();
        using var observer = new UdpClient(AddressFamily.InterNetwork);
        observer.Client.ExclusiveAddressUse = false;
        observer.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        observer.Client.Bind(new IPEndPoint(IPAddress.Any, 5353));
        observer.JoinMulticastGroup(IPAddress.Parse("224.0.0.251"), network.Address);
        try
        {
            var result = await discovery.AnnounceAsync(network, hostname, 48729);
            Assert.AreEqual(RemoteDiscoveryOutcome.Announced, result.Outcome,
                "A cached old address must not withdraw a successfully registered replacement: " + result.Reason);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            while (true)
            {
                var packet = await observer.ReceiveAsync(timeout.Token);
                if (!DnsParser.TryParse(packet.Buffer, out var reply) || !reply!.IsResponse) continue;
                var current = reply.Answers.Concat(reply.Additionals).FirstOrDefault(r => RemoteMdnsPacket.Matches(r.Name, hostname)
                    && r.Type == DnsRecordType.A && r.Data.SequenceEqual(network.Address.GetAddressBytes()) && r.Ttl > 0);
                if (current is null) continue;
                Assert.IsTrue(((ushort)current.Class & 0x8000) != 0, "Replacement announcement must flush cached old addresses.");
                break;
            }
        }
        finally { await discovery.WithdrawAsync(); }
    }

    [DataTestMethod]
    [DataRow(-65548, RemoteDiscoveryOutcome.Conflict)]
    [DataRow(-1, RemoteDiscoveryOutcome.Unavailable)]
    public async Task Native_failure_never_starts_managed_competitor_on_selected_LAN_opt_in(int error, RemoteDiscoveryOutcome expected)
    {
        if (Environment.GetEnvironmentVariable("DISPLAYCORE_MDNS_IDLE_SMOKE") != "1") return;
        var network = (await new WindowsRemoteNetworkCatalog(NullLogger<WindowsRemoteNetworkCatalog>.Instance).GetAsync()).First();
        var api = new Api { Error = error };
        var discovery = new WindowsRemoteDiscovery((name, index, address, ct) =>
            BonjourRemoteRegistration.StartAsync(name, index, address, ct, api));
        try
        {
            Assert.AreEqual(expected, (await discovery.AnnounceAsync(network, RemoteHostname.For(Guid.NewGuid()), 48729)).Outcome);
            Assert.IsTrue(api.Disposed);
            Assert.IsNull(typeof(WindowsRemoteDiscovery).GetField("_publication", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(discovery));
            Assert.IsNull(typeof(WindowsRemoteDiscovery).GetField("_bonjour", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(discovery));
        }
        finally { await discovery.WithdrawAsync(); }
    }

    [TestMethod]
    public async Task Bonjour_registers_only_selected_interface_and_current_A_then_withdraws()
    {
        var api = new Api();
        var registration = await Start(api);
        Assert.IsNotNull(registration); Assert.IsNull(registration.Failure);
        Assert.AreEqual(Hostname, api.Hostname); Assert.AreEqual(7, api.Index);
        CollectionAssert.AreEqual(new byte[] { 192, 168, 50, 20 }, api.Address);
        Assert.IsFalse(api.Disposed);
        await registration.DisposeAsync(); Assert.IsTrue(api.Disposed);
    }

    [DataTestMethod]
    [DataRow(-65548, RemoteDiscoveryOutcome.Conflict)]
    [DataRow(-65563, RemoteDiscoveryOutcome.Unavailable)]
    [DataRow(-1, RemoteDiscoveryOutcome.Unavailable)]
    public async Task Bonjour_callback_failures_are_not_reported_as_success(int error, RemoteDiscoveryOutcome expected)
    {
        var api = new Api { Error = error };
        var registration = await Start(api);
        Assert.IsNotNull(registration); Assert.AreEqual(expected, registration.Failure);
        await registration.DisposeAsync(); Assert.IsTrue(api.Disposed);
    }

    [TestMethod]
    public async Task Bonjour_daemon_disconnect_is_visible_for_automatic_recovery()
    {
        var api = new Api { ThrowProcess = true };
        var registration = await Start(api);
        Assert.IsNotNull(registration);
        for (var i = 0; i < 100 && registration.Failure is null; i++) await Task.Delay(10);
        Assert.AreEqual(RemoteDiscoveryOutcome.Unavailable, registration.Failure);
        await registration.DisposeAsync(); Assert.IsTrue(api.Disposed);
    }

    [TestMethod]
    public async Task Bonjour_cancelling_pending_registration_withdraws_without_leaving_worker()
    {
        var api = new Api { Complete = false };
        using var timeout = new CancellationTokenSource(150);
        await Assert.ThrowsExceptionAsync<TaskCanceledException>(async () =>
            await BonjourRemoteRegistration.StartAsync(Hostname, 7, [192, 168, 50, 20], timeout.Token, api));
        Assert.IsTrue(api.Disposed);
    }

    [TestMethod]
    public async Task Bonjour_ip_change_uses_same_hostname_but_new_address_and_releases_old_connection()
    {
        var oldApi = new Api(); var oldRegistration = await Start(oldApi);
        await oldRegistration!.DisposeAsync();
        var newApi = new Api();
        await using var replacement = await BonjourRemoteRegistration.StartAsync(Hostname, 7, [192, 168, 50, 57], default, newApi);
        Assert.IsNotNull(replacement); Assert.IsTrue(oldApi.Disposed);
        Assert.AreEqual(oldApi.Hostname, newApi.Hostname);
        CollectionAssert.AreEqual(new byte[] { 192, 168, 50, 57 }, newApi.Address);
    }

    [DataTestMethod]
    [DataRow("arbitrary.example", 7, "192.168.50.20")]
    [DataRow(Hostname, 0, "192.168.50.20")]
    [DataRow(Hostname, 7, "8.8.8.8")]
    [DataRow(Hostname, 7, "::1")]
    public async Task Bonjour_invalid_registration_never_reaches_native_API(string hostname, int index, string address)
    {
        var api = new Api();
        await Assert.ThrowsExceptionAsync<ArgumentException>(async () =>
            await BonjourRemoteRegistration.StartAsync(hostname, index, IPAddress.Parse(address).GetAddressBytes(), default, api));
        Assert.IsNull(api.Hostname); Assert.IsTrue(api.Disposed);
    }

    private static Task<BonjourRemoteRegistration?> Start(Api api) =>
        BonjourRemoteRegistration.StartAsync(Hostname, 7, [192, 168, 50, 20], default, api);

    private sealed class Api : BonjourRemoteRegistration.IApi
    {
        internal bool Available = true, Complete = true, ThrowProcess, Disposed;
        internal int Error, Index;
        internal string? Hostname;
        internal byte[] Address = [];
        public bool Register(string hostname, int index, byte[] address, Action<int> callback)
        {
            Hostname = hostname; Index = index; Address = address;
            if (Available && Complete) callback(Error);
            return Available;
        }
        public void Process()
        {
            if (ThrowProcess) throw new IOException("Synthetic daemon disconnect.");
            Thread.Sleep(5);
        }
        public void Dispose() => Disposed = true;
    }
}
