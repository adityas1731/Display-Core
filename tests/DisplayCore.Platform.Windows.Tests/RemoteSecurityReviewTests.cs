using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using DisplayCore.Remote;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;

namespace DisplayCore.Platform.Windows.Tests;

public sealed partial class RemoteControlTests
{
    [TestMethod]
    public async Task Security_echo_invalid_peer_cannot_poison_other_peer_admission()
    {
        var f = await Fixture.Create();
        var p = await f.Authority.StartPairingAsync();
        var receipt = (await f.Authority.PairAsync(null, p.Code, "Synthetic", "Browser"))!.Receipt;
        for (var i = 0; i < 12; i++)
        {
            using var invalid = BeginSecurityEcho(f, "192.168.50.99", Hello(new string('x', 43)));
            await invalid.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.AreEqual(1, invalid.Feature.Upgrades);
            Assert.AreEqual(0, invalid.Feature.Socket.States);
        }
        Assert.IsNotNull(f.Authority.PendingApproval);
        using var valid = BeginSecurityEcho(f, "192.168.50.20", Hello(receipt));
        await valid.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.AreEqual(1, valid.Feature.Upgrades);
        Assert.AreEqual(1, valid.Feature.Socket.States);
        Assert.AreEqual(0, f.Authority.Preferences.Devices.Count); // Neither consent supplied.
    }

    [TestMethod]
    public async Task Security_echo_silent_peer_does_not_block_valid_peer()
    {
        var f = await Fixture.Create();
        var p = await f.Authority.StartPairingAsync();
        var receipt = (await f.Authority.PairAsync(null, p.Code, "Synthetic", "Browser"))!.Receipt;
        using var idle = BeginSecurityEcho(f, "192.168.50.99", null);
        await idle.Feature.Socket.FirstRead.Task.WaitAsync(TimeSpan.FromSeconds(2));
        using var duplicatePeer = BeginSecurityEcho(f, "192.168.50.99", Hello(receipt));
        await duplicatePeer.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.AreEqual(429, duplicatePeer.Context.Response.StatusCode);
        Assert.AreEqual(0, duplicatePeer.Feature.Upgrades);
        using var valid = BeginSecurityEcho(f, "192.168.50.20", Hello(receipt));
        await valid.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.AreEqual(1, valid.Feature.Socket.States);
        idle.Cancel();
        await idle.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.AreEqual(0, f.Authority.Preferences.Devices.Count);
    }

    [TestMethod]
    public async Task Security_echo_global_occupancy_is_bounded_and_recovers_after_abort()
    {
        var f = await Fixture.Create();
        var pending = new List<SecurityEchoAttempt>();
        try
        {
            for (var i = 1; i <= 8; i++)
            {
                var attempt = BeginSecurityEcho(f, "192.168.50." + i, null);
                pending.Add(attempt);
                await attempt.Feature.Socket.FirstRead.Task.WaitAsync(TimeSpan.FromSeconds(2));
            }
            using var ninth = BeginSecurityEcho(f, "192.168.50.90", Hello(new string('x', 43)));
            await ninth.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.AreEqual(429, ninth.Context.Response.StatusCode);
            Assert.AreEqual(0, ninth.Feature.Upgrades);
            pending[0].Cancel();
            await pending[0].Task.WaitAsync(TimeSpan.FromSeconds(2));
            using var recovered = BeginSecurityEcho(f, "192.168.50.90", Hello(new string('x', 43)));
            await recovered.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.AreEqual(1, recovered.Feature.Upgrades);
        }
        finally
        {
            foreach (var attempt in pending) attempt.Cancel();
            await Task.WhenAll(pending.Select(a => a.Task)).WaitAsync(TimeSpan.FromSeconds(2));
            foreach (var attempt in pending) attempt.Dispose();
        }
    }

