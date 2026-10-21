using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using DisplayCore.Application.Remote;
using DisplayCore.Platform.Windows.Remote;
using DisplayCore.Remote;
using Haukcode.Mdns;

namespace DisplayCore.Platform.Windows.Tests;

public sealed partial class RemoteControlTests
{
    [TestMethod]
    public async Task Numeric_dhcp_rebind_preserves_server_trust_but_does_not_fake_cross_IP_cookie_migration()
    {
        var f = await Fixture.Create(); var paired = await f.Pair();
        var networks = new Networks { Items = [Lan()] };
        await using var controller = new RemoteControlController(f.Authority, new Listener(), networks, discovery: new Discovery());
        await controller.InitializeAsync();
        var oldOrigin = new Uri(controller.FallbackAddress!);
        var cookies = new CookieContainer();
        cookies.Add(oldOrigin, new Cookie(RemoteServer.CookieName, paired.Cookie, "/api/v1"));
        Assert.AreNotEqual("", cookies.GetCookieHeader(new Uri(oldOrigin, "/api/v1/state")));
        networks.Items = [Lan("192.168.50.57")]; await controller.ReconcileAsync();
        var currentOrigin = new Uri(controller.FallbackAddress!);
        Assert.AreNotEqual(oldOrigin.Host, currentOrigin.Host);
        Assert.AreEqual("", cookies.GetCookieHeader(new Uri(currentOrigin, "/api/v1/state")),
            "A changing numeric browser origin must not be represented as automatically reauthenticated.");
        Assert.IsNotNull(await f.Authority.AuthenticateAsync(paired.Cookie));
        Assert.AreEqual(1, f.Authority.Preferences.Devices.Count);
    }

    [TestMethod]
    public async Task Discovery_hostname_is_deterministic_and_survives_persistence_restart_and_ip_change()
    {
        var f = await Fixture.Create();
        var identity = f.Authority.Preferences.ServerId;
        var hostname = RemoteHostname.For(identity);
        Assert.AreEqual("displaycore-" + identity.ToString("N")[..8] + ".local", hostname);
        await f.Authority.SaveHostnameAsync(hostname);
        await f.Authority.ConfigureAsync(true, "wifi", 48721, selectedAddress: "192.168.50.57");
        var restarted = new RemoteAuthority(f.Store); await restarted.LoadAsync();
        Assert.AreEqual(hostname, restarted.Preferences.LocalHostname);
        Assert.AreEqual(identity, restarted.Preferences.ServerId);
        Assert.AreEqual(hostname, RemoteHostname.For(restarted.Preferences.ServerId));
    }

    [TestMethod]
    public async Task Discovery_dhcp_reannounces_same_hostname_and_preserves_paired_credential()
    {
        var f = await Fixture.Create(); var paired = await f.Pair();
        var listener = new Listener(); var networks = new Networks { Items = [Lan()] }; var discovery = new Discovery();
        var log = new CaptureLog<RemoteControlController>();
        await using var controller = new RemoteControlController(f.Authority, listener, networks, log, discovery);
        await controller.InitializeAsync();
        var address = controller.Address; var hostname = controller.Hostname;
        var optionalAddress = controller.LocalHostnameAddress;
        var pairing = await controller.StartPairingAsync();
        var pairingUrl = controller.PairingUrl(pairing);
        Assert.AreEqual($"http://{hostname}:48721", address);
        Assert.AreEqual($"http://{hostname}:48721", optionalAddress);
        Assert.AreEqual("http://192.168.50.10:48721", controller.FallbackAddress);
        Assert.IsTrue(controller.HostnameAdvertised);
        Assert.AreEqual(Lan(), discovery.Current!.Network);
        networks.Items = [Lan("192.168.50.57")]; await controller.ReconcileAsync();
        Assert.AreEqual(address, controller.Address);
        Assert.AreEqual($"http://{hostname}:48721", controller.Address);
        Assert.AreEqual(pairingUrl, controller.PairingUrl(pairing));
        Assert.AreEqual(hostname, new Uri(controller.PairingUrl(pairing)).Host);
        Assert.AreEqual(optionalAddress, controller.LocalHostnameAddress);
        Assert.AreEqual(hostname, controller.Hostname);
        Assert.AreEqual("192.168.50.57", listener.Last!.Address.ToString());
        Assert.AreEqual("192.168.50.57", discovery.Current!.Network.Address.ToString());
        Assert.AreEqual("http://192.168.50.57:48721", controller.FallbackAddress);
        Assert.IsNotNull(await f.Authority.AuthenticateAsync(paired.Cookie));
        Assert.AreEqual(1, f.Authority.Preferences.Devices.Count);
        Assert.IsTrue(log.Messages.Any(m => m.Contains("mdns_reannounced") && m.Contains("192.168.50.10") && m.Contains("192.168.50.57")));
        Assert.IsFalse(log.Messages.Any(m => m.Contains(paired.Cookie)));
        await controller.DisposeAsync(); Assert.IsNull(discovery.Current); Assert.IsFalse(listener.Running);
    }

