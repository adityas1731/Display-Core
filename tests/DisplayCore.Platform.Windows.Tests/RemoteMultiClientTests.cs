using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using DisplayCore.Application.Displays;
using DisplayCore.Application.Profiles;
using DisplayCore.Application.Remote;
using DisplayCore.Core.Displays;
using DisplayCore.Platform.Windows.Remote;
using DisplayCore.Remote;

namespace DisplayCore.Platform.Windows.Tests;

public sealed partial class RemoteControlTests
{
    [DataTestMethod]
    [DataRow(ProfileApplyStatus.Applied, 200)]
    [DataRow(ProfileApplyStatus.FailedBeforeMutation, 422)]
    [DataRow(ProfileApplyStatus.PartiallyApplied, 422)]
    [DataRow(ProfileApplyStatus.RolledBack, 422)]
    [DataRow(ProfileApplyStatus.RollbackFailed, 422)]
    public async Task MultiClient_apply_keeps_me_available_state_busy_and_credentials_independent(ProfileApplyStatus outcome, int code)
    {
        var f = await Fixture.Create(); var a = await f.Pair(); var b = await f.Pair();
        var profiles = new Profiles(); var displays = new Displays(profiles.Profile.Displays.Single());
        displays.Rate = new(120, 1);
        var completion = new TaskCompletionSource<ProfileApplyResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        profiles.Pending = completion.Task;
        var commands = new ProfileCommandService(profiles, mutations: new DisplayMutationCoordinator());
        var facade = new RemoteProfileFacade(profiles, commands, displays);
        f.Server = new RemoteServer(f.Authority, facade); f.Server.ConfigureTestTransport(Lan(), 48721);
        StringAssert.Contains((await f.Send("/api/v1/state", cookie: b.Cookie)).Body, "Custom");
        var identity = f.Authority.Preferences.ServerId;
        var hostname = f.Authority.Preferences.LocalHostname;
        var apply = f.Send($"/api/v1/profiles/{profiles.Profile.Id}/apply", "POST", a.Cookie, RemoteAuthority.Csrf(a.Cookie));
        Assert.IsTrue(commands.IsBusy);
        var watch = Stopwatch.StartNew();
        Assert.AreEqual(200, (await f.Send("/api/v1/me", cookie: b.Cookie)).Code);
        foreach (var path in new[] { "/api/v1/state", "/api/v1/profiles" })
        {
            var busy = await f.Send(path, cookie: b.Cookie);
            Assert.AreEqual(409, busy.Code); StringAssert.Contains(busy.Body, "busy");
            Assert.IsFalse(busy.Headers.ContainsKey("Set-Cookie"));
        }
        Assert.IsTrue(watch.ElapsedMilliseconds < 1000, "Reads must not wait for transaction completion.");
        Assert.IsFalse(apply.IsCompleted);
        if (outcome == ProfileApplyStatus.Applied) displays.Rate = profiles.Profile.Displays.Single().RefreshRate;
        completion.SetResult(new(outcome, [], outcome != ProfileApplyStatus.FailedBeforeMutation,
            RollbackAttempted: outcome is ProfileApplyStatus.RolledBack or ProfileApplyStatus.RollbackFailed,
            RollbackSucceeded: outcome == ProfileApplyStatus.RolledBack,
            FinalTopologyVerified: outcome is ProfileApplyStatus.Applied or ProfileApplyStatus.RolledBack));
        Assert.AreEqual(code, (await apply).Code);
        var stateA = await f.Send("/api/v1/state", cookie: a.Cookie);
        var stateB = await f.Send("/api/v1/state", cookie: b.Cookie);
        Assert.AreEqual(200, stateA.Code); Assert.AreEqual(stateA.Body, stateB.Body);
        using var state = JsonDocument.Parse(stateB.Body);
        Assert.AreEqual(outcome == ProfileApplyStatus.Applied ? profiles.Profile.Name : "Custom",
            state.RootElement.GetProperty("currentProfile").GetString());
        Assert.AreEqual(identity, state.RootElement.GetProperty("serverId").GetGuid());
        Assert.AreEqual(identity, f.Authority.Preferences.ServerId);
        Assert.AreEqual(hostname, f.Authority.Preferences.LocalHostname);
        Assert.AreEqual(2, f.Authority.Preferences.Devices.Count(d => !d.Revoked));
        Assert.IsTrue(f.Server.Running); Assert.IsFalse(stateB.Headers.ContainsKey("Set-Cookie"));
        Assert.AreEqual(200, (await f.Send("/api/v1/logout", "POST", a.Cookie, RemoteAuthority.Csrf(a.Cookie))).Code);
        Assert.AreEqual(401, (await f.Send("/api/v1/me", cookie: a.Cookie)).Code);
        Assert.AreEqual(200, (await f.Send("/api/v1/state", cookie: b.Cookie)).Code);
        a = await f.Pair(); await f.Authority.RevokeAsync(b.Device.Id);
        Assert.AreEqual(401, (await f.Send("/api/v1/state", cookie: b.Cookie)).Code);
        Assert.AreEqual(200, (await f.Send("/api/v1/state", cookie: a.Cookie)).Code);
    }