    [TestMethod]
    public async Task Security_echo_verified_lease_releases_hello_capacity_and_rejects_duplicate()
    {
        var f = await Fixture.Create();
        var p = await f.Authority.StartPairingAsync();
        var receipt = (await f.Authority.PairAsync(null, p.Code, "Synthetic", "Browser"))!.Receipt;
        using var incumbent = BeginSecurityEcho(f, "192.168.50.20", Hello(receipt), holdAfterHello: true);
        await incumbent.Feature.Socket.FirstState.Task.WaitAsync(TimeSpan.FromSeconds(2));
        var id = f.Authority.PendingApproval!.Id;
        using var duplicate = BeginSecurityEcho(f, "192.168.50.20", Hello(receipt));
        await duplicate.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.AreEqual(1, duplicate.Feature.Upgrades); // Receipt, not pre-auth transport, owns exclusivity.
        Assert.AreEqual(0, duplicate.Feature.Socket.States);
        Assert.AreEqual(id, f.Authority.PendingApproval!.Id);
        Assert.IsFalse(await f.Authority.ApprovePairingAsync(id));
        Assert.IsNull(await f.Authority.ClaimPairingAsync(receipt));
        incumbent.Cancel();
        await incumbent.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.IsNull(f.Authority.PendingApproval);
        Assert.AreEqual(0, f.Authority.Preferences.Devices.Count);
    }

    [DataTestMethod]
    [DataRow("null")]
    [DataRow("{}")]
    [DataRow("{")]
    [DataRow("{\"receipt\":\"short\"}")]
    [DataRow("{\"receipt\":null}")]
    [DataRow("{\"receipt\":\"xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx\",\"desktopApproved\":true}")]
    public async Task Security_echo_malformed_hello_releases_slot_without_cancelling_pairing(string payload)
    {
        var f = await Fixture.Create();
        var p = await f.Authority.StartPairingAsync();
        var receipt = (await f.Authority.PairAsync(null, p.Code, "Synthetic", "Browser"))!.Receipt;
        using var invalid = BeginSecurityEcho(f, "192.168.50.20", payload);
        await invalid.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.IsNotNull(f.Authority.PendingApproval);
        using var valid = BeginSecurityEcho(f, "192.168.50.20", Hello(receipt));
        await valid.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.AreEqual(1, valid.Feature.Socket.States);
    }

    [TestMethod]
    public async Task Security_echo_upgrade_failure_releases_peer_slot()
    {
        var f = await Fixture.Create();
        using var broken = BeginSecurityEcho(f, "192.168.50.20", "{}", failUpgrade: true);
        await broken.Task.WaitAsync(TimeSpan.FromSeconds(2));
        using var next = BeginSecurityEcho(f, "192.168.50.20", "{}");
        await next.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.AreEqual(1, next.Feature.Upgrades);
    }

    [TestMethod]
    public async Task Security_csrf_from_other_or_revoked_device_cannot_mutate_live_session()
    {
        var f = await Fixture.Create();
        var first = await f.Pair();
        var second = await f.Pair();
        Assert.AreEqual(403, (await f.Send(f.ApplyPath, "POST", second.Cookie, RemoteAuthority.Csrf(first.Cookie))).Code);
        await f.Authority.RevokeAsync(first.Device.Id);
        Assert.AreEqual(401, (await f.Send(f.ApplyPath, "POST", first.Cookie, RemoteAuthority.Csrf(first.Cookie))).Code);
        Assert.AreEqual(403, (await f.Send(f.ApplyPath, "POST", second.Cookie, RemoteAuthority.Csrf(first.Cookie))).Code);
        Assert.AreEqual(200, (await f.Send(f.ApplyPath, "POST", second.Cookie, RemoteAuthority.Csrf(second.Cookie))).Code);
        Assert.AreEqual(1, f.Facade.Applies);
    }

    [TestMethod]
    public async Task Security_revoked_cookie_never_revives_after_new_pairing()
    {
        var f = await Fixture.Create();
        var old = await f.Pair();
        await f.Authority.RevokeAsync(old.Device.Id);
        var replacement = await f.Pair();
        Assert.AreEqual(401, (await f.Send("/api/v1/profiles", cookie: old.Cookie)).Code);
        Assert.AreEqual(200, (await f.Send("/api/v1/profiles", cookie: replacement.Cookie)).Code);
        Assert.AreNotEqual(old.Device.Id, replacement.Device.Id);
    }

    [TestMethod]
    public async Task Security_expired_cookie_fails_http_reads_and_apply_without_mutation()
    {
        var f = await Fixture.Create();
        var credential = await f.Pair();
        f.Time.Advance(TimeSpan.FromDays(30));
        Assert.AreEqual(401, (await f.Send("/api/v1/profiles", cookie: credential.Cookie)).Code);
        Assert.AreEqual(401, (await f.Send(f.ApplyPath, "POST", credential.Cookie, RemoteAuthority.Csrf(credential.Cookie))).Code);
        Assert.AreEqual(0, f.Facade.Applies);
    }

