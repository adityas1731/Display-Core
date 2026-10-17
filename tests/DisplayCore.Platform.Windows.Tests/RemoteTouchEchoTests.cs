using System.Net;
using System.Net.WebSockets;
using System.Text.Json;
using DisplayCore.Remote;
using DisplayCore.Platform.Windows.Remote;

namespace DisplayCore.Platform.Windows.Tests;

public sealed partial class RemoteControlTests
{
    [DataTestMethod]
    [DataRow(0d)][DataRow(.01)][DataRow(.5)][DataRow(.9)][DataRow(.929)]
    public async Task Echo_partial_slide_never_approves_and_release_resets(double progress)
    {
        var f=await Fixture.Create();var p=await f.Authority.StartPairingAsync();
        var r=(await f.Authority.PairAsync(null,p.Code,"Phone","Safari"))!;
        var lease=(await f.Authority.AttachTouchEchoAsync(r.Receipt))!.Value;
        Assert.IsTrue(await f.Authority.SendTouchEchoAsync(lease,new("start",1)));
        Assert.IsTrue(await f.Authority.SendTouchEchoAsync(lease,new("move",2,progress)));
        Assert.IsFalse(await f.Authority.SendTouchEchoAsync(lease,new("approve",3,progress)));
        Assert.IsTrue(await f.Authority.SendTouchEchoAsync(lease,new("end",3,progress)));
        var state=f.Authority.TouchEcho(lease)!;
        Assert.IsFalse(state.Active);Assert.IsFalse(state.MobileApproved);Assert.AreEqual(0,state.Progress);
        Assert.IsFalse(await f.Authority.ApprovePairingAsync(f.Authority.PendingApproval!.Id));
        Assert.IsNull(await f.Authority.ClaimPairingAsync(r.Receipt));Assert.AreEqual(0,f.Authority.Preferences.Devices.Count);
    }

    [DataTestMethod]
    [DataRow(.93)][DataRow(.95)][DataRow(1d)]
    public async Task Echo_completed_slide_is_mobile_consent_but_still_requires_desktop(double progress)
    {
        var f=await Fixture.Create();var p=await f.Authority.StartPairingAsync();
        var r=(await f.Authority.PairAsync(null,p.Code,"Phone","Safari"))!;
        var id=f.Authority.PendingApproval!.Id;
        Assert.IsFalse(await f.Authority.ApprovePairingAsync(id)); // Desktop cannot approve first.
        var lease=(await f.Authority.AttachTouchEchoAsync(r.Receipt))!.Value;
        Assert.IsNull(await f.Authority.AttachTouchEchoAsync(r.Receipt));
        Assert.IsFalse(await f.Authority.SendTouchEchoAsync(lease,new("approve",1,progress)));
        Assert.IsTrue(await f.Authority.SendTouchEchoAsync(lease,new("start",1)));
        Assert.IsFalse(await f.Authority.SendTouchEchoAsync(lease,new("approve",2,progress))); // No movement update.
        Assert.IsTrue(await f.Authority.SendTouchEchoAsync(lease,new("move",2,progress)));
        Assert.IsTrue(await f.Authority.SendTouchEchoAsync(lease,new("approve",3,progress)));
        Assert.IsFalse(f.Authority.TouchEcho(lease)!.Active);Assert.AreEqual(1,f.Authority.TouchEcho(lease)!.Progress);
        Assert.IsNull(await f.Authority.ClaimPairingAsync(r.Receipt)); // Mobile alone is not trust.
        Assert.IsTrue(await f.Authority.SendTouchEchoAsync(lease,new("approve",3,progress)));
        Assert.IsTrue(await f.Authority.SendTouchEchoAsync(lease,new("approve",4,progress)));
        Assert.IsTrue(await f.Authority.ApprovePairingAsync(id));
        Assert.IsNotNull(await f.Authority.ClaimPairingAsync(r.Receipt));
        Assert.IsNull(await f.Authority.ClaimPairingAsync(r.Receipt));
        Assert.IsFalse(await f.Authority.SendTouchEchoAsync(lease,new("approve",5,progress)));
        Assert.AreEqual(1,f.Authority.Preferences.Devices.Count);
    }

