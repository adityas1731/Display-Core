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
    public void Discovery_ipv6_transport_scope_is_link_local_selected_private_physical_interface_only()
    {
        var lan = Lan();
        Assert.IsTrue(WindowsRemoteDiscovery.SelectedPeer(lan, 7, 7, IPAddress.Parse("fe80::1234%7")));
        Assert.IsTrue(WindowsRemoteDiscovery.SelectedPeer(lan, 7, 7, IPAddress.Parse("fe80::1234")));
        Assert.IsFalse(WindowsRemoteDiscovery.SelectedPeer(lan, 7, 5, IPAddress.Parse("fe80::1234%7")));
        Assert.IsFalse(WindowsRemoteDiscovery.SelectedPeer(lan, 7, 7, IPAddress.Parse("fe80::1234%5")));
        foreach (var peer in new[] { "::1", "::", "ff02::fb%7", "fd00::1234", "2001:db8::1234", "::ffff:192.168.50.20" })
            Assert.IsFalse(WindowsRemoteDiscovery.SelectedPeer(lan, 7, 7, IPAddress.Parse(peer)), peer);
        foreach (var rejected in new[] { lan with { PrivateNetwork = false }, lan with { Physical = false }, lan with { Tunnel = true } })
            Assert.IsFalse(WindowsRemoteDiscovery.SelectedPeer(rejected, 7, 7, IPAddress.Parse("fe80::1234%7")));
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Discovery_withdraws_both_transport_records_and_restarts_same_hostname_is_opt_in(bool ipv6)
    {
        if (Environment.GetEnvironmentVariable("DISPLAYCORE_MDNS_IDLE_SMOKE") != "1")
        { TestContext.WriteLine("Selected-LAN withdrawal smoke not requested."); return; }
        var network = (await new WindowsRemoteNetworkCatalog(new CaptureLog<WindowsRemoteNetworkCatalog>()).GetAsync()).FirstOrDefault();
        Assert.IsNotNull(network);
        var adapter = NetworkInterface.GetAllNetworkInterfaces().Single(n => n.Id == network.Id);
        var index = ipv6 ? adapter.GetIPProperties().GetIPv6Properties().Index : adapter.GetIPProperties().GetIPv4Properties().Index;
        var hostname = RemoteHostname.For(Guid.NewGuid());
        var group = ipv6 ? new IPAddress(IPAddress.Parse("ff02::fb").GetAddressBytes(), index) : IPAddress.Parse("224.0.0.251");
        using var receiver = new UdpClient(ipv6 ? AddressFamily.InterNetworkV6 : AddressFamily.InterNetwork);
        receiver.Client.ExclusiveAddressUse = false;
        receiver.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        receiver.Client.Bind(new IPEndPoint(ipv6 ? IPAddress.IPv6Any : IPAddress.Any, 5353));
        if (ipv6) receiver.JoinMulticastGroup(index, group);
        else receiver.JoinMulticastGroup(group, network.Address);
        // Exercise the managed implementation with Bonjour explicitly absent.
        var discovery = new WindowsRemoteDiscovery((_, _, _, _) => Task.FromResult<BonjourRemoteRegistration?>(null));
        try
        {
            Assert.AreEqual(RemoteDiscoveryOutcome.Announced, (await discovery.AnnounceAsync(network, hostname, 48729)).Outcome);
            var goodbye = ObserveGoodbye();
            await discovery.WithdrawAsync();
            await goodbye.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.IsNull(discovery.Failure);
            Assert.AreEqual(RemoteDiscoveryOutcome.Announced, (await discovery.AnnounceAsync(network, hostname, 48729)).Outcome,
                "Transport disposal must release memberships/sockets without renaming the stable hostname.");
        }
        finally { await discovery.WithdrawAsync(); }

        async Task ObserveGoodbye()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            while (true)
            {
                var packet = await receiver.ReceiveAsync(timeout.Token);
                if (!RemoteMdnsPacket.TryRead(packet.Buffer, out var message) || !message!.IsResponse) continue;
                var records = message.Answers.Concat(message.Additionals).Where(r => RemoteMdnsPacket.Matches(r.Name, hostname)).ToArray();
                if (records.Length == 2 && records.All(r => r.Ttl == 0))
                { Assert.IsTrue(records.Any(r => r.Type == DnsRecordType.A)); Assert.IsTrue(records.Any(r => r.Type == DnsRecordType.NSEC)); return; }
            }
        }
    }

    [DataTestMethod]
    [DataRow(false, false, 0L, false, false)]
    [DataRow(false, false, 29_999L, false, false)]
    [DataRow(false, false, 30_000L, false, true)]
    [DataRow(false, true, 0L, true, false)]
    [DataRow(true, true, 300_000L, false, false)]
    public void Discovery_reply_routing_refreshes_cold_caches_and_honors_every_matching_question(bool legacy, bool qm, long age, bool multicast, bool refresh)
    {
        const string hostname = "displaycore-12345678.local";
        var peer = new IPEndPoint(IPAddress.Parse("192.168.50.20"), legacy ? 49152 : 5353);
        var group = new IPEndPoint(IPAddress.Parse("224.0.0.251"), 5353);
        var query = new DnsMessage { Id = 42 };
        query.Questions.Add(new(hostname, DnsRecordType.A, DnsClass.IN_Unicast));
        query.Questions.Add(new(hostname, (DnsRecordType)28, qm ? DnsClass.IN : DnsClass.IN_Unicast));
        var reply = RemoteMdnsReplies.Plan(query, hostname, Lan().Address, peer, group, age);
        Assert.IsNotNull(reply); Assert.AreEqual(multicast ? group : peer, reply.Destination);
        Assert.AreEqual(refresh ? group : null, reply.CacheRefresh);
        Assert.IsTrue(RemoteMdnsPacket.TryRead(reply.Packet, out var message));
        Assert.AreEqual(legacy ? (ushort)42 : (ushort)0, message!.Id);
        Assert.AreEqual(2, message.Answers.Count);
        Assert.IsTrue(message.Answers.All(r => r.Ttl == (legacy ? 10u : 120u)));
    }

    [TestMethod]
    public void Discovery_reply_planner_never_answers_other_names_classes_reserved_types_or_response_packets()
    {
        const string hostname = "displaycore-12345678.local";
        var peer = new IPEndPoint(Lan().Address, 5353);
        var group = new IPEndPoint(IPAddress.Parse("224.0.0.251"), 5353);
        foreach (var question in new[] { new DnsQuestion("other.local", DnsRecordType.A, DnsClass.IN),
            new DnsQuestion(hostname, (DnsRecordType)0, DnsClass.IN), new DnsQuestion(hostname, DnsRecordType.A, (DnsClass)3) })
        {
            var query = new DnsMessage(); query.Questions.Add(question);
            Assert.IsNull(RemoteMdnsReplies.Plan(query, hostname, Lan().Address, peer, group, 300_000));
        }
        var response = new DnsMessage { IsResponse = true }; response.Questions.Add(new(hostname, DnsRecordType.A, DnsClass.IN));
        Assert.IsNull(RemoteMdnsReplies.Plan(response, hostname, Lan().Address, peer, group, 300_000));
        var probe = new DnsMessage(); probe.Questions.Add(new(hostname, DnsRecordType.A, DnsClass.IN_Unicast));
        probe.Authorities.Add(new(hostname, DnsRecordType.A, DnsClass.IN, 120, DnsEncoder.BuildA(Lan().Address)));
        Assert.AreEqual(peer, RemoteMdnsReplies.Plan(probe, hostname, Lan().Address, peer, group, 300_000)!.Destination);
    }

    [DataTestMethod]
    [DataRow(28)] // AAAA
    [DataRow(64)] // SVCB
    [DataRow(65)] // HTTPS
    [DataRow(16)] // TXT
    [DataRow(33)] // SRV
    public void Discovery_owned_hostname_answers_missing_rrtypes_explicitly_instead_of_timing_out(int type)
    {
        const string hostname = "displaycore-12345678.local";
        var query = new DnsMessage(); query.Questions.Add(new(hostname, (DnsRecordType)type, DnsClass.IN));
        var peer = new IPEndPoint(IPAddress.Parse("192.168.50.20"), 5353);
        var group = new IPEndPoint(IPAddress.Parse("224.0.0.251"), 5353);
        var reply = RemoteMdnsReplies.Plan(query, hostname, Lan().Address, peer, group, 300_000);
        Assert.IsNotNull(reply, "Owned names require a negative NSEC answer for absent records, not silence.");
        Assert.IsTrue(RemoteMdnsPacket.TryRead(reply.Packet, out var message));
        var negative = message!.Answers.Single(r => r.Type == DnsRecordType.NSEC);
        CollectionAssert.AreEqual(new byte[] { 0, 1, 0x40 }, negative.Data[^3..]);
        Assert.IsFalse(message.Answers.Any(r => (ushort)r.Type == type));
    }

    [TestMethod]
    public async Task Discovery_pending_replies_coalesce_duplicates_not_distinct_clients_ids_or_transports()
    {
        using var queue = new RemoteMdnsReplies();
        var first = new RemoteMdnsReply([], new(IPAddress.Parse("192.168.50.20"), 50000), 42);
        var second = first with { Destination = new(IPAddress.Parse("192.168.50.21"), 50000) };
        var anotherId = first with { Id = 43 };
        var ipv6 = first with { Destination = new(IPAddress.Parse("fe80::1234%5"), 50000) };
        foreach (var reply in new[] { first, first, second, anotherId, ipv6 }) Assert.IsTrue(queue.TryAdd(reply));
        foreach (var expected in new[] { first, second, anotherId, ipv6 }) Assert.AreEqual(expected, await queue.TakeAsync(default));
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        await Assert.ThrowsExceptionAsync<TaskCanceledException>(() => queue.TakeAsync(cancelled.Token));
        Assert.IsTrue(queue.TryAdd(first), "Dequeued keys must not prevent a later fresh lookup.");
    }

    [TestMethod]
    public async Task Discovery_pending_reply_memory_is_bounded_and_capacity_recovers_after_dequeue()
    {
        using var queue = new RemoteMdnsReplies();
        for (var i = 0; i < RemoteMdnsReplies.Capacity; i++)
            Assert.IsTrue(queue.TryAdd(new([], new(Lan().Address, 50000 + i), (ushort)i)));
        var next = new RemoteMdnsReply([], new(Lan().Address, 60000), 100);
        Assert.IsFalse(queue.TryAdd(next));
        await queue.TakeAsync(default); Assert.IsTrue(queue.TryAdd(next));
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Discovery_cold_ipv6_lookup_and_concurrent_clients_reply_without_retry_is_opt_in(bool ipv6)
    {
        if (Environment.GetEnvironmentVariable("DISPLAYCORE_MDNS_IDLE_SMOKE") != "1")
        { TestContext.WriteLine("Selected-LAN cold lookup smoke not requested."); return; }
        var network = (await new WindowsRemoteNetworkCatalog(new CaptureLog<WindowsRemoteNetworkCatalog>()).GetAsync()).FirstOrDefault();
        Assert.IsNotNull(network, "An eligible private physical LAN is required; never widen discovery for a test.");
        var adapter = NetworkInterface.GetAllNetworkInterfaces().Single(n => n.Id == network.Id);
        var local6 = adapter.GetIPProperties().UnicastAddresses.Select(a => a.Address)
            .FirstOrDefault(a => a.IsIPv6LinkLocal);
        Assert.IsNotNull(local6, "This opt-in dual-transport acceptance requires selected-interface link-local IPv6.");
        var index6 = adapter.GetIPProperties().GetIPv6Properties().Index;
        var hostname = RemoteHostname.For(Guid.NewGuid()); // No production identity, credential or cookie.
        // Managed transport semantics; native wire behavior has separate coverage.
        var discovery = new WindowsRemoteDiscovery((_, _, _, _) => Task.FromResult<BonjourRemoteRegistration?>(null));
        try
        {
            var result = await discovery.AnnounceAsync(network, hostname, 48729);
            Assert.AreEqual(RemoteDiscoveryOutcome.Announced, result.Outcome, result.Reason);
            if (ipv6)
            {
                using var client6 = new UdpClient(new IPEndPoint(local6, 0));
                client6.Client.SetSocketOption(SocketOptionLevel.IPv6, SocketOptionName.MulticastInterface, index6);
                var group6 = new IPEndPoint(new IPAddress(IPAddress.Parse("ff02::fb").GetAddressBytes(), index6), 5353);
                foreach (var type in new[] { DnsRecordType.A, (DnsRecordType)28, (DnsRecordType)64, (DnsRecordType)65 })
                {
                    var query = Query(hostname, type, (ushort)(50 + (ushort)type));
                    var timer = System.Diagnostics.Stopwatch.StartNew();
                    await client6.SendAsync(DnsEncoder.Encode(query), group6);
                    var reply = await client6.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(2));
                    CheckReply(reply, query.Id, network.Address);
                    Assert.IsTrue(reply.RemoteEndPoint.Address.IsIPv6LinkLocal);
                    TestContext.WriteLine($"Cold IPv6 transport, query {(ushort)type}: {timer.ElapsedMilliseconds} ms.");
                }
                return;
            }
            var clients = Enumerable.Range(0, 3).Select(_ => new UdpClient(new IPEndPoint(network.Address, 0))).ToArray();
            try
            {
                var group4 = new IPEndPoint(IPAddress.Parse("224.0.0.251"), 5353);
                for (var i = 0; i < clients.Length; i++)
                {
                    clients[i].Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, network.Address.GetAddressBytes());
                    await clients[i].SendAsync(DnsEncoder.Encode(Query(hostname, DnsRecordType.A, (ushort)(100 + i))), group4);
                }
                var replies = await Task.WhenAll(clients.Select(c => c.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(2))));
                for (var i = 0; i < replies.Length; i++) CheckReply(replies[i], (ushort)(100 + i), network.Address, requireNegative: false);
                TestContext.WriteLine("All three simultaneous unicast lookup clients replied without retransmission.");
            }
            finally { foreach (var client in clients) client.Dispose(); }
        }
        finally { await discovery.WithdrawAsync(); }

        static DnsMessage Query(string hostname, DnsRecordType type, ushort id)
        {
            var query = new DnsMessage { Id = id }; query.Questions.Add(new(hostname, type, DnsClass.IN)); return query;
        }
        static void CheckReply(UdpReceiveResult reply, ushort id, IPAddress expected, bool requireNegative = true)
        {
            Assert.IsTrue(RemoteMdnsPacket.TryRead(reply.Buffer, out var response));
            Assert.AreEqual(id, response!.Id); Assert.AreEqual(5353, reply.RemoteEndPoint.Port);
            Assert.AreEqual(expected, DnsParser.ParseA(response.Answers.Single(r => r.Type == DnsRecordType.A).Data));
            // Bonjour may answer an IPv4 A question without an unsolicited NSEC.
            // Its independently queried HTTPS negative response is verified by the
            // coexistence smoke; don't reject a valid native A reply for its layout.
            if (requireNegative) Assert.AreEqual(1, response.Answers.Count(r => r.Type == DnsRecordType.NSEC));
            Assert.IsFalse(response.Answers.Concat(response.Additionals).Any(r => (ushort)r.Type == 28), "IPv6 discovery must still advertise only the validated IPv4 HTTP endpoint.");
        }
    }
}
