using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using DisplayCore.Platform.Windows.Remote;
using DisplayCore.Remote;
using Haukcode.Mdns;

namespace DisplayCore.Platform.Windows.Tests;

public sealed partial class RemoteControlTests
{
    [TestMethod]
    public async Task Discovery_different_known_answer_subsets_do_not_lose_needed_records_when_coalesced()
    {
        using var queue = new RemoteMdnsReplies();
        var negativeOnly = RemoteMdnsReplies.Plan(DeferredQuestion(), DeferredHost, Lan().Address,
            DeferredPeer, DeferredGroup, 0, RemoteMdnsKnowledge.Address)!;
        var addressOnly = RemoteMdnsReplies.Plan(DeferredQuestion(), DeferredHost, Lan().Address,
            DeferredPeer, DeferredGroup, 0, RemoteMdnsKnowledge.Negative)!;
        Assert.AreEqual(negativeOnly.Destination, addressOnly.Destination);
        Assert.IsTrue(queue.TryAdd(negativeOnly)); Assert.IsTrue(queue.TryAdd(negativeOnly)); Assert.IsTrue(queue.TryAdd(addressOnly));
        Assert.AreEqual(negativeOnly, await queue.TakeAsync(default)); Assert.AreEqual(addressOnly, await queue.TakeAsync(default));
        using var stop = new CancellationTokenSource(); stop.Cancel();
        await Assert.ThrowsExceptionAsync<TaskCanceledException>(() => queue.TakeAsync(stop.Token));
    }

    [TestMethod]
    public async Task Discovery_TC_idle_worker_cancels_without_a_query_or_polling()
    {
        using var pending = new RemoteMdnsDeferredQueries();
        using var stop = new CancellationTokenSource();
        var waiting = pending.WaitReadyAsync(stop.Token); Assert.IsFalse(waiting.IsCompleted);
        stop.Cancel(); await Assert.ThrowsExceptionAsync<OperationCanceledException>(async () => await waiting);
    }
    private const string DeferredHost = "displaycore-12345678.local";
    private static readonly IPEndPoint DeferredPeer = new(IPAddress.Parse("192.168.50.20"), 5353);
    private static readonly IPEndPoint DeferredGroup = new(IPAddress.Parse("224.0.0.251"), 5353);
    private static DnsMessage DeferredQuestion(DnsClass questionClass = DnsClass.IN)
    { var message = new DnsMessage(); message.Questions.Add(new(DeferredHost, DnsRecordType.A, questionClass)); return message; }

    [TestMethod]
    public void Discovery_complete_TC_query_is_valid_but_truncated_response_and_incomplete_frames_are_not()
    {
        var packet = DnsEncoder.Encode(DeferredQuestion()); packet[2] |= 2;
        Assert.IsTrue(RemoteMdnsPacket.TryRead(packet, out var query)); Assert.IsFalse(query!.IsResponse);
        Assert.IsFalse(RemoteMdnsPacket.TryRead(packet[..^1], out _));
        packet[2] |= 0x80; Assert.IsFalse(RemoteMdnsPacket.TryRead(packet, out _));
        packet[2] = 0x0a; Assert.IsFalse(RemoteMdnsPacket.TryRead(packet, out _), "TC is not permission for another opcode.");
    }

    [DataTestMethod]
    [DataRow(400)] [DataRow(500)]
    public void Discovery_TC_waits_its_known_answer_window_without_delaying_another_peer(int delay)
    {
        var pending = new RemoteMdnsDeferredQueries();
        Assert.IsTrue(pending.Observe(DeferredQuestion(), true, DeferredHost, Lan().Address, DeferredPeer, DeferredGroup, 1000, delay));
        Assert.AreEqual(0, pending.TakeReady(1000 + delay - 1).Count);
        var other = new IPEndPoint(IPAddress.Parse("192.168.50.21"), 5353);
        Assert.IsFalse(pending.Observe(DeferredQuestion(), false, DeferredHost, Lan().Address, other, DeferredGroup, 1100, delay));
        Assert.IsNotNull(RemoteMdnsReplies.Plan(DeferredQuestion(), DeferredHost, Lan().Address, other, DeferredGroup, 0));
        var ready = pending.TakeReady(1000 + delay); Assert.AreEqual(1, ready.Count);
        Assert.AreEqual(DeferredPeer, ready[0].Peer); Assert.AreEqual(0, pending.TakeReady(3000).Count);
    }