    [TestMethod]
    public async Task Echo_validates_progress_sequences_and_cancelled_attempts()
    {
        var f=await Fixture.Create();var p=await f.Authority.StartPairingAsync();
        var r=(await f.Authority.PairAsync(null,p.Code,"Phone","Safari"))!;
        var lease=(await f.Authority.AttachTouchEchoAsync(r.Receipt))!.Value;
        foreach(var input in new[]{new TouchEchoInput("move",1),new("start",0),new("start",10001),
            new("start",1,double.NaN),new("start",1,double.PositiveInfinity),new("start",1,-.1),new("start",1,1.1),new("start",1,.5)})
            Assert.IsFalse(await f.Authority.SendTouchEchoAsync(lease,input));
        Assert.IsTrue(await f.Authority.SendTouchEchoAsync(lease,new("start",1)));
        Assert.IsTrue(await f.Authority.SendTouchEchoAsync(lease,new("move",2,.95)));
        Assert.IsTrue(await f.Authority.SendTouchEchoAsync(lease,new("cancel",1))); // Stale event ignored.
        Assert.IsTrue(f.Authority.TouchEcho(lease)!.Active);Assert.AreEqual(2,f.Authority.TouchEcho(lease)!.Sequence);
        Assert.IsTrue(await f.Authority.SendTouchEchoAsync(lease,new("cancel",3)));
        Assert.IsFalse(f.Authority.TouchEcho(lease)!.Active);Assert.AreEqual(0,f.Authority.TouchEcho(lease)!.Progress);
        Assert.IsFalse(await f.Authority.SendTouchEchoAsync(lease,new("approve",4,.95)));
        Assert.IsTrue(await f.Authority.SendTouchEchoAsync(lease,new("start",4)));
        Assert.IsTrue(await f.Authority.SendTouchEchoAsync(lease,new("move",5,.5)));
        Assert.IsTrue(await f.Authority.SendTouchEchoAsync(lease,new("move",2,1))); // Delayed completion cannot advance.
        Assert.IsFalse(await f.Authority.SendTouchEchoAsync(lease,new("approve",6,1)));
    }

    [DataTestMethod]
    [DataRow("reject")][DataRow("disconnect")][DataRow("expire")][DataRow("desktop-cancel")][DataRow("stop")][DataRow("restart")]
    public async Task Echo_failure_after_mobile_approval_invalidates_consent(string failure)
    {
        var f=await Fixture.Create();var p=await f.Authority.StartPairingAsync();
        var r=(await f.Authority.PairAsync(null,p.Code,"Phone","Safari"))!;
        var lease=(await f.Authority.PrepareEchoAsync(r.Receipt))!.Value;var id=f.Authority.PendingApproval!.Id;
        Assert.IsTrue(f.Authority.TouchEcho(lease)!.MobileApproved);
        switch(failure)
        {
            case "reject":Assert.IsTrue(await f.Authority.SendTouchEchoAsync(lease,new("reject",4)));break;
            case "disconnect":await f.Authority.CancelTouchEchoAsync(lease);break;
            case "expire":f.Time.Advance(TimeSpan.FromSeconds(60));await f.Authority.ExpirePairingAsync();break;
            case "desktop-cancel":await f.Authority.CancelPairingAsync();break;
            case "stop":await f.Server.StopAsync();break;
            case "restart":await f.Authority.LoadAsync();break;
        }
        Assert.IsNull(f.Authority.PendingApproval);Assert.IsNull(f.Authority.TouchEcho(lease));
        Assert.IsFalse(await f.Authority.ApprovePairingAsync(id));
        Assert.IsFalse(await f.Authority.SendTouchEchoAsync(lease,new("approve",5,1)));
        Assert.IsNull(await f.Authority.ClaimPairingAsync(r.Receipt));Assert.AreEqual(0,f.Authority.Preferences.Devices.Count);
    }

