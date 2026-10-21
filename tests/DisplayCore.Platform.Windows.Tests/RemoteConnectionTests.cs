using System.Security.Cryptography;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using DisplayCore.Platform.Windows.Remote;
using DisplayCore.Remote;

namespace DisplayCore.Platform.Windows.Tests;

public sealed partial class RemoteControlTests
{
    [TestMethod]
    public async Task Connection_actual_HTTP1_socket_can_be_reused_after_Safari_idle_window()
    {
        var network = (await new WindowsRemoteNetworkCatalog(new CaptureLog<WindowsRemoteNetworkCatalog>()).GetAsync()).FirstOrDefault();
        if (network is null) { Assert.Inconclusive("No eligible Private physical LAN; never widen HTTP binding for testing."); return; }
        var reservation = new TcpListener(network.Address, 0); reservation.Start();
        var port = ((IPEndPoint)reservation.LocalEndpoint).Port; reservation.Stop();
        var f = await Fixture.Create(); await using var server = new RemoteServer(f.Authority, f.Facade);
        await server.StartAsync(network, port);
        using var socket = new TcpClient(); await socket.ConnectAsync(network.Address, port);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var stream = socket.GetStream();
        var get = Encoding.ASCII.GetBytes($"GET / HTTP/1.1\r\nHost: {network.Address}:{port}\r\n\r\n");
        await stream.WriteAsync(get, deadline.Token);
        await ReadConnectionPageAsync(stream, deadline.Token);
        await Task.Delay(TimeSpan.FromSeconds(31), deadline.Token);
        // Raw TCP, not HttpClient: a closed socket cannot be concealed by automatic reconnect/retry.
        await stream.WriteAsync(get, deadline.Token);
        await ReadConnectionPageAsync(stream, deadline.Token);
        Assert.AreEqual(0, f.Facade.Reads + f.Facade.Applies);
        TestContext.WriteLine("Same physical HTTP/1 socket served a second page after 31 seconds idle. Not physical Safari acceptance.");
    }

    private static async Task ReadConnectionPageAsync(NetworkStream stream, CancellationToken ct)
    {
        var header = new List<byte>(); var one = new byte[1];
        while (header.Count < 16384)
        {
            var read = await stream.ReadAsync(one, ct);
            Assert.AreEqual(1, read, "HTTP connection closed before the response headers completed.");
            header.Add(one[0]);
            if (header.Count >= 4 && header[^4] == 13 && header[^3] == 10 && header[^2] == 13 && header[^1] == 10) break;
        }
        var text = Encoding.ASCII.GetString(header.ToArray());
        StringAssert.StartsWith(text, "HTTP/1.1 200");
        var match = Regex.Match(text, @"(?im)^Content-Length: (\d+)\r?$");
        Assert.IsTrue(match.Success, "Static page must have explicit framing.");
        var length = int.Parse(match.Groups[1].Value);
        Assert.IsTrue(length is > 0 and < 65536);
        var body = new byte[length]; await stream.ReadExactlyAsync(body, ct);
        StringAssert.Contains(Encoding.UTF8.GetString(body), "DisplayCore Remote");
    }

