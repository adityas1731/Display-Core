using System.Reflection;
using DisplayCore.Remote;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;

namespace DisplayCore.Platform.Windows.Tests;

public sealed partial class RemoteControlTests
{
    [TestMethod]
    public async Task Connection_stopping_web_host_is_not_reported_as_running_or_admitted()
    {
        var f = await Fixture.Create(); var paired = await f.Pair();
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [] });
        builder.WebHost.UseKestrel();
        await using var app = builder.Build(); // Never started: no network port is opened.
        var field = typeof(RemoteServer).GetField("_hostStopping", BindingFlags.Instance | BindingFlags.NonPublic)!;
        field.SetValue(f.Server, app.Lifetime.ApplicationStopping);
        try
        {
            Assert.IsTrue(f.Server.Running);
            app.Lifetime.StopApplication();
            Assert.IsFalse(f.Server.Running, "A stopped web host must trigger automatic recovery, not wait for Retry.");
            Assert.IsNull(f.Server.Address);
            Assert.AreEqual(503, (await f.Send("/api/v1/state", cookie: paired.Cookie)).Code);
            Assert.IsNotNull(await f.Authority.AuthenticateAsync(paired.Cookie));
            Assert.AreEqual(0, f.Facade.Reads + f.Facade.Applies);
        }
        finally { field.SetValue(f.Server, default(CancellationToken)); }
    }

    [TestMethod]
    public async Task Connection_reconcile_recovers_stopped_listener_without_retry_or_repairing()
    {
        var f = await Fixture.Create(); var paired = await f.Pair();
        var identity = f.Authority.Preferences.ServerId;
        var listener = new Listener(); var networks = new Networks { Items = [Lan()] };
        var discovery = new Discovery();
        await using var controller = new RemoteControlController(f.Authority, listener, networks, discovery: discovery);
        await controller.InitializeAsync();
        var hostname = controller.Hostname; var starts = listener.Starts;
        listener.DenyNewRequests(); // Simulate the host reporting that it stopped.
        await controller.ReconcileAsync();
        Assert.IsTrue(listener.Running); Assert.AreEqual(starts + 1, listener.Starts);
        Assert.AreEqual(identity, f.Authority.Preferences.ServerId);
        Assert.AreEqual(hostname, controller.Hostname); Assert.IsTrue(controller.HostnameAdvertised);
        Assert.IsNotNull(await f.Authority.AuthenticateAsync(paired.Cookie));
        Assert.AreEqual(0, f.Facade.Reads + f.Facade.Applies);
    }

    [TestMethod]
    public async Task Connection_startup_network_readiness_recovers_on_same_adapter_without_retry()
    {
        var f = await Fixture.Create(); var listener = new Listener(); var networks = new Networks();
        await using var controller = new RemoteControlController(f.Authority, listener, networks, discovery: new Discovery());
        await controller.InitializeAsync();
        Assert.IsFalse(listener.Running);
        networks.Items = [Lan()];
        await controller.ReconcileAsync();
        Assert.IsTrue(listener.Running); Assert.AreEqual("wifi", listener.Last!.Id);
        Assert.IsTrue(controller.HostnameAdvertised);
        await controller.ConfigureAsync(false, Lan().SelectionKey, 48721);
        await controller.ReconcileAsync();
        Assert.IsFalse(listener.Running, "Recovery must never undo the user's Off setting.");
    }
}