    [TestMethod]
    public async Task Echo_previous_session_cannot_approve_or_cancel_replacement()
    {
        var f=await Fixture.Create();var p=await f.Authority.StartPairingAsync();
        var r=(await f.Authority.PairAsync(null,p.Code,"Old","Safari"))!;
        var oldLease=(await f.Authority.PrepareEchoAsync(r.Receipt))!.Value;var oldId=f.Authority.PendingApproval!.Id;
        p=await f.Authority.StartPairingAsync();var next=(await f.Authority.PairAsync(null,p.Code,"New","Safari"))!;
        var lease=(await f.Authority.AttachTouchEchoAsync(next.Receipt))!.Value;
        await f.Authority.CancelTouchEchoAsync(oldLease);
        Assert.IsNotNull(f.Authority.TouchEcho(lease));Assert.IsFalse(f.Authority.TouchEcho(lease)!.MobileApproved);
        Assert.IsFalse(await f.Authority.SendTouchEchoAsync(oldLease,new("approve",4,1)));
        Assert.IsFalse(await f.Authority.ApprovePairingAsync(oldId));Assert.IsNull(await f.Authority.ClaimPairingAsync(r.Receipt));
    }

    [TestMethod]
    public async Task Echo_real_socket_requires_mobile_then_desktop_and_single_claim()
    {
        var network=(await new WindowsRemoteNetworkCatalog(new CaptureLog<WindowsRemoteNetworkCatalog>()).GetAsync()).FirstOrDefault();
        if(network is null){Assert.Inconclusive("No eligible private physical LAN.");return;}
        var f=await Fixture.Create();var reservation=new System.Net.Sockets.TcpListener(network.Address,0);reservation.Start();
        var port=((IPEndPoint)reservation.LocalEndpoint).Port;reservation.Stop();
        await using var server=new RemoteServer(f.Authority,f.Facade,time:f.Time);await server.StartAsync(network,port);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var p=await f.Authority.StartPairingAsync();var r=(await f.Authority.PairAsync(null,p.Code,"Synthetic","Browser"))!;
        using var socket=new ClientWebSocket();socket.Options.Proxy=null;socket.Options.SetRequestHeader("Origin",server.Address);
        await socket.ConnectAsync(new Uri(server.Address!.Replace("http://","ws://")+"/api/v1/pair/echo"),timeout.Token);
        await WireSend(socket,new{receipt=r.Receipt},timeout.Token);await WireState(socket,timeout.Token);
        await WireSend(socket,new{type="start",sequence=1,progress=0},timeout.Token);await WireState(socket,timeout.Token);
        await WireSend(socket,new{type="move",sequence=2,progress=.95},timeout.Token);var state=await WireState(socket,timeout.Token);
        Assert.IsFalse(state.GetProperty("mobileApproved").GetBoolean());
        Assert.IsFalse(await f.Authority.ApprovePairingAsync(f.Authority.PendingApproval!.Id));
        await WireSend(socket,new{type="approve",sequence=3,progress=.95},timeout.Token);state=await WireState(socket,timeout.Token);
        Assert.IsTrue(state.GetProperty("mobileApproved").GetBoolean());Assert.IsFalse(state.GetProperty("desktopApproved").GetBoolean());
        Assert.IsNull(await f.Authority.ClaimPairingAsync(r.Receipt));
        await WireSend(socket,new{type="approve",sequence=3,progress=.95},timeout.Token);
        Assert.IsTrue(await f.Authority.ApprovePairingAsync(f.Authority.PendingApproval!.Id));await WireState(socket,timeout.Token);
        Assert.IsNotNull(await f.Authority.ClaimPairingAsync(r.Receipt));
        await socket.CloseAsync(WebSocketCloseStatus.NormalClosure,"Done",timeout.Token);
        Assert.AreEqual(1,f.Authority.Preferences.Devices.Count);
    }

