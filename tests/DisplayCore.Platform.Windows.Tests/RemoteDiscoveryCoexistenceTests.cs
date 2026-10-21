using System.Net;
using System.Net.Sockets;
using DisplayCore.Platform.Windows.Remote;
using DisplayCore.Remote;
using Haukcode.Mdns;
using Microsoft.Extensions.Logging.Abstractions;

namespace DisplayCore.Platform.Windows.Tests;

[TestClass]
public sealed class RemoteDiscoveryCoexistenceTests
{
    [TestMethod]
    public async Task Shared_5353_probe_conflicts_reach_builtin_despite_first_specific_listener_opt_in()
    {
        if (Environment.GetEnvironmentVariable("DISPLAYCORE_MDNS_COEXISTENCE_SMOKE") != "1") return;
        var network = (await new WindowsRemoteNetworkCatalog(NullLogger<WindowsRemoteNetworkCatalog>.Instance).GetAsync()).First();
        var name = RemoteHostname.For(Guid.NewGuid()); var group = new IPEndPoint(IPAddress.Parse("224.0.0.251"), 5353);
        using var sink = SharedSocket(network.Address);
        using var defender = SharedSocket(IPAddress.Any);
        defender.JoinMulticastGroup(group.Address, network.Address);
        sink.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, network.Address.GetAddressBytes());
        sink.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastLoopback, true);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var alternate = network.Address.GetAddressBytes(); alternate[3] ^= 1;
        async Task Defend()
        {
            try
            {
                while (true)
                {
                    var packet = await defender.ReceiveAsync(stop.Token);
                    if (!DnsParser.TryParse(packet.Buffer, out var question) || question!.IsResponse || question.Authorities.Count == 0) continue;
                    var matching = question.Questions.FirstOrDefault(q => RemoteMdnsPacket.Matches(q.Name, name));
                    if (matching is null) continue;
                    var destination = ((ushort)matching.Class & 0x8000) != 0 ? packet.RemoteEndPoint : group;
                    await sink.SendAsync(RemoteMdnsPacket.Answer(name, new IPAddress(alternate)), destination);
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
        var worker = Defend();
        var discovery = new WindowsRemoteDiscovery((_, _, _, _) => Task.FromResult<BonjourRemoteRegistration?>(null));
        try { Assert.AreEqual(RemoteDiscoveryOutcome.Conflict, (await discovery.AnnounceAsync(network, name, 48729)).Outcome); }
        finally { stop.Cancel(); await worker; await discovery.WithdrawAsync(); }
    }

    private static UdpClient SharedSocket(IPAddress address)
    {
        var socket = new UdpClient(AddressFamily.InterNetwork);
        socket.Client.ExclusiveAddressUse = false;
        socket.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        socket.Client.Bind(new IPEndPoint(address, 5353));
        return socket;
    }

    [DataTestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task Shared_5353_socket_delivery_characterization_opt_in(bool specific, bool competitorFirst)
    {
        if (Environment.GetEnvironmentVariable("DISPLAYCORE_MDNS_COEXISTENCE_SMOKE") != "1") return;
        var network = (await new WindowsRemoteNetworkCatalog(NullLogger<WindowsRemoteNetworkCatalog>.Instance).GetAsync()).First();
        var name = RemoteHostname.For(Guid.NewGuid());
        var discovery = new WindowsRemoteDiscovery((_, _, _, _) => Task.FromResult<BonjourRemoteRegistration?>(null));
        using var other = new UdpClient(AddressFamily.InterNetwork);
        other.Client.ExclusiveAddressUse = false;
        other.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        void BindOther() => other.Client.Bind(new IPEndPoint(specific ? network.Address : IPAddress.Any, 5353));
        if (competitorFirst) BindOther();
        try
        {
            var result = await discovery.AnnounceAsync(network, name, 48729);
            Console.WriteLine($"Specific={specific}, competitorFirst={competitorFirst}, startup={result.Outcome}, reason={result.Reason}");
            Assert.AreEqual(RemoteDiscoveryOutcome.Announced, result.Outcome, result.Reason);
            if (!competitorFirst) BindOther();
            while (other.Available > 0) await other.ReceiveAsync();
            using var client = new UdpClient(new IPEndPoint(network.Address, 0)); client.Client.Ttl = 255;
            var query = new DnsMessage { Id = 62001 }; query.Questions.Add(new(name, DnsRecordType.A, DnsClass.IN));
            await client.SendAsync(DnsEncoder.Encode(query), new IPEndPoint(network.Address, 5353));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            UdpReceiveResult packet;
            if (specific && competitorFirst)
            {
                await Assert.ThrowsExceptionAsync<OperationCanceledException>(async () => await client.ReceiveAsync(timeout.Token));
                using var ownerDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                while (true)
                {
                    var owned = await other.ReceiveAsync(ownerDeadline.Token);
                    if (!DnsParser.TryParse(owned.Buffer, out var stolen) || stolen!.Id != query.Id) continue;
                    Assert.IsFalse(stolen.IsResponse);
                    Assert.IsTrue(stolen.Questions.Any(q => RemoteMdnsPacket.Matches(q.Name, name)));
                    break;
                }
                Console.WriteLine("UNRESOLVED: Windows delivered the direct query only to the earlier specific listener. This is not a successful direct-query coexistence case.");
            }
            else
            {
                packet = await client.ReceiveAsync(timeout.Token);
                Assert.IsTrue(DnsParser.TryParse(packet.Buffer, out var direct));
                Assert.IsTrue(direct!.Answers.Any(r => r.Type == DnsRecordType.A && r.Data.SequenceEqual(network.Address.GetAddressBytes())));
            }
            // Multicast discovery must continue to work in every shared-port case.
            client.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, network.Address.GetAddressBytes());
            query = new DnsMessage { Id = 62002 }; query.Questions.Add(new(name, DnsRecordType.A, DnsClass.IN));
            await client.SendAsync(DnsEncoder.Encode(query), new IPEndPoint(IPAddress.Parse("224.0.0.251"), 5353));
            using var multicastDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            packet = await client.ReceiveAsync(multicastDeadline.Token);
            Assert.IsTrue(DnsParser.TryParse(packet.Buffer, out var answer));
            Assert.IsTrue(answer!.Answers.Any(r => r.Type == DnsRecordType.A && r.Data.SequenceEqual(network.Address.GetAddressBytes())));
        }
        finally { await discovery.WithdrawAsync(); }
    }
}