    [TestMethod]
    public async Task Discovery_disconnect_public_and_other_adapter_withdraw_without_fallback_migration()
    {
        var f = await Fixture.Create(); var listener = new Listener();
        var networks = new Networks { Items = [Lan()] }; var discovery = new Discovery();
        await using var controller = new RemoteControlController(f.Authority, listener, networks, discovery: discovery);
        await controller.InitializeAsync(); var hostname = controller.Hostname;
        networks.Items = [Lan("10.20.0.10", "ethernet")]; await controller.ReconcileAsync();
        Assert.IsFalse(listener.Running); Assert.IsNull(discovery.Current); Assert.IsNull(controller.Address);
        networks.Items = [Lan()]; await controller.ReconcileAsync();
        Assert.IsTrue(listener.Running); Assert.AreEqual(hostname, discovery.Current!.Hostname);
        networks.Items = [Lan() with { PrivateNetwork = false }]; await controller.ReconcileAsync();
        Assert.IsFalse(listener.Running); Assert.IsNull(discovery.Current); Assert.IsFalse(controller.HostnameAdvertised);
        networks.Items = [Lan()]; await controller.ReconcileAsync();
        Assert.IsTrue(controller.HostnameAdvertised);
        await controller.ConfigureAsync(false, Lan().SelectionKey, 48721);
        Assert.IsNull(discovery.Current); Assert.IsFalse(listener.Running);
    }

    [TestMethod]
    public async Task Discovery_collision_alternate_is_persisted_and_reused_not_renamed_each_boot()
    {
        var f = await Fixture.Create(); var discovery = new Discovery { Conflicts = 1 };
        var log = new CaptureLog<RemoteControlController>(); var networks = new Networks { Items = [Lan()] };
        await using (var controller = new RemoteControlController(f.Authority, new Listener(), networks, log, discovery))
        {
            await controller.InitializeAsync();
            Assert.AreEqual(RemoteHostname.For(f.Authority.Preferences.ServerId, 2), controller.Hostname);
            Assert.AreEqual(controller.Hostname, f.Store.Preferences!.LocalHostname);
            Assert.IsTrue(controller.HostnameAdvertised); Assert.AreEqual(2, discovery.Attempts.Count);
            Assert.IsTrue(log.Messages.Any(m => m.Contains("mdns_conflict")));
        }
        var restarted = new RemoteAuthority(f.Store); var secondDiscovery = new Discovery();
        await using var second = new RemoteControlController(restarted, new Listener(), networks, discovery: secondDiscovery);
        await second.InitializeAsync();
        Assert.AreEqual(RemoteHostname.For(restarted.Preferences.ServerId, 2), second.Hostname);
        Assert.AreEqual(second.Hostname, secondDiscovery.Attempts.Single().Hostname);
    }

    [TestMethod]
    public async Task Discovery_failure_or_collision_exhaustion_keeps_validated_ip_listener_and_reports_truthfully()
    {
        foreach (var discovery in new[] { new Discovery { Fails = true }, new Discovery { Throws = true }, new Discovery { Conflicts = 100 } })
        {
            var f = await Fixture.Create(); var listener = new Listener();
            await using var controller = new RemoteControlController(f.Authority, listener, new Networks { Items = [Lan()] }, discovery: discovery);
            await controller.InitializeAsync();
            Assert.IsTrue(listener.Running); Assert.IsFalse(controller.HostnameAdvertised);
            Assert.AreEqual(controller.FallbackAddress, controller.Address);
            StringAssert.Contains(controller.DiscoveryStatus!, "Local hostname unavailable");
            Assert.IsTrue(discovery.Attempts.Count <= 8);
        }
    }

    [TestMethod]
    public async Task Discovery_alternate_persistence_failure_never_advertises_unpersisted_name()
    {
        var f = await Fixture.Create(); await f.Authority.SaveHostnameAsync(RemoteHostname.For(f.Authority.Preferences.ServerId));
        var discovery = new Discovery { Conflicts = 1, BeforeResult = () => f.Store.ThrowOnSave = true };
        await using var controller = new RemoteControlController(f.Authority, new Listener(), new Networks { Items = [Lan()] }, discovery: discovery);
        await controller.InitializeAsync();
        Assert.AreEqual(1, discovery.Attempts.Count); Assert.IsFalse(controller.HostnameAdvertised);
        Assert.AreEqual(RemoteHostname.For(f.Authority.Preferences.ServerId), f.Authority.Preferences.LocalHostname);
        Assert.IsNotNull(controller.FallbackAddress);
    }