    [DataTestMethod]
    [DataRow("invalid-receipt")][DataRow("extra-field")][DataRow("rate-limit")][DataRow("disconnect")][DataRow("concurrent")][DataRow("oversize")][DataRow("wrong-origin")]
    public async Task Echo_wire_admission_and_failure_limits_are_enforced(string scenario)
    {
        var network=(await new WindowsRemoteNetworkCatalog(new CaptureLog<WindowsRemoteNetworkCatalog>()).GetAsync()).FirstOrDefault();
        if(network is null){Assert.Inconclusive("No eligible private physical LAN.");return;}
        var f=await Fixture.Create();var reservation=new System.Net.Sockets.TcpListener(network.Address,0);reservation.Start();
        var port=((IPEndPoint)reservation.LocalEndpoint).Port;reservation.Stop();
        await using var server=new RemoteServer(f.Authority,f.Facade,time:f.Time);await server.StartAsync(network,port);
        var uri=new Uri(server.Address!.Replace("http://","ws://")+"/api/v1/pair/echo");
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var p=await f.Authority.StartPairingAsync();var r=(await f.Authority.PairAsync(null,p.Code,"Synthetic","Browser"))!;
        using var socket=new ClientWebSocket();socket.Options.Proxy=null;
        socket.Options.SetRequestHeader("Origin",scenario=="wrong-origin"?"http://other.invalid":server.Address);
        if(scenario=="wrong-origin")
        {
            await Assert.ThrowsExceptionAsync<WebSocketException>(()=>socket.ConnectAsync(uri,timeout.Token));
            Assert.IsNotNull(f.Authority.PendingApproval);return;
        }
        await socket.ConnectAsync(uri,timeout.Token);
        if(scenario=="invalid-receipt")
        {
            await WireSend(socket,new{receipt=new string('x',43)},timeout.Token);
            try{await socket.ReceiveAsync(new byte[1024].AsMemory(),timeout.Token);}catch(WebSocketException){ }
            Assert.IsNotNull(f.Authority.PendingApproval);Assert.IsFalse(f.Authority.PendingApproval!.Echo.MobileApproved);
        }
        else
        {
            await WireSend(socket,new{receipt=r.Receipt},timeout.Token);await WireState(socket,timeout.Token);
            if(scenario=="concurrent")
            {
                using var second=new ClientWebSocket();second.Options.Proxy=null;second.Options.SetRequestHeader("Origin",server.Address);
                await second.ConnectAsync(uri,timeout.Token);
                await WireSend(second,new{receipt=r.Receipt},timeout.Token);
                try{await second.ReceiveAsync(new byte[1024].AsMemory(),timeout.Token);}catch(WebSocketException){ }
                Assert.IsNotNull(f.Authority.PendingApproval);await socket.CloseAsync(WebSocketCloseStatus.NormalClosure,"Done",timeout.Token);
            }
            else if(scenario=="disconnect")await socket.CloseAsync(WebSocketCloseStatus.NormalClosure,"Done",timeout.Token);
            else if(scenario=="oversize")await socket.SendAsync(new byte[1025],WebSocketMessageType.Text,true,timeout.Token);
            else if(scenario=="extra-field")await WireSend(socket,new{type="start",sequence=1,progress=0,desktopApproved=true},timeout.Token);
            else
            {
                await WireSend(socket,new{type="start",sequence=1,progress=0},timeout.Token);await WireState(socket,timeout.Token);
                for(var i=0;i<50;i++)await WireSend(socket,new{type="start",sequence=1,progress=0},timeout.Token);
            }
            for(var i=0;i<50&&f.Authority.PendingApproval is not null;i++)await Task.Delay(20);
            Assert.IsNull(f.Authority.PendingApproval);
        }
        Assert.AreEqual(0,f.Authority.Preferences.Devices.Count);
        using var http=new HttpClient(new SocketsHttpHandler{UseProxy=false});
        var response=await http.GetAsync(server.Address+"/");
        StringAssert.Contains(response.Headers.GetValues("Content-Security-Policy").Single(),"connect-src 'self' "+server.Address!.Replace("http://","ws://")+";");
    }
    private static Task WireSend(ClientWebSocket socket,object message,CancellationToken ct)=>
        socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(message).AsMemory(),WebSocketMessageType.Text,true,ct).AsTask();
    private static async Task<JsonElement> WireState(ClientWebSocket socket,CancellationToken ct)
    {
        var buffer=new byte[2048];var result=await socket.ReceiveAsync(buffer.AsMemory(),ct);
        Assert.AreEqual(WebSocketMessageType.Text,result.MessageType);Assert.IsTrue(result.EndOfMessage);
        using var json=JsonDocument.Parse(buffer.AsMemory(0,result.Count));return json.RootElement.GetProperty("state").Clone();
    }
}
