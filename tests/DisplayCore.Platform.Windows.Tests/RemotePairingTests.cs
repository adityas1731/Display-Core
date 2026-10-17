using System.Net;
using System.Text.Json;
using DisplayCore.Application.Remote;
using DisplayCore.Platform.Windows.Persistence;
using DisplayCore.Platform.Windows.Remote;
using DisplayCore.Remote;

namespace DisplayCore.Platform.Windows.Tests;

// Only tests combine these three steps; production has no automatic approval path.
internal static class RemoteApprovalTestExtensions
{
    internal static async Task<PairedCredential?> PairApprovedAsync(this RemoteAuthority authority,
        string? token, string? code, string? name, string browser, CancellationToken ct=default)
    {
        var pending=await authority.PairAsync(token,code,name,browser,ct);
        if(pending is null)return null;
        var lease=await authority.PrepareEchoAsync(pending.Receipt,ct);
        if(lease is null)return null;
        var approval=authority.PendingApproval;
        if(approval is null||!await authority.ApprovePairingAsync(approval.Id,ct))return null;
        return await authority.ClaimPairingAsync(pending.Receipt,ct);
    }
    internal static async Task<Guid?> PrepareEchoAsync(this RemoteAuthority authority,string receipt,CancellationToken ct=default)
    {
        var lease=await authority.AttachTouchEchoAsync(receipt,ct);
        if(lease is null)return null;
        if(!await authority.SendTouchEchoAsync(lease.Value,new("start",1),ct)
            ||!await authority.SendTouchEchoAsync(lease.Value,new("move",2,1),ct)
            ||!await authority.SendTouchEchoAsync(lease.Value,new("approve",3,1),ct))return null;
        return lease;
    }
}
public sealed partial class RemoteControlTests
{
    [DataTestMethod]
    [DataRow(0)][DataRow(1)][DataRow(2)]
    public async Task Cleanup_preserves_persisted_remote_schema_identity_devices_and_transport_cutover(int generation)
    {
        var f = await Fixture.Create();
        var paired = await f.Pair();
        var revoked = await f.Pair();
        await f.Authority.RevokeAsync(revoked.Device.Id);
        var before = f.Authority.Preferences;
        var hostname = RemoteHostname.For(before.ServerId, 2);
        var directory = Path.Combine(Path.GetTempPath(), "DisplayCore-cleanup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "remote-control.json");
        try
        {
            // Literal existing on-disk field names, including the historical transport marker.
            var json = $$"""
                {"SchemaVersion":1,"ServerId":"{{before.ServerId}}","Enabled":true,
                 "InterfaceId":"wifi","Port":48729,"SelectedAddress":"192.168.50.10",
                 "LocalHostname":"{{hostname}}","SecureTransportVersion":{{generation}},
                 "Devices":{{JsonSerializer.Serialize(before.Devices)}}}
                """;
            await File.WriteAllTextAsync(path, json);
            var store = new JsonRemoteControlStore(path);
            var authority = new RemoteAuthority(store, f.Time);
            await authority.LoadAsync();
            var after = authority.Preferences;
            Assert.AreEqual(before.ServerId, after.ServerId);
            Assert.AreEqual(1, after.SchemaVersion);
            Assert.AreEqual(2, after.SecureTransportVersion);
            Assert.IsTrue(after.Enabled);
            Assert.AreEqual("wifi", after.InterfaceId);
            Assert.AreEqual(48729, after.Port);
            Assert.AreEqual("192.168.50.10", after.SelectedAddress);
            Assert.AreEqual(hostname, after.LocalHostname);
            CollectionAssert.AreEqual(before.Devices.Select(d => generation < 2 ? d with { Revoked = true } : d).ToArray(), after.Devices.ToArray());
            Assert.AreEqual(generation == 2, await authority.AuthenticateAsync(paired.Cookie) is not null);
            Assert.IsNull(await authority.AuthenticateAsync(revoked.Cookie));
            var reopened = new RemoteAuthority(store, f.Time);
            await reopened.LoadAsync();
            Assert.AreEqual(generation == 2, await reopened.AuthenticateAsync(paired.Cookie) is not null);
            Assert.AreEqual(hostname, reopened.Preferences.LocalHostname);
            var persisted = await File.ReadAllTextAsync(path);
            Assert.IsFalse(persisted.Contains(paired.Cookie[33..], StringComparison.Ordinal));
            Assert.IsFalse(persisted.Contains(revoked.Cookie[33..], StringComparison.Ordinal));
        }
        finally { Directory.Delete(directory, true); }
    }

    [TestMethod]
    public async Task Cleanup_keeps_certificate_trust_and_remote_approval_paths_unrouted()
    {
        var f = await Fixture.Create();
        var paired = await f.Pair();
        foreach (var path in new[] { "/trust.mobileconfig", "/trust.cer", "/api/v1/trust", "/api/v1/pair/approve" })
        {
            Assert.AreEqual(404, (await f.Send(path, cookie: paired.Cookie)).Code);
            Assert.AreEqual(404, (await f.Send(path, "POST", paired.Cookie, RemoteAuthority.Csrf(paired.Cookie), body: "{}")).Code);
        }
        Assert.AreEqual(0, f.Facade.Reads + f.Facade.Applies);
        Assert.IsNull(typeof(RemoteServer).Assembly.GetType("DisplayCore.Remote.IRemoteTlsCertificates"));
        Assert.IsNull(typeof(RemoteServer).Assembly.GetType("DisplayCore.Remote.RemoteTrustInfo"));
        Assert.IsNull(typeof(RemoteServer).Assembly.GetType("DisplayCore.Remote.RemoteTrustProfile"));
        Assert.IsNull(typeof(WindowsRemoteNetworkCatalog).Assembly.GetType("DisplayCore.Platform.Windows.Remote.WindowsRemoteTlsCertificates"));
    }

    [TestMethod]
    public async Task Trusted_lan_listener_serves_http_without_certificate_setup_and_rejects_https()
    {
        var network=(await new WindowsRemoteNetworkCatalog(new CaptureLog<WindowsRemoteNetworkCatalog>()).GetAsync()).FirstOrDefault();
        if(network is null){Assert.Inconclusive("No eligible private physical LAN; never widen the listener for a test.");return;}
        var f=await Fixture.Create();var id=f.Authority.Preferences.ServerId;
        var reservation=new System.Net.Sockets.TcpListener(network.Address,0);reservation.Start();
        var port=((IPEndPoint)reservation.LocalEndpoint).Port;reservation.Stop();
        await using var server=new RemoteServer(f.Authority,f.Facade);
        server.ConfigureHostname(RemoteHostname.For(id));await server.StartAsync(network,port);
        using var client=new HttpClient(new SocketsHttpHandler {UseProxy=false}){Timeout=TimeSpan.FromSeconds(5)};
        Assert.AreEqual("http",new Uri(server.Address!).Scheme);
        var timing=System.Diagnostics.Stopwatch.StartNew();
        Assert.AreEqual(HttpStatusCode.Unauthorized,(await client.GetAsync(server.Address+"/api/v1/state")).StatusCode);
        var cold=timing.ElapsedMilliseconds;timing.Restart();
        Assert.AreEqual(HttpStatusCode.OK,(await client.GetAsync(server.Address+"/api/v1/public/info")).StatusCode);
        TestContext.WriteLine($"Synthetic HTTP: cold request {cold} ms; reused request {timing.ElapsedMilliseconds} ms. Not Safari latency.");
        await Assert.ThrowsExceptionAsync<HttpRequestException>(()=>client.GetAsync(server.Address!.Replace("http://","https://")+"/api/v1/public/info"));
        Assert.AreEqual(0,f.Facade.Reads+f.Facade.Applies);
    }
    [TestMethod]
    public async Task Pending_pairing_has_no_credential_until_desktop_approval_and_single_claim()
    {
        var f=await Fixture.Create();var bootstrap=await f.Authority.StartPairingAsync();
        var pending=await f.Send("/api/v1/pair","POST",body:JsonSerializer.Serialize(new {code=bootstrap.Code,name="Phone"}));
        Assert.AreEqual(202,pending.Code);Assert.IsFalse(pending.Headers.ContainsKey("Set-Cookie"));
        Assert.AreEqual(0,f.Authority.Preferences.Devices.Count);
        using var json=JsonDocument.Parse(pending.Body);var receipt=json.RootElement.GetProperty("receipt").GetString()!;
        Assert.AreEqual("touch-echo",json.RootElement.GetProperty("interaction").GetString());
        Assert.IsFalse(json.RootElement.TryGetProperty("confirmationPatternImage",out _));
        Assert.IsFalse(json.RootElement.TryGetProperty("confirmationPhrase",out _));
        var claim=JsonSerializer.Serialize(new {receipt});
        Assert.AreEqual(202,(await f.Send("/api/v1/pair/claim","POST",body:claim)).Code);
        Assert.AreEqual(401,(await f.Send("/api/v1/profiles")).Code);
        Assert.IsFalse(await f.Authority.ApprovePairingAsync(Guid.NewGuid()));
        Assert.IsFalse(await f.Authority.ApprovePairingAsync(f.Authority.PendingApproval!.Id));
        var lease=(await f.Authority.AttachTouchEchoAsync(receipt))!.Value;
        Assert.IsTrue(await f.Authority.SendTouchEchoAsync(lease,new("start",1)));
        Assert.IsTrue(await f.Authority.SendTouchEchoAsync(lease,new("move",2,1)));
        var id=f.Authority.PendingApproval!.Id;Assert.IsFalse(await f.Authority.ApprovePairingAsync(id));
        Assert.IsNull(await f.Authority.ClaimPairingAsync(new string('x',43)));
        Assert.AreEqual(202,(await f.Send("/api/v1/pair/claim","POST",body:claim)).Code);
        Assert.IsTrue(await f.Authority.SendTouchEchoAsync(lease,new("approve",3,1)));
        Assert.AreEqual(202,(await f.Send("/api/v1/pair/claim","POST",body:claim)).Code);
        Assert.IsTrue(await f.Authority.ApprovePairingAsync(id));
        Assert.IsFalse(await f.Authority.ApprovePairingAsync(id));
        var paired=await f.Send("/api/v1/pair/claim","POST",body:claim);
        Assert.AreEqual(200,paired.Code);Assert.IsFalse(paired.Headers.SetCookie.ToString().Contains("secure",StringComparison.OrdinalIgnoreCase));
        Assert.AreEqual(401,(await f.Send("/api/v1/pair/claim","POST",body:claim)).Code);
        Assert.AreEqual(1,f.Authority.Preferences.Devices.Count);
        Assert.IsFalse(JsonSerializer.Serialize(f.Store.Preferences).Contains(receipt));
        Assert.IsFalse(string.Join("\n",f.AuthorityLog.Messages.Concat(f.ServerLog.Messages)).Contains(receipt));
    }
    [TestMethod]
    public async Task Pending_approval_preserves_original_expiry_cancel_and_stop()
    {
        var f=await Fixture.Create();var session=await f.Authority.StartPairingAsync();
        var request=await f.Authority.PairAsync(session.Token,null,"Phone","Safari");
        var lease=(await f.Authority.PrepareEchoAsync(request!.Receipt))!.Value;
        Assert.IsTrue(await f.Authority.SendTouchEchoAsync(lease,new("approve",4)));
        f.Time.Advance(TimeSpan.FromSeconds(59));Assert.IsTrue(await f.Authority.ApprovePairingAsync(f.Authority.PendingApproval!.Id));
        f.Time.Advance(TimeSpan.FromSeconds(1));Assert.IsNull(await f.Authority.ClaimPairingAsync(request!.Receipt));
        session=await f.Authority.StartPairingAsync();request=await f.Authority.PairAsync(session.Token,null,"Phone","Safari");
        await f.Authority.CancelPairingAsync();Assert.IsNull(await f.Authority.ClaimPairingAsync(request!.Receipt));
        session=await f.Authority.StartPairingAsync();request=await f.Authority.PairAsync(session.Token,null,"Phone","Safari");
        await f.Server.StopAsync();Assert.IsNull(await f.Authority.ClaimPairingAsync(request!.Receipt));
        Assert.AreEqual(0,f.Authority.Preferences.Devices.Count);
    }
    [TestMethod]
    public async Task Pending_pairing_is_bounded_and_claim_persistence_failure_consumes_it()
    {
        var f=await Fixture.Create();var session=await f.Authority.StartPairingAsync();
        var requests=await Task.WhenAll(Enumerable.Range(0,8).Select(_=>f.Authority.PairAsync(session.Token,null,"Phone","Safari")));
        var receipt=requests.Single(r=>r is not null)!;
        var lease=(await f.Authority.PrepareEchoAsync(receipt.Receipt))!.Value;
        Assert.IsTrue(await f.Authority.ApprovePairingAsync(f.Authority.PendingApproval!.Id));
        Assert.IsTrue(await f.Authority.SendTouchEchoAsync(lease,new("approve",4)));
        f.Store.ThrowOnSave=true;
        await Assert.ThrowsExceptionAsync<IOException>(()=>f.Authority.ClaimPairingAsync(receipt.Receipt));
        Assert.IsNull(await f.Authority.ClaimPairingAsync(receipt.Receipt));Assert.AreEqual(0,f.Authority.Preferences.Devices.Count);
    }
    [DataTestMethod]
    [DataRow(0)][DataRow(1)]
    public async Task Trusted_lan_cutover_revokes_previous_transport_credentials_once_and_preserves_server_identity(int previousVersion)
    {
        var f=await Fixture.Create();var credential=await f.Pair();var identity=f.Authority.Preferences.ServerId;
        f.Store.Preferences=f.Store.Preferences! with {SecureTransportVersion=previousVersion};
        var reopened=new RemoteAuthority(f.Store,f.Time);await reopened.LoadAsync();
        Assert.AreEqual(identity,reopened.Preferences.ServerId);Assert.AreEqual(2,reopened.Preferences.SecureTransportVersion);
        Assert.IsTrue(reopened.Preferences.Devices.Single().Revoked);Assert.IsNull(await reopened.AuthenticateAsync(credential.Cookie));
        var session=await reopened.StartPairingAsync();var fresh=await reopened.PairApprovedAsync(session.Token,null,"Fresh","Safari");
        var restarted=new RemoteAuthority(f.Store,f.Time);await restarted.LoadAsync();
        Assert.IsNotNull(await restarted.AuthenticateAsync(fresh!.Cookie));
    }
    [TestMethod]
    public async Task Https_scheme_is_denied_even_with_valid_cookie_and_no_remote_approve_endpoint_exists()
    {
        var f=await Fixture.Create();var p=await f.Pair();
        Assert.AreEqual(403,(await f.Send("/api/v1/state",cookie:p.Cookie,scheme:"https")).Code);
        Assert.AreEqual(404,(await f.Send("/api/v1/pair/approve","POST",p.Cookie,RemoteAuthority.Csrf(p.Cookie))).Code);
        Assert.AreEqual(403,(await f.Send("/api/v1/pair/claim","POST",body:"{}",origin:"https://192.168.50.10:48721")).Code);
    }
    [TestMethod]
    public async Task Http_pairing_always_requires_name_and_code_even_with_valid_legacy_qr_token()
    {
        var f=await Fixture.Create();var p=await f.Authority.StartPairingAsync();
        foreach(var body in new[]{JsonSerializer.Serialize(new{token=p.Token,name="Phone"}),
            JsonSerializer.Serialize(new{token=p.Token,code=p.Code,name="Phone"}),
            JsonSerializer.Serialize(new{code=p.Code}),JsonSerializer.Serialize(new{name="Phone"})})
        {
            var denied=await f.Send("/api/v1/pair","POST",body:body);
            Assert.AreEqual(401,denied.Code);Assert.IsFalse(denied.Headers.ContainsKey("Set-Cookie"));
            Assert.IsNull(f.Authority.PendingApproval);
        }
        Assert.AreEqual(0,f.Authority.Preferences.Devices.Count);
        Assert.AreEqual(202,(await f.Send("/api/v1/pair","POST",body:JsonSerializer.Serialize(new{code=p.Code,name="Phone"}))).Code);
    }
}