    [TestMethod]
    public void Discovery_TC_continuations_suppress_only_matching_fresh_records_and_honor_mixed_QM()
    {
        var pending = new RemoteMdnsDeferredQueries();
        pending.Observe(DeferredQuestion(DnsClass.IN_Unicast), true, DeferredHost, Lan().Address, DeferredPeer, DeferredGroup, 0, 450);
        var continuation = new DnsMessage();
        continuation.Answers.Add(new(DeferredHost, DnsRecordType.A, DnsClass.IN, 60, Lan().Address.GetAddressBytes()));
        Assert.IsTrue(pending.Observe(continuation, false, DeferredHost, Lan().Address, DeferredPeer, DeferredGroup, 100, 450));
        Assert.IsTrue(pending.Observe(DeferredQuestion(), false, DeferredHost, Lan().Address, DeferredPeer, DeferredGroup, 200, 450));
        var ready = pending.TakeReady(450).Single();
        var reply = RemoteMdnsReplies.Plan(ready.Query, DeferredHost, Lan().Address, ready.Peer, ready.Group, 0, ready.Knowledge);
        Assert.IsNotNull(reply); Assert.AreEqual(DeferredGroup, reply.Destination);
        Assert.IsTrue(RemoteMdnsPacket.TryRead(reply.Packet, out var answer));
        Assert.AreEqual(1, answer!.Answers.Count); Assert.AreEqual(DnsRecordType.NSEC, answer.Answers[0].Type);
    }

    [TestMethod]
    public void Discovery_TC_other_peer_or_transport_cannot_suppress_or_extend_a_batch()
    {
        var pending = new RemoteMdnsDeferredQueries();
        pending.Observe(DeferredQuestion(), true, DeferredHost, Lan().Address, DeferredPeer, DeferredGroup, 0, 400);
        var known = new DnsMessage(); known.Answers.Add(new(DeferredHost, DnsRecordType.A, DnsClass.IN, 120, Lan().Address.GetAddressBytes()));
        Assert.IsFalse(pending.Observe(known, true, DeferredHost, Lan().Address, new(DeferredPeer.Address, 5354), DeferredGroup, 300, 500));
        Assert.IsFalse(pending.Observe(known, true, DeferredHost, Lan().Address, new(IPAddress.Parse("192.168.50.21"), 5353), DeferredGroup, 300, 500));
        var peer6 = new IPEndPoint(IPAddress.Parse("fe80::1234%5"), 5353);
        var group6 = new IPEndPoint(IPAddress.Parse("ff02::fb%5"), 5353);
        Assert.IsFalse(pending.Observe(known, true, DeferredHost, Lan().Address, peer6, group6, 100, 500));
        Assert.IsTrue(pending.Observe(DeferredQuestion(), true, DeferredHost, Lan().Address, peer6, group6, 100, 500));
        var foreign = DeferredQuestion(); foreign.Questions[0] = foreign.Questions[0] with { Name = "other.local" };
        Assert.IsFalse(pending.Observe(foreign, true, DeferredHost, Lan().Address, DeferredPeer, DeferredGroup, 350, 500));
        var ready = pending.TakeReady(400).Single(); Assert.AreEqual(RemoteMdnsKnowledge.None, ready.Knowledge);
        var ready6 = pending.TakeReady(600).Single(); Assert.AreEqual(peer6, ready6.Peer);
        Assert.AreEqual(RemoteMdnsKnowledge.None, ready6.Knowledge);
    }