    [DataTestMethod]
    [DataRow("evil.example")][DataRow("displaycore-ffffffff.local")][DataRow(".local")]
    [DataRow("displaycore-00000000.local:48721")][DataRow("displaycore-00000000-100.local")]
    public async Task Discovery_persisted_hostname_must_belong_to_this_installation(string hostname)
    {
        var f = await Fixture.Create();
        await Assert.ThrowsExceptionAsync<RemoteControlException>(() => f.Authority.SaveHostnameAsync(hostname));
        Assert.ThrowsException<RemoteControlException>(() => RemoteAuthority.Validate(f.Authority.Preferences with { LocalHostname = hostname }));
        Assert.ThrowsException<ArgumentException>(() => f.Server.ConfigureHostname(hostname));
    }

    [TestMethod]
    public async Task Discovery_qr_copy_open_use_stable_hostname_when_advertised()
    {
        var f = await Fixture.Create(); var discovery = new Discovery();
        await using var controller = new RemoteControlController(f.Authority, new Listener(), new Networks { Items = [Lan()] }, discovery: discovery);
        await controller.InitializeAsync();
        var pairing = await controller.StartPairingAsync();
        var url = new Uri(controller.PairingUrl(pairing));
        Assert.AreEqual(controller.Hostname, url.Host); Assert.AreEqual("http", url.Scheme); Assert.AreEqual(48721, url.Port);
        Assert.AreEqual(controller.Address + "/pair", url.AbsoluteUri);
        Assert.IsTrue(url.Host.EndsWith(".local", StringComparison.Ordinal));
        Assert.AreEqual("/pair", url.AbsolutePath);
        Assert.AreEqual("", url.Fragment); Assert.AreEqual("", url.Query);
        Assert.IsFalse(url.ToString().Contains(pairing.Token)); Assert.IsFalse(url.ToString().Contains(pairing.Code));
        Assert.AreEqual(controller.Hostname, new Uri(controller.Address!).Host);
        Assert.AreEqual(controller.Hostname, new Uri(controller.LocalHostnameAddress!).Host);
        Assert.AreEqual("192.168.50.10", new Uri(controller.FallbackAddress!).Host);
    }

    [DataTestMethod]
    [DataRow(false)][DataRow(true)]
    public async Task Discovery_qr_uses_numeric_fallback_until_hostname_recovers(bool throws)
    {
        var f = await Fixture.Create();
        var discovery = new Discovery { Fails = !throws, Throws = throws };
        await using var controller = new RemoteControlController(f.Authority, new Listener(), new Networks { Items = [Lan()] }, discovery: discovery);
        await controller.InitializeAsync();
        var pairing = await controller.StartPairingAsync();
        Assert.IsFalse(controller.HostnameAdvertised);
        Assert.AreEqual(controller.FallbackAddress + "/pair", controller.PairingUrl(pairing));
        StringAssert.Contains(controller.DiscoveryStatus!, "Local hostname unavailable");
        Assert.AreEqual(RemoteHostname.For(f.Authority.Preferences.ServerId), controller.Hostname);
        discovery.Fails = discovery.Throws = false;
        await controller.ConfigureAsync(true, Lan().SelectionKey, 48721);
        var fresh = await controller.StartPairingAsync();
        Assert.IsTrue(controller.HostnameAdvertised);
        Assert.AreEqual(controller.Hostname, new Uri(controller.PairingUrl(fresh)).Host);
        Assert.AreEqual(controller.Hostname, new Uri(controller.LocalHostnameAddress!).Host);
    }

    [TestMethod]
    public async Task Discovery_no_pairing_url_when_listener_stops_or_network_becomes_public()
    {
        var f = await Fixture.Create(); var networks = new Networks { Items = [Lan()] };
        await using var controller = new RemoteControlController(f.Authority, new Listener(), networks, discovery: new Discovery());
        await controller.InitializeAsync();
        var pairing = await controller.StartPairingAsync();
        networks.Items = [Lan() with { PrivateNetwork = false }]; await controller.ReconcileAsync();
        Assert.IsNull(controller.Address); Assert.IsNull(controller.FallbackAddress);
        Assert.ThrowsException<RemoteControlException>(() => controller.PairingUrl(pairing));
        networks.Items = [Lan()]; await controller.ReconcileAsync();
        Assert.AreEqual(controller.Hostname, new Uri(controller.PairingUrl(await controller.StartPairingAsync())).Host);
        await controller.ConfigureAsync(false, Lan().SelectionKey, 48721);
        Assert.ThrowsException<RemoteControlException>(() => controller.PairingUrl(pairing));
    }