    [TestMethod]
    public async Task Connection_actual_slow_headers_are_still_closed_within_the_short_header_budget()
    {
        var network = (await new WindowsRemoteNetworkCatalog(new CaptureLog<WindowsRemoteNetworkCatalog>()).GetAsync()).FirstOrDefault();
        if (network is null) { Assert.Inconclusive("No eligible Private physical LAN; never widen HTTP binding for testing."); return; }
        var reservation = new TcpListener(network.Address, 0); reservation.Start();
        var port = ((IPEndPoint)reservation.LocalEndpoint).Port; reservation.Stop();
        var f = await Fixture.Create(); await using var server = new RemoteServer(f.Authority, f.Facade);
        await server.StartAsync(network, port);
        using var socket = new TcpClient(); await socket.ConnectAsync(network.Address, port);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(9));
        var stream = socket.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"GET / HTTP/1.1\r\nHost: {network.Address}:{port}\r\n"), deadline.Token);
        var buffer = new byte[512]; var count = await stream.ReadAsync(buffer, deadline.Token);
        if (count > 0) StringAssert.StartsWith(Encoding.ASCII.GetString(buffer, 0, count), "HTTP/1.1 408");
        Assert.AreEqual(0, f.Facade.Reads + f.Facade.Applies);
    }

    [TestMethod]
    public async Task Connection_actual_idle_occupancy_keeps_the_32_socket_cap_and_releases_capacity()
    {
        var network = (await new WindowsRemoteNetworkCatalog(new CaptureLog<WindowsRemoteNetworkCatalog>()).GetAsync()).FirstOrDefault();
        if (network is null) { Assert.Inconclusive("No eligible Private physical LAN; never widen HTTP binding for testing."); return; }
        var reservation = new TcpListener(network.Address, 0); reservation.Start();
        var port = ((IPEndPoint)reservation.LocalEndpoint).Port; reservation.Stop();
        var f = await Fixture.Create(); await using var server = new RemoteServer(f.Authority, f.Facade);
        await server.StartAsync(network, port);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var get = Encoding.ASCII.GetBytes($"GET / HTTP/1.1\r\nHost: {network.Address}:{port}\r\n\r\n");
        var sockets = new List<TcpClient>();
        try
        {
            for (var i = 0; i < 32; i++)
            {
                var socket = new TcpClient(); sockets.Add(socket);
                await socket.ConnectAsync(network.Address, port, deadline.Token);
                await socket.GetStream().WriteAsync(get, deadline.Token);
                await ReadConnectionPageAsync(socket.GetStream(), deadline.Token);
            }
            using var excess = new TcpClient();
            try
            {
                await excess.ConnectAsync(network.Address, port, deadline.Token);
                await excess.GetStream().WriteAsync(get, deadline.Token);
                Assert.AreEqual(0, await excess.GetStream().ReadAsync(new byte[1], deadline.Token), "The 33rd connection must not be served.");
            }
            catch (IOException) { /* A reset is also an explicit capacity rejection. */ }
            catch (SocketException) { /* The transport can reject before accepting the socket. */ }
            sockets[0].Dispose(); await Task.Delay(300, deadline.Token);
            using var replacement = new TcpClient();
            await replacement.ConnectAsync(network.Address, port, deadline.Token);
            await replacement.GetStream().WriteAsync(get, deadline.Token);
            await ReadConnectionPageAsync(replacement.GetStream(), deadline.Token);
            Assert.AreEqual(0, f.Facade.Reads + f.Facade.Applies);
        }
        finally { foreach (var socket in sockets) socket.Dispose(); }
    }

    [DataTestMethod]
    [DataRow("/")][DataRow("/pair")]
    public async Task Connection_bootstrap_is_self_contained_with_exact_CSP_hashes(string path)
    {
        var f = await Fixture.Create(); var response = await f.Send(path);
        Assert.AreEqual(200, response.Code);
        Assert.IsFalse(response.Body.Contains("href=\"/app.css\""));
        Assert.IsFalse(response.Body.Contains("src=\"/startup.js\""));
        StringAssert.Contains(response.Body, "id=\"startup-error\"");
        var csp = response.Headers.ContentSecurityPolicy.ToString();
        foreach (var tag in new[] { "style", "script" })
        {
            var block = Regex.Match(response.Body, "<" + tag + ">([\\s\\S]*?)</" + tag + ">").Groups[1].Value;
            Assert.IsTrue(block.Length > 0);
            Assert.IsFalse(block.Contains('\r')); // Browser normalization must not invalidate hashes on Windows.
            var hash = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(block)));
            StringAssert.Contains(csp, "'sha256-" + hash + "'");
        }
        Assert.IsFalse(csp.Contains("unsafe-inline")); Assert.IsFalse(csp.Contains("unsafe-eval"));
        StringAssert.Contains(csp, "frame-ancestors 'none'");
        Assert.AreEqual("no-store", response.Headers.CacheControl.ToString());
    }

    [DataTestMethod]
    [DataRow("/")][DataRow("/pair")][DataRow("/app.js")][DataRow("/app.css")][DataRow("/touch-echo.js")]
    public async Task Connection_static_responses_have_exact_UTF8_lengths_and_remain_public_only(string path)
    {
        var f = await Fixture.Create(); var response = await f.Send(path);
        Assert.AreEqual(200, response.Code);
        Assert.AreEqual((long)Encoding.UTF8.GetByteCount(response.Body), response.Headers.ContentLength);
        Assert.IsFalse(response.Headers.ContainsKey("Set-Cookie"));
        Assert.AreEqual(0, f.Authority.Preferences.Devices.Count);
        Assert.AreEqual(0, f.Facade.Reads + f.Facade.Applies);
    }

    [TestMethod]
    public void Connection_observations_are_bounded_redacted_and_ephemeral()
    {
        var diagnostics = new RemoteConnectionDiagnostics();
        for (var i = 0; i < 100; i++) diagnostics.Record("/secret?token=do-not-store", 200, i);
        Assert.AreEqual(32, diagnostics.Recent.Count);
        Assert.IsTrue(diagnostics.Recent.All(o => o.Stage == "Other" && !o.ToString().Contains("secret")));
        Assert.AreEqual(68L, diagnostics.Recent[0].Milliseconds);
        diagnostics.Record("/", 0, -1);
        Assert.AreEqual("Page", diagnostics.Recent[^1].Stage);
        Assert.AreEqual(0L, diagnostics.Recent[^1].Milliseconds);
        diagnostics.Reset(); Assert.AreEqual(0, diagnostics.Recent.Count);
    }

    [TestMethod]
    public async Task Connection_observations_do_not_open_any_remote_diagnostics_route_or_grant_authentication()
    {
        var f = await Fixture.Create();
        await f.Send("/"); await f.Send("/api/v1/me");
        Assert.AreEqual("Page", f.Server.RecentRequests[0].Stage);
        Assert.AreEqual(401, f.Server.RecentRequests[^1].StatusCode);
        Assert.AreEqual(401, (await f.Send("/api/v1/state")).Code);
        Assert.AreEqual(404, (await f.Send("/api/v1/connection-diagnostics")).Code);
        Assert.AreEqual(0, f.Authority.Preferences.Devices.Count);
    }

    [TestMethod]
    public async Task Connection_observations_exclude_self_probes_and_rejected_hosts()
    {
        var f = await Fixture.Create();
        await f.Send("/", peer: "192.168.50.10");
        await f.Send("/", host: "attacker.example:48721");
        Assert.AreEqual(0, f.Server.RecentRequests.Count);
    }
}
