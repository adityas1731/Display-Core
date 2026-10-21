using System.Net;
using System.Net.Sockets;
using System.Reflection;
using DisplayCore.Platform.Windows.Remote;
using DisplayCore.Remote;
using Haukcode.Mdns;
using Microsoft.Extensions.Logging.Abstractions;

namespace DisplayCore.Platform.Windows.Tests;

public sealed partial class RemoteControlTests
{
    [TestMethod]
    public async Task Discovery_round_trip_and_network_loss_preserve_hostname_cookie_and_revocation()
    {
        var f = await Fixture.Create(); var paired = await f.Pair();
        var listener = new Listener(); var networks = new Networks { Items = [Lan()] };
        var discovery = new Discovery();
        await using var controller = new RemoteControlController(f.Authority, listener, networks, discovery: discovery);
        await controller.InitializeAsync();
        var origin = new Uri(controller.Address!); var identity = f.Authority.Preferences.ServerId;
        var jar = new CookieContainer(); jar.Add(origin, new Cookie(RemoteServer.CookieName, paired.Cookie, "/api/v1"));
        foreach (var current in new[] { Lan("192.168.50.57"), Lan(), Lan("192.168.50.57"), Lan() })
        {
            networks.Items = []; await controller.ReconcileAsync();
            Assert.IsFalse(listener.Running); Assert.IsNull(discovery.Current);
            networks.Items = [current]; await controller.ReconcileAsync();
            Assert.AreEqual(current, listener.Last); Assert.AreEqual(current, discovery.Current!.Network);
            Assert.AreEqual(origin, new Uri(controller.Address!));
            Assert.AreEqual(identity, f.Authority.Preferences.ServerId);
            Assert.IsTrue(jar.GetCookieHeader(new Uri(origin, "/api/v1/state")).Contains(paired.Cookie));
            Assert.IsNotNull(await f.Authority.AuthenticateAsync(paired.Cookie));
            Assert.AreEqual(1, f.Authority.Preferences.Devices.Count);
        }
        await f.Authority.RevokeAsync(paired.Device.Id);
        networks.Items = [Lan("192.168.50.57")]; await controller.ReconcileAsync();
        Assert.IsNull(await f.Authority.AuthenticateAsync(paired.Cookie), "Recovery cannot restore revoked authority.");
    }

    [TestMethod]
    public async Task Managed_only_real_absence_restarts_and_answers_direct_A_AAAA_HTTPS_opt_in()
    {
        if (Environment.GetEnvironmentVariable("DISPLAYCORE_MDNS_NO_BONJOUR_SMOKE") != "1") return;
        var network = (await new WindowsRemoteNetworkCatalog(NullLogger<WindowsRemoteNetworkCatalog>.Instance).GetAsync()).First();
        var hostname = RemoteHostname.For(Guid.NewGuid());
        var discovery = new WindowsRemoteDiscovery(); // Real API detection; no injected absence.
        try
        {
            for (var round = 0; round < 3; round++)
            {
                var result = await discovery.AnnounceAsync(network, hostname, 48729);
                Assert.AreEqual(RemoteDiscoveryOutcome.Announced, result.Outcome, result.Reason);
                Assert.IsNull(typeof(WindowsRemoteDiscovery).GetField("_bonjour", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(discovery));
                Assert.IsNotNull(typeof(WindowsRemoteDiscovery).GetField("_publication", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(discovery));
                Assert.AreEqual(RemoteDiscoveryHealth.Responding, await discovery.CheckHealthAsync());
                using var client = new UdpClient(new IPEndPoint(network.Address, 0)); client.Client.Ttl = 255;
                foreach (var type in new[] { DnsRecordType.A, (DnsRecordType)28, (DnsRecordType)65 })
                {
                    var query = new DnsMessage { Id = (ushort)(61000 + (ushort)type) };
                    query.Questions.Add(new(hostname, type, DnsClass.IN));
                    await client.SendAsync(DnsEncoder.Encode(query), new IPEndPoint(network.Address, 5353));
                    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    while (true)
                    {
                        var packet = await client.ReceiveAsync(deadline.Token);
                        if (!DnsParser.TryParse(packet.Buffer, out var reply) || !reply!.IsResponse || reply.Id != query.Id) continue;
                        Assert.IsTrue(reply.Answers.Concat(reply.Additionals).Any(r => r.Type == DnsRecordType.A && RemoteMdnsPacket.Matches(r.Name, hostname)
                            && r.Data.SequenceEqual(network.Address.GetAddressBytes()) && r.Ttl > 0));
                        Assert.IsTrue(reply.Answers.Concat(reply.Additionals).Any(r => r.Type == DnsRecordType.NSEC));
                        break;
                    }
                }
                await discovery.WithdrawAsync();
                Assert.IsNull(typeof(WindowsRemoteDiscovery).GetField("_publication", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(discovery));
                Assert.IsNull(typeof(WindowsRemoteDiscovery).GetField("_networkWatch", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(discovery));
                Assert.AreEqual(RemoteDiscoveryHealth.Unknown, await discovery.CheckHealthAsync());
            }
        }
        finally { await discovery.WithdrawAsync(); }
    }
}