    [TestMethod]
    public async Task Discovery_hostname_api_auth_origin_csrf_host_only_cookie_and_fallback_isolation()
    {
        var f = await Fixture.Create(); var hostname = RemoteHostname.For(f.Authority.Preferences.ServerId);
        f.Server.ConfigureHostname(hostname);
        var host = hostname + ":48721"; var origin = "http://" + host;
        Assert.AreEqual(200, (await f.Send("/api/v1/public/info", host: host)).Code);
        Assert.AreEqual(401, (await f.Send("/api/v1/state", host: host)).Code);
        var session = await f.Authority.StartPairingAsync();
        var payload = JsonSerializer.Serialize(new { code = session.Code, name = "Test phone" });
        var response = await f.PairExchange(payload, origin: origin, host: host);
        Assert.AreEqual(200, response.Code);
        var header = response.Headers.SetCookie.ToString();
        StringAssert.Contains(header.ToLowerInvariant(), "httponly"); StringAssert.Contains(header.ToLowerInvariant(), "samesite=strict");
        StringAssert.Contains(header, "path=/api/v1"); Assert.IsFalse(header.Contains("domain=", StringComparison.OrdinalIgnoreCase));
        var cookie = Uri.UnescapeDataString(header.Split(';')[0].Split('=', 2)[1]);
        Assert.AreEqual(200, (await f.Send("/api/v1/state", cookie: cookie, host: host)).Code);
        Assert.AreEqual(403, (await f.Send(f.ApplyPath, "POST", cookie, origin: origin, host: host)).Code);
        var csrf = RemoteAuthority.Csrf(cookie);
        Assert.AreEqual(200, (await f.Send(f.ApplyPath, "POST", cookie, csrf, origin: origin, host: host)).Code);
        Assert.AreEqual(403, (await f.Send(f.ApplyPath, "POST", cookie, csrf, origin: "http://192.168.50.10:48721", host: host)).Code);
        Assert.AreEqual(403, (await f.Send(f.ApplyPath, "POST", cookie, csrf, origin: origin)).Code);
        Assert.AreEqual(403, (await f.Send("/api/v1/state", cookie: cookie, host: "evil.example:48721")).Code);
        Assert.AreEqual(403, (await f.Send("/api/v1/state", cookie: cookie, host: host, peer: "192.168.51.5")).Code);
        Assert.AreEqual(401, (await f.Send("/api/v1/state")).Code); // Numeric fallback does not invent an authenticated identity.
        Assert.AreEqual(1, f.Facade.Applies);
        await f.Authority.RevokeAsync(f.Authority.Preferences.Devices.Single().Id);
        Assert.AreEqual(401, (await f.Send("/api/v1/state", cookie: cookie, host: host)).Code);
    }

    [DataTestMethod]
    [DataRow("evil.example:48721")][DataRow("attacker.local:48721")][DataRow("displaycore-ffffffff.local:48721")]
    [DataRow("192.168.50.11:48721")][DataRow("localhost:48721")]
    public async Task Discovery_hostname_does_not_admit_arbitrary_host_or_origin(string host)
    {
        var f = await Fixture.Create(); var paired = await f.Pair(); var hostname = RemoteHostname.For(f.Authority.Preferences.ServerId);
        f.Server.ConfigureHostname(hostname);
        Assert.AreEqual(403, (await f.Send("/api/v1/state", cookie: paired.Cookie, host: host)).Code);
        Assert.AreEqual(403, (await f.Send(f.ApplyPath, "POST", paired.Cookie, RemoteAuthority.Csrf(paired.Cookie),
            origin: "http://" + host, host: hostname + ":48721")).Code);
        Assert.AreEqual(0, f.Facade.Applies);
    }

    [TestMethod]
    public async Task Discovery_unsafe_inputs_fail_without_advertising()
    {
        var discovery = new WindowsRemoteDiscovery();
        Assert.AreEqual(RemoteDiscoveryOutcome.Unavailable, (await discovery.AnnounceAsync(Lan() with { PrivateNetwork = false }, "displaycore-00000000.local", 48721)).Outcome);
        Assert.AreEqual(RemoteDiscoveryOutcome.Unavailable, (await discovery.AnnounceAsync(Lan(), "evil.example", 48721)).Outcome);
        Assert.AreEqual(RemoteDiscoveryOutcome.Unavailable, (await discovery.AnnounceAsync(Lan(), "displaycore-00000000.local", 80)).Outcome);
        await discovery.WithdrawAsync();
    }

