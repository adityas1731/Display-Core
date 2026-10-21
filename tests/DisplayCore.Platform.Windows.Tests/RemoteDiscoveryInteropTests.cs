using System.Collections.Concurrent;
using System.Diagnostics.Tracing;
using System.Net;
using System.Net.Sockets;
using DisplayCore.Platform.Windows.Remote;
using Haukcode.Mdns;

namespace DisplayCore.Platform.Windows.Tests;

public sealed partial class RemoteControlTests
{
    [DataTestMethod]
    [DataRow(false)] [DataRow(true)]
    public void Discovery_reply_socket_sets_both_unicast_and_multicast_hop_limits(bool ipv6)
    {
        using var socket = new Socket(ipv6 ? AddressFamily.InterNetworkV6 : AddressFamily.InterNetwork,
            SocketType.Dgram, ProtocolType.Udp);
        // No bind, firewall rule, packet send or production publication is required.
        WindowsRemoteDiscovery.ConfigureReplyHopLimits(socket);
        Assert.AreEqual((short)255, socket.Ttl, "Direct QU replies need the mDNS hop limit too.");
        Assert.AreEqual(255, (int)socket.GetSocketOption(ipv6 ? SocketOptionLevel.IPv6 : SocketOptionLevel.IP,
            SocketOptionName.MulticastTimeToLive)!);
        Assert.IsNull(socket.LocalEndPoint);
    }

    [DataTestMethod]
    [DataRow(1, 255)] [DataRow(28, 255)] [DataRow(65, 255)] [DataRow(255, 255)]
    [DataRow(1, 33023)] [DataRow(28, 33023)]
    public void Discovery_owned_hostname_accepts_wildcard_class_queries_without_claiming_other_classes(int type, int questionClass)
    {
        const string host = "displaycore-12345678.local";
        var peer = new IPEndPoint(IPAddress.Parse("192.168.50.20"), 5353);
        var group = new IPEndPoint(IPAddress.Parse("224.0.0.251"), 5353);
        var query = new DnsMessage(); query.Questions.Add(new(host, (DnsRecordType)type, (DnsClass)questionClass));
        var reply = RemoteMdnsReplies.Plan(query, host, Lan().Address, peer, group, 0);
        Assert.IsNotNull(reply);
        Assert.IsTrue(RemoteMdnsPacket.TryRead(reply.Packet, out var answer));
        Assert.IsTrue(answer!.Answers.All(r => ((ushort)r.Class & 0x7fff) == 1));
        Assert.AreEqual(Lan().Address, DnsParser.ParseA(answer.Answers.Single(r => r.Type == DnsRecordType.A).Data));
        Assert.IsFalse(answer.Answers.Any(r => (ushort)r.Type == 28));
        query.Questions.Clear(); query.Questions.Add(new("other.local", (DnsRecordType)type, (DnsClass)questionClass));
        Assert.IsNull(RemoteMdnsReplies.Plan(query, host, Lan().Address, peer, group, 0));
    }

    [DataTestMethod]
    [DataRow(false)] [DataRow(true)]
    public void Discovery_cold_QU_reply_survives_multicast_loss_and_preserves_cache_refresh(bool ipv6)
    {
        const string host = "displaycore-12345678.local";
        var peer = new IPEndPoint(IPAddress.Parse(ipv6 ? "fe80::1234%5" : "192.168.50.20"), 5353);
        var group = new IPEndPoint(IPAddress.Parse(ipv6 ? "ff02::fb%5" : "224.0.0.251"), 5353);
        var query = new DnsMessage();
        query.Questions.Add(new(host, DnsRecordType.A, DnsClass.IN_Unicast));
        query.Questions.Add(new(host, (DnsRecordType)28, DnsClass.IN_Unicast));
        var reply = RemoteMdnsReplies.Plan(query, host, Lan().Address, peer, group, 120_000);
        Assert.IsNotNull(reply);
        // Dropping the optional multicast refresh must not discard the actual client's first answer.
        Assert.AreEqual(peer, reply.Destination);
        Assert.AreEqual(group, reply.CacheRefresh);
        Assert.IsTrue(RemoteMdnsPacket.TryRead(reply.Packet, out var answer));
        Assert.AreEqual((ushort)0, answer!.Id);
        Assert.AreEqual(1, answer.Answers.Count(r => r.Type == DnsRecordType.NSEC));
        Assert.AreEqual(Lan().Address, DnsParser.ParseA(answer.Answers.Single(r => r.Type == DnsRecordType.A).Data));
        query.Authorities.Add(new(host, DnsRecordType.A, DnsClass.IN, 120, DnsEncoder.BuildA(Lan().Address)));
        Assert.IsNull(RemoteMdnsReplies.Plan(query, host, Lan().Address, peer, group, 120_000)!.CacheRefresh,
            "Probe defense must stay a direct reply, not an unsolicited refresh chain.");
    }

    [TestMethod]
    public void Discovery_runtime_events_contain_only_numeric_protocol_metadata()
    {
        using var listener = new DiscoveryEventListener();
        RemoteDiscoveryEvents.Log.Query(2, 28, 32769); RemoteDiscoveryEvents.Log.Reply(2, 1); RemoteDiscoveryEvents.Log.Datagram(2, 3);
        var events = listener.Items.Where(e => e.EventId is 1 or 2 or 3).ToArray();
        Assert.AreEqual(3, events.Length);
        CollectionAssert.AreEqual(new[] { "family", "type", "questionClass", "self" }, events[0].PayloadNames!.ToArray());
        CollectionAssert.AreEqual(new[] { "family", "unicast" }, events[1].PayloadNames!.ToArray());
        CollectionAssert.AreEqual(new[] { "family", "stage", "self" }, events[2].PayloadNames!.ToArray());
        Assert.IsTrue(events.All(e => e.Payload!.All(v => v is int)));
    }

    private sealed class DiscoveryEventListener : EventListener
    {
        internal readonly ConcurrentQueue<EventWrittenEventArgs> Items = new();
        protected override void OnEventSourceCreated(EventSource source)
        { if (source.Name == "DisplayCore-RemoteDiscovery") EnableEvents(source, EventLevel.Informational); }
        protected override void OnEventWritten(EventWrittenEventArgs args) => Items.Enqueue(args);
    }
}