    [TestMethod]
    public async Task MultiClient_slow_discovery_is_bounded_coalesced_and_one_client_cannot_cancel_another()
    {
        var profiles = new Profiles(); var completion = new TaskCompletionSource<DisplaySnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var displays = new SlowRemoteDisplays(completion.Task);
        var facade = new RemoteProfileFacade(profiles, new(profiles), displays);
        var watch = Stopwatch.StartNew();
        await Assert.ThrowsExceptionAsync<RemoteStateBusyException>(() => facade.ReadAsync(CancellationToken.None));
        Assert.IsTrue(watch.ElapsedMilliseconds < 2000);
        using var cancellation = new CancellationTokenSource();
        var departing = facade.ReadAsync(cancellation.Token); cancellation.Cancel();
        await Assert.ThrowsExceptionAsync<TaskCanceledException>(() => departing);
        var waiting = facade.ReadAsync(CancellationToken.None);
        completion.SetResult(await new Displays(profiles.Profile.Displays.Single()).GetDisplaysAsync());
        Assert.AreEqual(profiles.Profile.Id, (await waiting).CurrentProfileId);
        Assert.AreEqual(1, displays.Reads);
        Assert.AreEqual(profiles.Profile.Id, (await facade.ReadAsync(CancellationToken.None)).CurrentProfileId);
        Assert.AreEqual(2, displays.Reads); // No stale-state cache after completion.
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task MultiClient_read_straddling_even_a_completed_mutation_is_not_published(bool desktopDisplayChange)
    {
        var profiles = new Profiles(); var completion = new TaskCompletionSource<DisplaySnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var displays = new SlowRemoteDisplays(completion.Task); var mutations = new DisplayMutationCoordinator();
        var commands = new ProfileCommandService(profiles, mutations: mutations);
        var facade = new RemoteProfileFacade(profiles, commands, displays);
        var read = facade.ReadAsync(CancellationToken.None);
        await displays.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        if (desktopDisplayChange) { using var lease = mutations.TryAcquire(); Assert.IsNotNull(lease); }
        else await commands.ApplyAsync(profiles.Profile.Id, profiles.Profile.Name, ProfileCommandSource.MainWindow);
        completion.SetResult(await new Displays(profiles.Profile.Displays.Single()).GetDisplaysAsync());
        await Assert.ThrowsExceptionAsync<RemoteStateBusyException>(() => read);
        Assert.AreEqual(profiles.Profile.Id, (await facade.ReadAsync(CancellationToken.None)).CurrentProfileId);
    }

    private sealed class SlowRemoteDisplays(Task<DisplaySnapshot> result) : IDisplayProvider
    {
        public int Reads;
        public TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<DisplaySnapshot> GetDisplaysAsync(CancellationToken cancellationToken = default)
        { Interlocked.Increment(ref Reads); Started.TrySetResult(); return result; }
    }

    [TestMethod]
    public async Task MultiClient_completed_slow_read_is_delivered_on_retry_not_restarted_forever()
    {
        var profiles = new Profiles(); var completion = new TaskCompletionSource<DisplaySnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var displays = new SlowRemoteDisplays(completion.Task);
        var facade = new RemoteProfileFacade(profiles, new(profiles), displays);
        await Assert.ThrowsExceptionAsync<RemoteStateBusyException>(() => facade.ReadAsync(CancellationToken.None));
        completion.SetResult(await new Displays(profiles.Profile.Displays.Single()).GetDisplaysAsync());
        await Task.Delay(50); // Completion happened between polls, not while a caller was waiting.
        Assert.AreEqual(profiles.Profile.Id, (await facade.ReadAsync(CancellationToken.None)).CurrentProfileId);
        Assert.AreEqual(1, displays.Reads);
    }

    [TestMethod]
    public async Task MultiClient_profile_change_and_network_poll_do_not_restart_listener_or_mdns()
    {
        var authority = new RemoteAuthority(new Store()); var listener = new Listener(); var discovery = new Discovery();
        await using var controller = new RemoteControlController(authority, listener, new Networks { Items = [Lan()] }, discovery: discovery);
        await controller.InitializeAsync(); await controller.ConfigureAsync(true, null, 48721);
        var starts = listener.Starts; var stops = listener.Stops; var announcements = discovery.Attempts.Count;
        var id = authority.Preferences.ServerId; var hostname = controller.Hostname;
        var profiles = new Profiles(); var commands = new ProfileCommandService(profiles);
        var facade = new RemoteProfileFacade(profiles, commands, new Displays(profiles.Profile.Displays.Single()));
        Assert.IsTrue((await facade.ApplyAsync(profiles.Profile.Id, CancellationToken.None)).Succeeded);
        await controller.ReconcileAsync();
        Assert.AreEqual(starts, listener.Starts); Assert.AreEqual(stops, listener.Stops);
        Assert.AreEqual(announcements, discovery.Attempts.Count); Assert.IsTrue(listener.Running);
        Assert.AreEqual(hostname, controller.Hostname); Assert.AreEqual(id, authority.Preferences.ServerId);
    }

    [TestMethod]
    public async Task MultiClient_actual_kestrel_keeps_two_clients_authenticated_during_apply()
    {
        var network = (await new WindowsRemoteNetworkCatalog(new CaptureLog<WindowsRemoteNetworkCatalog>()).GetAsync()).FirstOrDefault();
        Assert.IsNotNull(network, "An eligible Private physical LAN is required; never substitute a Public or wildcard bind.");
        var reservation = new TcpListener(network.Address, 0); reservation.Start();
        var port = ((IPEndPoint)reservation.LocalEndpoint).Port; reservation.Stop();
        var f = await Fixture.Create(); var a = await f.Pair(); var b = await f.Pair();
        var profiles = new Profiles(); var displays = new Displays(profiles.Profile.Displays.Single()) { Rate = new(120, 1) };
        var completion = new TaskCompletionSource<ProfileApplyResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        profiles.Pending = completion.Task;
        var commands = new ProfileCommandService(profiles);
        await using var server = new RemoteServer(f.Authority, new RemoteProfileFacade(profiles, commands, displays), f.ServerLog);
        await server.StartAsync(network, port);
        using var clientA = new HttpClient(new SocketsHttpHandler { UseProxy = false });
        using var clientB = new HttpClient(new SocketsHttpHandler { UseProxy = false });
        clientA.DefaultRequestHeaders.Add("Cookie", RemoteServer.CookieName + "=" + a.Cookie);
        clientB.DefaultRequestHeaders.Add("Cookie", RemoteServer.CookieName + "=" + b.Cookie);
        var address = server.Address!;
        Assert.AreEqual(HttpStatusCode.OK, (await clientB.GetAsync(address + "/api/v1/state")).StatusCode);
        using var request = new HttpRequestMessage(HttpMethod.Post, address + $"/api/v1/profiles/{profiles.Profile.Id}/apply");
        request.Headers.Add("Origin", address); request.Headers.Add("X-DisplayCore-CSRF", RemoteAuthority.Csrf(a.Cookie));
        var apply = clientA.SendAsync(request);
        try
        {
        var deadline = Stopwatch.StartNew();
        while (!commands.IsBusy && deadline.Elapsed < TimeSpan.FromSeconds(3)) await Task.Delay(10);
        Assert.IsTrue(commands.IsBusy);
        var readWatch = Stopwatch.StartNew();
        Assert.AreEqual(HttpStatusCode.OK, (await clientB.GetAsync(address + "/api/v1/me")).StatusCode);
        Assert.AreEqual(HttpStatusCode.Conflict, (await clientB.GetAsync(address + "/api/v1/state")).StatusCode);
        readWatch.Stop();
        Assert.IsTrue(readWatch.Elapsed < TimeSpan.FromSeconds(1)); Assert.IsFalse(apply.IsCompleted);
        displays.Rate = profiles.Profile.Displays.Single().RefreshRate;
        completion.SetResult(new(ProfileApplyStatus.Applied, [], true, FinalTopologyVerified: true));
        Assert.AreEqual(HttpStatusCode.OK, (await apply).StatusCode);
        var stateA = await clientA.GetStringAsync(address + "/api/v1/state");
        var stateB = await clientB.GetStringAsync(address + "/api/v1/state");
        Assert.AreEqual(stateA, stateB); StringAssert.Contains(stateB, profiles.Profile.Name);
        Assert.IsTrue(server.Running); Assert.AreEqual(address, server.Address);
        Assert.AreEqual(1, f.ServerLog.Messages.Count(m => m.Contains("REMOTE server_started")));
        Assert.IsFalse(f.ServerLog.Messages.Any(m => m.Contains("REMOTE server_stopped")));
        TestContext.WriteLine($"Two actual HTTP clients: concurrent me + busy state reads completed in {readWatch.ElapsedMilliseconds} ms (synthetic transaction; no Windows profile mutation).");
        }
        finally { completion.TrySetResult(new(ProfileApplyStatus.FailedBeforeMutation, [])); }
    }
}