    [TestMethod]
    public async Task Discovery_late_conflict_yields_and_persists_alternate_without_stopping_http()
    {
        var f = await Fixture.Create(); var discovery = new Discovery(); var listener = new Listener();
        await using var controller = new RemoteControlController(f.Authority, listener, new Networks { Items = [Lan()] }, discovery: discovery);
        await controller.InitializeAsync(); var original = controller.Hostname;
        discovery.Failure = RemoteDiscoveryOutcome.Conflict;
        await controller.ReconcileAsync();
        Assert.IsNull(discovery.Current); Assert.IsTrue(listener.Running); Assert.IsFalse(controller.HostnameAdvertised);
        Assert.AreNotEqual(original, controller.Hostname);
        Assert.AreEqual(RemoteHostname.For(f.Authority.Preferences.ServerId, 2), f.Store.Preferences!.LocalHostname);
        Assert.AreEqual(controller.Address, controller.FallbackAddress);
        await controller.RetryAsync(Lan().SelectionKey, 48721);
        Assert.IsTrue(controller.HostnameAdvertised); Assert.AreEqual(controller.Hostname, discovery.Current!.Hostname);
    }

    [TestMethod]
    public async Task Discovery_late_transport_failure_reports_fallback_without_renaming_identity()
    {
        var f = await Fixture.Create(); var discovery = new Discovery(); var listener = new Listener();
        await using var controller = new RemoteControlController(f.Authority, listener, new Networks { Items = [Lan()] }, discovery: discovery);
        await controller.InitializeAsync(); var hostname = controller.Hostname;
        discovery.Failure = RemoteDiscoveryOutcome.Unavailable; await controller.ReconcileAsync();
        Assert.IsTrue(listener.Running); Assert.IsFalse(controller.HostnameAdvertised);
        Assert.AreEqual(hostname, controller.Hostname); Assert.AreEqual(controller.FallbackAddress, controller.Address);
        StringAssert.Contains(controller.DiscoveryStatus!, "Local hostname unavailable");
    }

    [TestMethod]
    public void Discovery_udp_packet_scope_rejects_other_adapter_even_same_subnet_public_tunnel_and_loopback()
    {
        var lan = Lan(); var peer = IPAddress.Parse("192.168.50.20");
        Assert.IsTrue(WindowsRemoteDiscovery.SelectedPeer(lan, 5, 5, peer));
        Assert.IsFalse(WindowsRemoteDiscovery.SelectedPeer(lan, 5, 6, peer));
        Assert.IsFalse(WindowsRemoteDiscovery.SelectedPeer(lan, 0, 0, peer));
        Assert.IsFalse(WindowsRemoteDiscovery.SelectedPeer(lan, 5, 5, IPAddress.Loopback));
        Assert.IsFalse(WindowsRemoteDiscovery.SelectedPeer(lan, 5, 5, IPAddress.Parse("192.168.51.20")));
        Assert.IsFalse(WindowsRemoteDiscovery.SelectedPeer(lan, 5, 5, IPAddress.Parse("8.8.8.8")));
        Assert.IsFalse(WindowsRemoteDiscovery.SelectedPeer(lan with { PrivateNetwork = false }, 5, 5, peer));
        Assert.IsFalse(WindowsRemoteDiscovery.SelectedPeer(lan with { Tunnel = true }, 5, 5, peer));
        Assert.IsFalse(WindowsRemoteDiscovery.SelectedPeer(lan with { Physical = false }, 5, 5, peer));
    }

    [TestMethod]
    public async Task Discovery_late_collision_persistence_failure_keeps_numeric_listener_healthy()
    {
        var f = await Fixture.Create(); var discovery = new Discovery(); var listener = new Listener();
        await using var controller = new RemoteControlController(f.Authority, listener, new Networks { Items = [Lan()] }, discovery: discovery);
        await controller.InitializeAsync(); var hostname = controller.Hostname;
        f.Store.ThrowOnSave = true; discovery.Failure = RemoteDiscoveryOutcome.Conflict;
        await controller.ReconcileAsync();
        Assert.IsTrue(listener.Running); Assert.IsFalse(controller.HostnameAdvertised);
        Assert.AreEqual(hostname, controller.Hostname); Assert.AreEqual(controller.Address, controller.FallbackAddress);
        Assert.IsNull(discovery.Current);
    }