    [TestMethod]
    public void Discovery_TC_memory_and_lifetime_are_bounded_despite_repeated_truncation()
    {
        var pending = new RemoteMdnsDeferredQueries();
        for (var i = 0; i <= RemoteMdnsDeferredQueries.Capacity; i++)
            Assert.IsTrue(pending.Observe(DeferredQuestion(), true, DeferredHost, Lan().Address,
                new(IPAddress.Parse($"192.168.50.{20 + i}"), 5353), DeferredGroup, 0, 500));
        for (var now = 100; now <= 1900; now += 100)
            pending.Observe(DeferredQuestion(), true, DeferredHost, Lan().Address, DeferredPeer, DeferredGroup, now, 500);
        Assert.AreEqual(RemoteMdnsDeferredQueries.Capacity - 1, pending.TakeReady(1999).Count);
        Assert.AreEqual(1, pending.TakeReady(2000).Count);
        Assert.IsTrue(pending.Observe(DeferredQuestion(), true, DeferredHost, Lan().Address, DeferredPeer, DeferredGroup, 2001, 400));
        Assert.AreEqual(1, pending.TakeReady(2401).Count);
    }

    [DataTestMethod]
    [DataRow(0, 2)] [DataRow(1, 1)] [DataRow(2, 1)] [DataRow(3, 0)]
    public void Discovery_known_answers_suppress_matching_records_individually(int known, int remaining)
    {
        var query = DeferredQuestion();
        if ((known & 1) != 0) query.Answers.Add(new(DeferredHost, DnsRecordType.A, DnsClass.IN, 60, Lan().Address.GetAddressBytes()));
        if ((known & 2) != 0) query.Answers.Add(new(DeferredHost, DnsRecordType.NSEC, DnsClass.IN, 120, RemoteMdnsPacket.NegativeData(DeferredHost)));
        var reply = RemoteMdnsReplies.Plan(query, DeferredHost, Lan().Address, DeferredPeer, DeferredGroup, 0);
        if (remaining == 0) Assert.IsNull(reply);
        else { Assert.IsNotNull(reply); RemoteMdnsPacket.TryRead(reply.Packet, out var message); Assert.AreEqual(remaining, message!.Answers.Count); }
        Assert.IsNotNull(RemoteMdnsReplies.Plan(query, DeferredHost, Lan().Address, new(DeferredPeer.Address, 55000), DeferredGroup, 0),
            "Legacy DNS replies cannot depend on an mDNS continuation protocol.");
    }

    [TestMethod]
    public void Discovery_stale_foreign_malformed_known_answers_do_not_suppress_or_claim_authority()
    {
        var query = DeferredQuestion();
        query.Answers.Add(new(DeferredHost, DnsRecordType.A, DnsClass.IN, 59, Lan().Address.GetAddressBytes()));
        query.Answers.Add(new(DeferredHost, DnsRecordType.A, DnsClass.IN, 120, IPAddress.Parse("192.168.50.99").GetAddressBytes()));
        query.Answers.Add(new("other.local", DnsRecordType.A, DnsClass.IN, 120, Lan().Address.GetAddressBytes()));
        query.Answers.Add(new(DeferredHost, DnsRecordType.NSEC, DnsClass.IN, 120, [0, 1, 0x40]));
        Assert.AreEqual(RemoteMdnsKnowledge.None, RemoteMdnsDeferredQueries.Knowledge(query, DeferredHost, Lan().Address));
        Assert.IsFalse(RemoteMdnsPacket.Conflicts(query, DeferredHost, Lan().Address));
        var probe = DeferredQuestion(); probe.Authorities.Add(new(DeferredHost, DnsRecordType.A, DnsClass.IN, 120, Lan().Address.GetAddressBytes()));
        var pending = new RemoteMdnsDeferredQueries();
        Assert.IsFalse(pending.Observe(probe, true, DeferredHost, Lan().Address, DeferredPeer, DeferredGroup, 0, 450));
        Assert.IsNotNull(RemoteMdnsReplies.Plan(probe, DeferredHost, Lan().Address, DeferredPeer, DeferredGroup, 0, RemoteMdnsKnowledge.Both));
    }