    private static string Hello(string receipt) => JsonSerializer.Serialize(new { receipt });

    private static SecurityEchoAttempt BeginSecurityEcho(Fixture fixture, string peer, string? hello,
        bool holdAfterHello = false, bool failUpgrade = false) => new(fixture, peer, hello, holdAfterHello, failUpgrade);

    private sealed class SecurityEchoAttempt : IDisposable
    {
        private readonly CancellationTokenSource _abort = new();
        private readonly ServiceProvider _services = new ServiceCollection().AddLogging().AddOptions().BuildServiceProvider();
        public DefaultHttpContext Context { get; } = new();
        public SecurityEchoFeature Feature { get; }
        public Task Task { get; }
        public SecurityEchoAttempt(Fixture fixture, string peer, string? hello, bool holdAfterHello, bool failUpgrade)
        {
            Context.RequestServices = _services;
            Context.RequestAborted = _abort.Token;
            Context.Request.Method = "GET";
            Context.Request.Path = "/api/v1/pair/echo";
            Context.Request.Scheme = "http";
            Context.Request.Host = new HostString("192.168.50.10:48721");
            Context.Request.Headers.Origin = "http://192.168.50.10:48721";
            Context.Connection.RemoteIpAddress = IPAddress.Parse(peer);
            Context.Response.Body = new MemoryStream();
            Feature = new(hello, holdAfterHello, failUpgrade);
            Context.Features.Set<IHttpWebSocketFeature>(Feature);
            Task = fixture.Server.HandleAsync(Context);
        }
        public void Cancel() => _abort.Cancel();
        public void Dispose()
        {
            _abort.Cancel(); _abort.Dispose(); _services.Dispose();
            Context.Response.Body.Dispose(); Feature.Socket.Dispose();
        }
    }

    private sealed class SecurityEchoFeature(string? hello, bool holdAfterHello, bool failUpgrade) : IHttpWebSocketFeature
    {
        public bool IsWebSocketRequest => true;
        public int Upgrades;
        public SecurityEchoSocket Socket { get; } = new(hello, holdAfterHello);
        public Task<WebSocket> AcceptAsync(WebSocketAcceptContext context)
        {
            Upgrades++;
            if (failUpgrade) throw new WebSocketException("Synthetic upgrade failure");
            return Task.FromResult<WebSocket>(Socket);
        }
    }

    private sealed class SecurityEchoSocket(string? hello, bool holdAfterHello) : WebSocket
    {
        private readonly byte[]? _hello = hello is null ? null : Encoding.UTF8.GetBytes(hello);
        private int _reads;
        private WebSocketState _state = WebSocketState.Open;
        public int States;
        public TaskCompletionSource FirstRead { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource FirstState { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override WebSocketCloseStatus? CloseStatus => null;
        public override string? CloseStatusDescription => null;
        public override WebSocketState State => _state;
        public override string? SubProtocol => null;
        public override void Abort() => _state = WebSocketState.Aborted;
        public override void Dispose() => _state = WebSocketState.Closed;
        public override Task CloseAsync(WebSocketCloseStatus status, string? description, CancellationToken ct)
        { _state = WebSocketState.Closed; return System.Threading.Tasks.Task.CompletedTask; }
        public override Task CloseOutputAsync(WebSocketCloseStatus status, string? description, CancellationToken ct)
        { _state = WebSocketState.CloseSent; return System.Threading.Tasks.Task.CompletedTask; }
        public override async Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken ct)
        {
            FirstRead.TrySetResult();
            if (_reads++ == 0 && _hello is not null)
            {
                _hello.AsSpan().CopyTo(buffer.AsSpan());
                return new(_hello.Length, WebSocketMessageType.Text, true);
            }
            if (_hello is null || holdAfterHello) await System.Threading.Tasks.Task.Delay(Timeout.Infinite, ct);
            _state = WebSocketState.CloseReceived;
            return new(0, WebSocketMessageType.Close, true);
        }
        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType type, bool end, CancellationToken ct)
        { States++; FirstState.TrySetResult(); return System.Threading.Tasks.Task.CompletedTask; }
    }
}