    [TestMethod]
    public void Discovery_packets_publish_only_selected_ipv4_short_ttl_cache_flush_and_goodbye()
    {
        const string host = "displaycore-12345678.local"; var address = IPAddress.Parse("192.168.50.10");
        Assert.IsTrue(RemoteMdnsPacket.TryRead(RemoteMdnsPacket.Probe(host, address), out var probe));
        Assert.IsFalse(probe!.IsResponse); Assert.AreEqual(host + ".", probe.Questions.Single().Name);
        Assert.AreEqual(address, DnsParser.ParseA(probe.Authorities.Single().Data));
        Assert.IsTrue(RemoteMdnsPacket.TryRead(RemoteMdnsPacket.Answer(host, address), out var answer));
        Assert.IsTrue(answer!.IsResponse); Assert.AreEqual(120u, answer.Answers.Single().Ttl);
        Assert.AreEqual(DnsClass.IN_Unicast, answer.Answers.Single().Class);
        Assert.AreEqual(address, DnsParser.ParseA(answer.Answers.Single().Data));
        Assert.AreEqual(DnsRecordType.NSEC, answer.Additionals.Single().Type);
        Assert.IsTrue(RemoteMdnsPacket.TryRead(RemoteMdnsPacket.Answer(host, address, 0), out var goodbye));
        Assert.IsTrue(goodbye!.Answers.Concat(goodbye.Additionals).All(r => r.Ttl == 0));
    }

