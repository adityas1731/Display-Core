using System.Net;
using System.Net.Sockets;
using DisplayCore.Platform.Windows.Remote;

namespace DisplayCore.Platform.Windows.Tests;

public sealed partial class RemoteControlTests
{
    [DataTestMethod]
    [DataRow(false, false)] [DataRow(true, false)]
    [DataRow(false, true)] [DataRow(true, true)]
    public async Task Discovery_windows_datagram_error_does_not_stop_subsequent_valid_queries(bool ipv6, bool icmp)
    {
        var address = ipv6 ? IPAddress.IPv6Loopback : IPAddress.Loopback;
        using var receiver = new Socket(address.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        using var sender = new Socket(address.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        receiver.SetSocketOption(ipv6 ? SocketOptionLevel.IPv6 : SocketOptionLevel.IP, SocketOptionName.PacketInformation, true);
        receiver.Bind(new IPEndPoint(address, 0)); sender.Bind(new IPEndPoint(address, 0));
        var endpoint = receiver.LocalEndPoint;
        var buffer = new byte[4097];
        if (icmp)
        {
            using var closed = new Socket(address.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
            closed.Bind(new IPEndPoint(address, 0)); var unavailable = closed.LocalEndPoint!; closed.Dispose();
            await receiver.SendToAsync(new byte[] { 1 }, SocketFlags.None, unavailable);
        }
        else await sender.SendToAsync(new byte[5000], SocketFlags.None, endpoint!);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        Assert.IsNull(await RemoteMdnsIo.ReadAsync(receiver, buffer, new IPEndPoint(address, 0), timeout.Token));
        var query = RemoteMdnsPacket.Probe("displaycore-12345678.local", Lan().Address);
        await sender.SendToAsync(query, SocketFlags.None, endpoint!);
        var next = await RemoteMdnsIo.ReadAsync(receiver, buffer, new IPEndPoint(address, 0), timeout.Token);
        Assert.IsNotNull(next); Assert.AreEqual(query.Length, next.Value.ReceivedBytes);
        Assert.IsTrue(RemoteMdnsPacket.TryRead(buffer[..next.Value.ReceivedBytes], out var parsed));
        Assert.AreEqual("displaycore-12345678.local.", parsed!.Questions.Single().Name);
        Assert.AreEqual(endpoint, receiver.LocalEndPoint);
    }

    [TestMethod]
    public void Discovery_only_per_datagram_errors_are_recoverable_not_nic_or_socket_loss()
    {
        foreach (var error in Enum.GetValues<SocketError>())
            Assert.AreEqual(error is SocketError.MessageSize or SocketError.ConnectionReset or SocketError.ConnectionRefused,
                RemoteMdnsIo.IsDatagramError(error), error.ToString());
    }

    [TestMethod]
    public async Task Discovery_receive_cancellation_still_stops_without_swallowing_lifetime_token()
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        using var stop = new CancellationTokenSource(); stop.Cancel();
        try { await RemoteMdnsIo.ReadAsync(socket, new byte[4097], new IPEndPoint(IPAddress.Any, 0), stop.Token); Assert.Fail("Cancellation was swallowed."); }
        catch (OperationCanceledException) { }
    }

    [TestMethod]
    public async Task Discovery_disposed_socket_is_not_mistaken_for_an_ignorable_peer_error()
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        socket.Bind(new IPEndPoint(IPAddress.Loopback, 0)); socket.Dispose();
        await Assert.ThrowsExceptionAsync<ObjectDisposedException>(async () =>
            await RemoteMdnsIo.ReadAsync(socket, new byte[4097], new IPEndPoint(IPAddress.Any, 0), default));
    }

    [DataTestMethod]
    [DataRow(false, false)] [DataRow(true, false)]
    [DataRow(false, true)] [DataRow(true, true)]
    public async Task Discovery_send_recovers_from_peer_or_size_error_without_stopping_other_destinations(bool ipv6, bool icmp)
    {
        var address = ipv6 ? IPAddress.IPv6Loopback : IPAddress.Loopback;
        using var sender = new Socket(address.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        using var receiver = new Socket(address.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        sender.Bind(new IPEndPoint(address, 0)); receiver.Bind(new IPEndPoint(address, 0));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        if (icmp)
        {
            using var closed = new Socket(address.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
            closed.Bind(new IPEndPoint(address, 0)); var unavailable = closed.LocalEndPoint!; closed.Dispose();
            await sender.SendToAsync(new byte[] { 1 }, SocketFlags.None, unavailable);
            await Task.Delay(30, timeout.Token);
        }
        else Assert.IsFalse(await RemoteMdnsIo.SendAsync(sender, new byte[65536], receiver.LocalEndPoint!, timeout.Token));
        Assert.IsTrue(await RemoteMdnsIo.SendAsync(sender, new byte[] { 7, 8, 9 }, receiver.LocalEndPoint!, timeout.Token));
        var buffer = new byte[16];
        var read = await receiver.ReceiveFromAsync(buffer, SocketFlags.None, new IPEndPoint(address, 0), timeout.Token);
        Assert.AreEqual(3, read.ReceivedBytes); CollectionAssert.AreEqual(new byte[] { 7, 8, 9 }, buffer[..3]);
    }

    [TestMethod]
    public async Task Discovery_send_cancellation_is_not_retried_or_reported_as_success()
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        using var stop = new CancellationTokenSource(); stop.Cancel();
        try { await RemoteMdnsIo.SendAsync(socket, new byte[] { 1 }, socket.LocalEndPoint!, stop.Token); Assert.Fail("Cancellation was swallowed."); }
        catch (OperationCanceledException) { }
    }
}