    [DataTestMethod]
    [DataRow(false)] [DataRow(true)]
    public async Task Discovery_TC_wire_query_receives_negative_answer_after_known_answer_window_is_opt_in(bool ipv6)
    {
        if (Environment.GetEnvironmentVariable("DISPLAYCORE_MDNS_IDLE_SMOKE") != "1")
        { TestContext.WriteLine("Selected-LAN TC wire regression not requested."); return; }
        var network = (await new WindowsRemoteNetworkCatalog(new CaptureLog<WindowsRemoteNetworkCatalog>()).GetAsync()).FirstOrDefault();
        Assert.IsNotNull(network);
        var adapter = NetworkInterface.GetAllNetworkInterfaces().Single(n => n.Id == network.Id);
        var index = ipv6 ? adapter.GetIPProperties().GetIPv6Properties().Index : adapter.GetIPProperties().GetIPv4Properties().Index;
        var hostname = RemoteHostname.For(Guid.NewGuid());
        using var client = new UdpClient(ipv6 ? AddressFamily.InterNetworkV6 : AddressFamily.InterNetwork);
        if (ipv6) client.Client.DualMode = false;
        client.Client.ExclusiveAddressUse = false;
        client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        client.Client.Bind(new IPEndPoint(ipv6 ? IPAddress.IPv6Any : IPAddress.Any, 5353));
        client.Client.Ttl = 255;
        var multicast = ipv6 ? new IPAddress(IPAddress.Parse("ff02::fb").GetAddressBytes(), index) : IPAddress.Parse("224.0.0.251");
        if (ipv6)
        {
            client.JoinMulticastGroup(index, multicast);
            client.Client.SetSocketOption(SocketOptionLevel.IPv6, SocketOptionName.MulticastInterface, index);
            client.Client.SetSocketOption(SocketOptionLevel.IPv6, SocketOptionName.MulticastTimeToLive, 255);
        }
        else
        {
            client.JoinMulticastGroup(multicast, network.Address);
            client.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, network.Address.GetAddressBytes());
            client.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 255);
        }
        // Exercise the managed implementation with Bonjour explicitly absent.
        var discovery = new WindowsRemoteDiscovery((_, _, _, _) => Task.FromResult<BonjourRemoteRegistration?>(null));
        try
        {
            Assert.AreEqual(RemoteDiscoveryOutcome.Announced, (await discovery.AnnounceAsync(network, hostname, 48729)).Outcome);
            var query = new DnsMessage(); query.Questions.Add(new(hostname, (DnsRecordType)28, DnsClass.IN));
            query.Answers.Add(new(hostname, DnsRecordType.A, DnsClass.IN, 120, network.Address.GetAddressBytes()));
            var packet = DnsEncoder.Encode(query); packet[2] |= 2;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            await client.SendAsync(packet, new IPEndPoint(multicast, 5353));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            while (true)
            {
                var received = await client.ReceiveAsync(timeout.Token);
                if (!RemoteMdnsPacket.TryRead(received.Buffer, out var response) || !response!.IsResponse) continue;
                var records = response.Answers.Where(r => RemoteMdnsPacket.Matches(r.Name, hostname)).ToArray();
                if (records.Length != 1 || records[0].Type != DnsRecordType.NSEC) continue;
                Assert.IsTrue(watch.ElapsedMilliseconds >= 350, "TC must not be answered before its continuation window.");
                Assert.IsTrue(watch.ElapsedMilliseconds < 1500, "Valid TC cannot wait for retransmission backoff.");
                TestContext.WriteLine($"IPv6={ipv6}: TC negative reply received in {watch.ElapsedMilliseconds} ms; known A was suppressed.");
                break;
            }
        }
        finally { await discovery.WithdrawAsync(); }
    }
}