    [TestMethod]
    public void Discovery_legacy_dns_response_echoes_id_question_no_cache_flush_and_ten_second_ttl()
    {
        const string host = "displaycore-12345678.local";
        var question = new DnsQuestion(host, DnsRecordType.A, DnsClass.IN);
        Assert.IsTrue(RemoteMdnsPacket.TryRead(RemoteMdnsPacket.Answer(host, IPAddress.Parse("192.168.50.10"), 10, 42, question), out var answer));
        Assert.AreEqual((ushort)42, answer!.Id); Assert.AreEqual(host + ".", answer.Questions.Single().Name);
        Assert.IsTrue(answer.Answers.Concat(answer.Additionals).All(r => r.Class == DnsClass.IN && r.Ttl == 10));
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Discovery_address_query_reply_has_explicit_negative_ipv6_answer(bool legacy)
    {
        const string host = "displaycore-12345678.local";
        var question = new DnsQuestion(host, (DnsRecordType)28, DnsClass.IN);
        var packet = RemoteMdnsPacket.AddressReply(host, IPAddress.Parse("192.168.50.10"), legacy ? 10u : 120u,
            legacy ? (ushort)42 : (ushort)0, legacy ? question : null);
        Assert.IsTrue(RemoteMdnsPacket.TryRead(packet, out var answer));
        Assert.IsTrue(answer!.IsResponse);
        Assert.AreEqual(2, answer.Answers.Count);
        Assert.AreEqual(DnsRecordType.A, answer.Answers.Single(r => r.Type == DnsRecordType.A).Type);
        var negative = answer.Answers.Single(r => r.Type == DnsRecordType.NSEC);
        CollectionAssert.AreEqual(new byte[] { 0, 1, 0x40 }, negative.Data[^3..]);
        Assert.AreEqual(legacy ? DnsClass.IN : DnsClass.IN_Unicast, negative.Class);
        Assert.AreEqual(legacy ? 10u : 120u, negative.Ttl);
        Assert.AreEqual(0, answer.Additionals.Count);
        Assert.AreEqual(legacy ? (ushort)42 : (ushort)0, answer.Id);
        Assert.AreEqual(legacy ? 1 : 0, answer.Questions.Count);
    }

    [TestMethod]
    public void Discovery_conflict_checks_claims_answers_case_insensitive_names_and_ignores_goodbye_known_answers()
    {
        const string host = "displaycore-12345678.local"; var address = IPAddress.Parse("192.168.50.10");
        RemoteMdnsPacket.TryRead(RemoteMdnsPacket.Answer(host.ToUpperInvariant(), IPAddress.Parse("192.168.50.11")), out var conflict);
        Assert.IsTrue(RemoteMdnsPacket.Conflicts(conflict!, host, address));
        RemoteMdnsPacket.TryRead(RemoteMdnsPacket.Probe(host, IPAddress.Parse("192.168.50.11")), out var claim);
        Assert.IsTrue(RemoteMdnsPacket.Conflicts(claim!, host, address));
        RemoteMdnsPacket.TryRead(RemoteMdnsPacket.Answer(host, address), out var own);
        Assert.IsFalse(RemoteMdnsPacket.Conflicts(own!, host, address));
        RemoteMdnsPacket.TryRead(RemoteMdnsPacket.Answer(host, IPAddress.Parse("192.168.50.11"), 0), out var goodbye);
        Assert.IsFalse(RemoteMdnsPacket.Conflicts(goodbye!, host, address));
        var query = new DnsMessage(); query.Answers.AddRange(conflict!.Answers); // Known answers aren't ownership claims.
        Assert.IsFalse(RemoteMdnsPacket.Conflicts(query, host, address));
    }

    [TestMethod]
    public void Discovery_untrusted_packets_are_bounded_and_malformed_names_counts_rdata_are_rejected()
    {
        var packet = RemoteMdnsPacket.Answer("displaycore-12345678.local", IPAddress.Parse("192.168.50.10"));
        for (var length = 0; length < packet.Length; length++)
            Assert.IsFalse(RemoteMdnsPacket.TryRead(packet[..length], out _));
        Assert.IsFalse(RemoteMdnsPacket.TryRead(new byte[4097], out _));
        var count = new byte[12]; count[4] = 1; Assert.IsFalse(RemoteMdnsPacket.TryRead(count, out _));
        var loop = new byte[18]; loop[5] = 1; loop[12] = 0xc0; loop[13] = 12;
        Assert.IsFalse(RemoteMdnsPacket.TryRead(loop, out _));
        loop[13] = 0; Assert.IsFalse(RemoteMdnsPacket.TryRead(loop, out _));
        loop[12] = 64; Assert.IsFalse(RemoteMdnsPacket.TryRead(loop, out _));
        var random = new Random(1234);
        for (var i = 0; i < 1000; i++) { var fuzz = new byte[random.Next(0, 500)]; random.NextBytes(fuzz); RemoteMdnsPacket.TryRead(fuzz, out _); }
    }

    [TestMethod]
    public async Task Discovery_selected_private_lan_smoke_is_explicitly_opt_in()
    {
        if (Environment.GetEnvironmentVariable("DISPLAYCORE_MDNS_SMOKE") != "1")
        { TestContext.WriteLine("LAN smoke not requested; ordinary regression suites do not publish LAN records."); return; }
        var catalog = new WindowsRemoteNetworkCatalog(new CaptureLog<WindowsRemoteNetworkCatalog>());
        var candidates = await catalog.GetAsync();
        var network = candidates.FirstOrDefault();
        if (network is null) { Assert.Inconclusive("No eligible private physical LAN; never widen listener for testing."); return; }
        var reservation = new TcpListener(network.Address, 0); reservation.Start();
        var port = ((IPEndPoint)reservation.LocalEndpoint).Port; reservation.Stop();
        var authority = new RemoteAuthority(new Store()); await authority.LoadAsync(); await authority.ConfigureAsync(true, network.Id, port);
        var hostname = RemoteHostname.For(authority.Preferences.ServerId);
        await using var server = new RemoteServer(authority, new Facade()); server.ConfigureHostname(hostname);
        var discovery = new WindowsRemoteDiscovery();
        try
        {
            await server.StartAsync(network, port);
            var result = await discovery.AnnounceAsync(network, hostname, port);
            Assert.AreEqual(RemoteDiscoveryOutcome.Announced, result.Outcome, result.Reason);
            var resolved = await Dns.GetHostAddressesAsync(hostname);
            Assert.IsTrue(resolved.Contains(network.Address), "The advertised custom hostname must resolve to the selected address.");
            using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(3) };
            Assert.AreEqual(HttpStatusCode.Unauthorized, (await http.GetAsync($"http://{hostname}:{port}/api/v1/state")).StatusCode);
            using var evil = new HttpRequestMessage(HttpMethod.Get, $"http://{hostname}:{port}/api/v1/public/info");
            evil.Headers.Host = "evil.example:" + port;
            Assert.AreEqual(HttpStatusCode.Forbidden, (await http.SendAsync(evil)).StatusCode);
            // Exercise an actual legacy A query, not just unsolicited cache seeding.
            using var querySocket = new UdpClient(new IPEndPoint(network.Address, 0));
            querySocket.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, network.Address.GetAddressBytes());
            foreach (var type in new[] { DnsRecordType.A, (DnsRecordType)28 })
            {
                var query = new DnsMessage { Id = (ushort)(40 + (ushort)type) };
                query.Questions.Add(new(hostname, type, DnsClass.IN));
                var watch = System.Diagnostics.Stopwatch.StartNew();
                await querySocket.SendAsync(DnsEncoder.Encode(query), new IPEndPoint(IPAddress.Parse("224.0.0.251"), 5353));
                var reply = await querySocket.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(3));
                watch.Stop();
                Assert.IsTrue(RemoteMdnsPacket.TryRead(reply.Buffer, out var response));
                Assert.AreEqual(query.Id, response!.Id); Assert.AreEqual(5353, reply.RemoteEndPoint.Port);
                Assert.AreEqual(network.Address, reply.RemoteEndPoint.Address);
                Assert.AreEqual(network.Address, DnsParser.ParseA(response.Answers.Single(r => r.Type == DnsRecordType.A).Data));
                Assert.AreEqual(1, response.Answers.Count(r => r.Type == DnsRecordType.NSEC));
                Assert.IsTrue(watch.Elapsed < TimeSpan.FromSeconds(1.5), "Address/negative-AAAA reply must not wait for query retries.");
                TestContext.WriteLine($"Selected-LAN {(ushort)type} query replied in {watch.ElapsedMilliseconds} ms.");
                await Task.Delay(150); // Keep independent probes outside the bounded response-traffic interval.
            }
            var pairing = await authority.StartPairingAsync();
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "tools", "Test-RemotePairingLive.cjs"))) root = root.Parent;
            Assert.IsNotNull(root);
            var runtime = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache", "codex-runtimes", "codex-primary-runtime", "dependencies", "node");
            var start = new System.Diagnostics.ProcessStartInfo(Path.Combine(runtime, "bin", "node.exe"))
            {
                WorkingDirectory = root!.FullName, RedirectStandardInput = true, RedirectStandardOutput = true,
                RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true, WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden
            };
            start.ArgumentList.Add(Path.Combine(root.FullName, "tools", "Test-RemotePairingLive.cjs"));
            start.Environment["NODE_PATH"] = Path.Combine(runtime, "node_modules");
            using var browser = System.Diagnostics.Process.Start(start)!;
            var stdout = browser.StandardOutput.ReadToEndAsync(); var stderr = browser.StandardError.ReadToEndAsync();
            await browser.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { url = RemoteHostname.PairingUrl($"http://{hostname}:{port}", pairing), code = pairing.Code }));
            browser.StandardInput.Close();
            var approvalDeadline = DateTimeOffset.UtcNow.AddSeconds(15);
            while (authority.PendingApproval?.Echo.MobileApproved != true && !browser.HasExited && DateTimeOffset.UtcNow < approvalDeadline)
                await Task.Delay(100);
            if (authority.PendingApproval is { } pendingApproval)
                Assert.IsTrue(await authority.ApprovePairingAsync(pendingApproval.Id));
            try { await browser.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(25)); }
            catch { if (!browser.HasExited) browser.Kill(entireProcessTree: true); throw; }
            var browserError = await stderr;
            var safeStage = browserError.StartsWith("FAIL live pairing at ", StringComparison.Ordinal) && browserError.Contains("; secret-bearing inputs and browser errors suppressed.", StringComparison.Ordinal)
                ? browserError.Trim() : "Live browser pairing failed; secrets deliberately not printed.";
            Assert.AreEqual(0, browser.ExitCode, safeStage);
            await stdout; await stderr;
            Assert.AreEqual(1, authority.Preferences.Devices.Count);
            TestContext.WriteLine("Selected-interface mDNS hostname resolved; wire A query answered from selected IPv4:5353 with exact address and ID. No production pairing/profile mutation.");
        }
        finally { await discovery.WithdrawAsync(); await server.StopAsync(); }
    }

    private sealed record Announcement(RemoteLanInterface Network, string Hostname, int Port);
    private sealed class Discovery : IRemoteDiscovery
    {
        public long NetworkGeneration { get; set; }
        public RemoteDiscoveryHealth Health { get; set; } = RemoteDiscoveryHealth.Unknown;
        public int HealthChecks;
        public bool HealthThrows;
        public Task<RemoteDiscoveryHealth> CheckHealthAsync(CancellationToken cancellationToken = default)
        { HealthChecks++; if (HealthThrows) throw new InvalidOperationException("fixture"); return Task.FromResult(Health); }
        public RemoteDiscoveryOutcome? Failure { get; set; }
        public List<Announcement> Attempts = []; public Announcement? Current;
        public int Conflicts; public bool Fails, Throws; public Action? BeforeResult;
        public Task<RemoteDiscoveryResult> AnnounceAsync(RemoteLanInterface network, string hostname, int port, CancellationToken cancellationToken = default)
        {
            Attempts.Add(new(network, hostname, port)); BeforeResult?.Invoke();
            if (Throws) throw new InvalidOperationException("fixture");
            if (Conflicts-- > 0) return Task.FromResult(new RemoteDiscoveryResult(RemoteDiscoveryOutcome.Conflict));
            if (Fails) return Task.FromResult(new RemoteDiscoveryResult(RemoteDiscoveryOutcome.Unavailable, "FixtureUnavailable"));
            Failure = null; Current = new(network, hostname, port); return Task.FromResult(new RemoteDiscoveryResult(RemoteDiscoveryOutcome.Announced));
        }
        public Task WithdrawAsync(CancellationToken cancellationToken = default) { Current = null; return Task.CompletedTask; }
    }
}
