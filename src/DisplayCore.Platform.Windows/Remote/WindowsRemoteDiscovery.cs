using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using DisplayCore.Remote;

namespace DisplayCore.Platform.Windows.Remote;

/// <summary>A-only mDNS publisher. HTTP remains independently bound to the validated numeric IPv4.</summary>
public sealed class WindowsRemoteDiscovery : IRemoteDiscovery, IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Publication? _publication;
    private BonjourRemoteRegistration? _bonjour;
    private readonly RemoteDiscoveryNetworkEpoch _networkEpoch = new();
    private WindowsDiscoveryNetworkWatch? _networkWatch;
    private RemoteLanInterface? _publishedNetwork;
    private string? _publishedHostname;
    private readonly bool _watchNetwork;
    private readonly Func<string, int, byte[], CancellationToken, Task<BonjourRemoteRegistration?>> _registerBonjour;
    public WindowsRemoteDiscovery() : this((name, index, address, ct) =>
        BonjourRemoteRegistration.StartAsync(name, index, address, ct), watchNetwork: true) { }
    internal WindowsRemoteDiscovery(Func<string, int, byte[], CancellationToken, Task<BonjourRemoteRegistration?>> registerBonjour,
        bool watchNetwork = false)
    { _registerBonjour = registerBonjour; _watchNetwork = watchNetwork; }
    public RemoteDiscoveryOutcome? Failure => _bonjour?.Failure ?? _publication?.Failure;
    public long NetworkGeneration => _networkEpoch.Generation;

    public async Task<RemoteDiscoveryHealth> CheckHealthAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            return _publishedNetwork is { } network && _publishedHostname is { } hostname && Failure is null
                ? await RemoteDiscoveryHealthProbe.CheckAsync(network.Address, hostname, cancellationToken, _bonjour is not null)
                : RemoteDiscoveryHealth.Unknown;
        }
        finally { _gate.Release(); }
    }
    public async ValueTask DisposeAsync() => await WithdrawAsync();

    public async Task<RemoteDiscoveryResult> AnnounceAsync(RemoteLanInterface network, string hostname, int port,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await RemoveAsync();
            if (!network.IsEligible || port is < 1024 or > 65535 || !ValidHostname(hostname))
                return new(RemoteDiscoveryOutcome.Unavailable, "InvalidAdvertisement");
            var adapter = NetworkInterface.GetAllNetworkInterfaces().SingleOrDefault(n => n.Id == network.Id);
            if (adapter is null || adapter.OperationalStatus != OperationalStatus.Up || !adapter.SupportsMulticast
                || RemoteNetwork.IsTunnelOrVirtual(adapter.Name + " " + adapter.Description)
                || !adapter.GetIPProperties().UnicastAddresses.Any(a => a.Address.Equals(network.Address)))
                return new(RemoteDiscoveryOutcome.Unavailable, "SelectedInterfaceMissing");
            var index = adapter.GetIPProperties().GetIPv4Properties().Index;
            if (index <= 0) return new(RemoteDiscoveryOutcome.Unavailable, "InvalidInterfaceIndex");
            try
            {
                var properties = adapter.GetIPProperties();
                var linkLocal = properties.UnicastAddresses.Select(a => a.Address).FirstOrDefault(a => a.IsIPv6LinkLocal);
                var index6 = linkLocal is null ? 0 : properties.GetIPv6Properties().Index;
                if (_watchNetwork)
                {
                    _networkWatch?.Dispose(); _networkWatch = null;
                    _networkWatch = new(index, index6, _networkEpoch.Signal);
                }
                _bonjour = await _registerBonjour(hostname, index, network.Address.GetAddressBytes(), cancellationToken);
                if (_bonjour?.Failure is { } nativeFailure)
                { await RemoveAsync(); return new(nativeFailure, "BonjourRegistrationFailed"); }
                if (_bonjour is not null)
                {
                    // The daemon owns discovery for this publication. Starting our own
                    // UDP responders too makes shared-port unicast delivery ambiguous.
                    // A registration failure must be retried by the controller, never
                    // hidden by starting a competing responder.
                    // The successful registration callback confirms daemon admission.
                    // GetHostAddresses may still return the previous address during
                    // DHCP recovery. Withdrawing here removes the very announcement
                    // needed to flush that cache and defers recovery to the retry timer.
                    // Later daemon failures remain observable through Failure.
                    _publishedNetwork = network; _publishedHostname = hostname;
                    return new(RemoteDiscoveryOutcome.Announced);
                }
                _publication = new Publication(network, hostname, index, linkLocal, index6);
                var result = await _publication.StartAsync(cancellationToken);
                if (result.Outcome != RemoteDiscoveryOutcome.Announced) await RemoveAsync();
                else { _publishedNetwork = network; _publishedHostname = hostname; }
                return result;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                await RemoveAsync();
                return new(RemoteDiscoveryOutcome.Unavailable, exception.GetType().Name);
            }
            catch { await RemoveAsync(); throw; }
        }
        finally { _gate.Release(); }
    }

    public async Task WithdrawAsync(CancellationToken cancellationToken = default)
    {
        // Cleanup must complete even when the controller's lifetime token has been cancelled.
        await _gate.WaitAsync();
        try
        {
            _networkWatch?.Dispose(); _networkWatch = null;
            await RemoveAsync();
        }
        finally { _gate.Release(); }
    }
    private async Task RemoveAsync()
    {
        _publishedNetwork = null; _publishedHostname = null;
        var bonjour = _bonjour; _bonjour = null;
        var publication = _publication; _publication = null;
        try { if (bonjour is not null) await bonjour.DisposeAsync(); }
        finally { if (publication is not null) await publication.StopAsync(); }
    }
    internal static bool ValidHostname(string hostname) => hostname.Length <= 63
        && Regex.IsMatch(hostname, @"\Adisplaycore-[0-9a-f]{8}(?:-(?:[2-9]|[1-9][0-9]))?\.local\z", RegexOptions.NonBacktracking);
    internal static bool SelectedPeer(RemoteLanInterface network, int selectedIndex, int incomingIndex, IPAddress peer) =>
        selectedIndex > 0 && incomingIndex == selectedIndex && network.IsEligible
        && (peer.AddressFamily == AddressFamily.InterNetwork
            ? RemoteNetwork.IsPrivate(peer) && network.Contains(peer)
            : peer.IsIPv6LinkLocal && (peer.ScopeId == 0 || peer.ScopeId == selectedIndex));

    internal static void ConfigureReplyHopLimits(Socket socket)
    {
        // RFC 6762 §11 includes unicast responses. MulticastTimeToLive alone leaves
        // direct QU/legacy replies at the OS default (128 on this Windows host).
        socket.Ttl = 255;
        socket.SetSocketOption(socket.AddressFamily == AddressFamily.InterNetworkV6 ? SocketOptionLevel.IPv6 : SocketOptionLevel.IP,
            SocketOptionName.MulticastTimeToLive, 255);
    }

    private sealed class Publication
    {
        private readonly RemoteLanInterface _network;
        private readonly string _hostname;
        private readonly List<Transport> _transports = [];
        private readonly RemoteMdnsReplies _replies = new();
        private readonly RemoteMdnsDeferredQueries _deferredQueries = new();
        private readonly CancellationTokenSource _stop = new();
        private readonly SemaphoreSlim _sendGate = new(1, 1);
        private Task[] _receivers = [];
        private Task? _refresh;
        private Task? _replyTask;
        private Task? _deferredTask;
        private int _failure;
        private bool _announced;
        public RemoteDiscoveryOutcome? Failure => Volatile.Read(ref _failure) switch
        { 1 => RemoteDiscoveryOutcome.Conflict, 2 => RemoteDiscoveryOutcome.Unavailable, _ => null };

        public Publication(RemoteLanInterface network, string hostname, int index, IPAddress? linkLocal, int index6)
        {
            _network = network; _hostname = hostname;
            try
            {
                _transports.Add(new(network.Address, index));
                // IPv6 is a discovery transport only: publish the same A/negative-AAAA
                // records, never an IPv6 HTTP endpoint. Join only the selected LAN NIC.
                if (linkLocal is not null && index6 > 0) _transports.Add(new(linkLocal, index6));
            }
            catch { foreach (var transport in _transports) transport.Dispose(); _stop.Dispose(); _replies.Dispose(); _deferredQueries.Dispose(); _sendGate.Dispose(); throw; }
        }
        private sealed class Transport : IDisposable
        {
            internal readonly Socket Receiver, Sender;
            internal readonly IPEndPoint Group;
            internal readonly int Index;
            internal long LastMulticast;
            internal Transport(IPAddress address, int index)
            {
                Index = index;
                var ipv6 = address.AddressFamily == AddressFamily.InterNetworkV6;
                var level = ipv6 ? SocketOptionLevel.IPv6 : SocketOptionLevel.IP;
                Group = new(ipv6 ? new IPAddress(IPAddress.Parse("ff02::fb").GetAddressBytes(), index)
                    : IPAddress.Parse("224.0.0.251"), 5353);
                Receiver = CreateSocket(address.AddressFamily);
                Socket? sender = null;
                try
                {
                    Sender = sender = CreateSocket(address.AddressFamily);
                    // Shared wildcard is UDP discovery only. HTTP binding is untouched.
                    Receiver.Bind(new IPEndPoint(ipv6 ? IPAddress.IPv6Any : IPAddress.Any, 5353));
                    if (ipv6) Receiver.SetSocketOption(level, SocketOptionName.AddMembership, new IPv6MulticastOption(Group.Address, index));
                    else Receiver.SetSocketOption(level, SocketOptionName.AddMembership, new MulticastOption(Group.Address, index));
                    Sender.Bind(new IPEndPoint(address, 5353));
                    if (ipv6) Sender.SetSocketOption(level, SocketOptionName.MulticastInterface, index);
                    else Sender.SetSocketOption(level, SocketOptionName.MulticastInterface, address.GetAddressBytes());
                    ConfigureReplyHopLimits(Sender);
                    Sender.SetSocketOption(level, SocketOptionName.MulticastLoopback, true);
                }
                catch { Receiver.Dispose(); sender?.Dispose(); throw; }
            }
            private static Socket CreateSocket(AddressFamily family)
            {
                var socket = new Socket(family, SocketType.Dgram, ProtocolType.Udp);
                try
                {
                    if (family == AddressFamily.InterNetworkV6) socket.DualMode = false;
                    socket.ExclusiveAddressUse = false;
                    socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                    socket.SetSocketOption(family == AddressFamily.InterNetworkV6 ? SocketOptionLevel.IPv6 : SocketOptionLevel.IP,
                        SocketOptionName.PacketInformation, true);
                    return socket;
                }
                catch { socket.Dispose(); throw; }
            }
            public void Dispose() { Receiver.Dispose(); Sender.Dispose(); }
        }
        public async Task<RemoteDiscoveryResult> StartAsync(CancellationToken ct)
        {
            _receivers = _transports.SelectMany(t => new[] { ReceiveAsync(t.Receiver, t), ReceiveAsync(t.Sender, t) }).ToArray();
            _replyTask = ReplyAsync();
            _deferredTask = DeferredRepliesAsync();
            await Task.Delay(Random.Shared.Next(0, 251), ct);
            // RFC 6762: three probes 250 ms apart, proposed A in authority section.
            for (var probe = 0; probe < 3; probe++)
            {
                if (Failure is not null) return new(Failure.Value, "HostnameProbeFailed");
                if (!await SendGroupAsync(RemoteMdnsPacket.Probe(_hostname, _network.Address), ct, announcement: false))
                    return new(RemoteDiscoveryOutcome.Unavailable, "ProbeSendUnavailable");
                await Task.Delay(250, ct);
            }
            if (Failure is not null) return new(Failure.Value, "HostnameConflict");
            Volatile.Write(ref _announced, true);
            if (!await SendGroupAsync(RemoteMdnsPacket.Answer(_hostname, _network.Address), ct))
                return new(RemoteDiscoveryOutcome.Unavailable, "AnnouncementSendUnavailable");
            _refresh = RefreshAsync();
            // Admission/probing publishes the current address. A stale OS resolver cache must
            // not withdraw that record. Bounded uncached wire observations supervise it later;
            // neither admission nor a local observation claims physical LAN/Safari acceptance.
            if (Failure is not null) return new(Failure.Value, "HostnamePublicationUnavailable");
            return new(RemoteDiscoveryOutcome.Announced);
        }
        private async Task RefreshAsync()
        {
            try
            {
                await Task.Delay(1000, _stop.Token);
                await SendGroupAsync(RemoteMdnsPacket.Answer(_hostname, _network.Address), _stop.Token);
                using var timer = new PeriodicTimer(TimeSpan.FromSeconds(60));
                while (await timer.WaitForNextTickAsync(_stop.Token))
                    await SendGroupAsync(RemoteMdnsPacket.Answer(_hostname, _network.Address), _stop.Token);
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
            catch { Interlocked.CompareExchange(ref _failure, 2, 0); _stop.Cancel(); }
        }
        private async Task ReceiveAsync(Socket socket, Transport transport)
        {
            var buffer = new byte[4097];
            try
            {
                while (!_stop.IsCancellationRequested)
                {
                    var datagram = await RemoteMdnsIo.ReadAsync(socket, buffer.AsMemory(),
                        new IPEndPoint(socket.AddressFamily == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any, 0), _stop.Token);
                    if (datagram is null) continue;
                    var received = datagram.Value;
                    var peer = (IPEndPoint)received.RemoteEndPoint;
                    var self = peer.Address.Equals(((IPEndPoint)transport.Sender.LocalEndPoint!).Address) ? 1 : 0;
                    if (!SelectedPeer(_network, transport.Index, received.PacketInformation.Interface, peer.Address))
                    { RemoteDiscoveryEvents.Log.Datagram((int)peer.AddressFamily, 1, self); continue; }
                    if (received.ReceivedBytes > 4096 || (received.SocketFlags & SocketFlags.Truncated) != 0)
                    { RemoteDiscoveryEvents.Log.Datagram((int)peer.AddressFamily, 2, self); continue; }
                    var packet = buffer.AsSpan(0, received.ReceivedBytes).ToArray();
                    if (!RemoteMdnsPacket.TryRead(packet, out var message))
                    { RemoteDiscoveryEvents.Log.Datagram((int)peer.AddressFamily, 3, self); continue; }
                    RemoteDiscoveryEvents.Log.Datagram((int)peer.AddressFamily, 0, self);
                    // Conflicting A/AAAA claims, including simultaneous probes: yield conservatively, never hijack.
                    if (peer.Port == 5353 && RemoteMdnsPacket.Conflicts(message!, _hostname, _network.Address))
                    {
                        Interlocked.CompareExchange(ref _failure, 1, 0); _stop.Cancel(); return;
                    }
                    if (!Volatile.Read(ref _announced) || message!.IsResponse) continue;
                    foreach (var question in message.Questions.Where(q => RemoteMdnsPacket.Matches(q.Name, _hostname)))
                        RemoteDiscoveryEvents.Log.Query((int)peer.AddressFamily, (ushort)question.Type, (ushort)question.Class, self);
                    if (_deferredQueries.Observe(message, (packet[2] & 2) != 0, _hostname, _network.Address,
                        peer, transport.Group, Environment.TickCount64, Random.Shared.Next(400, 501))) continue;
                    var reply = RemoteMdnsReplies.Plan(message, _hostname, _network.Address, peer, transport.Group,
                        Environment.TickCount64 - Interlocked.Read(ref transport.LastMulticast));
                    if (reply is not null) _replies.TryAdd(reply);
                }
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
            catch { Interlocked.CompareExchange(ref _failure, 2, 0); _stop.Cancel(); }
        }
        private async Task DeferredRepliesAsync()
        {
            try
            {
                while (!_stop.IsCancellationRequested)
                    foreach (var query in await _deferredQueries.WaitReadyAsync(_stop.Token))
                    {
                        var transport = _transports.Single(t => t.Sender.AddressFamily == query.Group.AddressFamily);
                        var reply = RemoteMdnsReplies.Plan(query.Query, _hostname, _network.Address, query.Peer, query.Group,
                            Environment.TickCount64 - Interlocked.Read(ref transport.LastMulticast), query.Knowledge);
                        if (reply is not null) _replies.TryAdd(reply);
                    }
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
            catch { Interlocked.CompareExchange(ref _failure, 2, 0); _stop.Cancel(); }
        }
        private async Task ReplyAsync()
        {
            try
            {
                while (!_stop.IsCancellationRequested)
                {
                    var reply = await _replies.TakeAsync(_stop.Token);
                    var transport = _transports.Single(t => t.Sender.AddressFamily == reply.Destination.AddressFamily);
                    if (await SendAsync(transport, reply.Packet, reply.Destination, _stop.Token))
                        RemoteDiscoveryEvents.Log.Reply((int)transport.Sender.AddressFamily, reply.Destination.Equals(transport.Group) ? 0 : 1);
                    // Keep the original global 10 replies/sec ceiling, but queue distinct
                    // clients instead of discarding their cold-cache queries during a burst.
                    await Task.Delay(100, _stop.Token);
                    // The extra cache refresh shares the same packet budget. Re-check at send time
                    // so a burst of cold QU clients cannot each produce a redundant announcement.
                    if (reply.CacheRefresh is { } group
                        && Environment.TickCount64 - Interlocked.Read(ref transport.LastMulticast) >= 30_000)
                    {
                        if (await SendAsync(transport, reply.Packet, group, _stop.Token))
                            RemoteDiscoveryEvents.Log.Reply((int)transport.Sender.AddressFamily, 0);
                        await Task.Delay(100, _stop.Token);
                    }
                }
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
            catch { Interlocked.CompareExchange(ref _failure, 2, 0); _stop.Cancel(); }
        }
        private async Task<bool> SendGroupAsync(byte[] packet, CancellationToken ct, bool announcement = true)
        {
            var sent = false;
            foreach (var transport in _transports)
                sent |= await SendAsync(transport, packet, transport.Group, ct, announcement);
            return sent;
        }
        private async Task<bool> SendAsync(Transport transport, byte[] packet, IPEndPoint destination, CancellationToken ct, bool announcement = true)
        {
            await _sendGate.WaitAsync(ct);
            try
            {
                if (!await RemoteMdnsIo.SendAsync(transport.Sender, packet.AsMemory(), destination, ct)) return false;
                if (announcement && destination.Equals(transport.Group))
                    Interlocked.Exchange(ref transport.LastMulticast, Environment.TickCount64);
                return true;
            }
            finally { _sendGate.Release(); }
        }
        public async Task StopAsync()
        {
            var published = _announced;
            Volatile.Write(ref _announced, false); _stop.Cancel();
            try
            {
                await Task.WhenAll(_receivers);
                if (_refresh is not null) await _refresh;
                if (_replyTask is not null) await _replyTask;
                if (_deferredTask is not null) await _deferredTask;
                // Withdraw actual A/NSEC records, not only a service PTR. Always close sockets even when the NIC is gone.
                if (published && Failure != RemoteDiscoveryOutcome.Conflict)
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                    await SendGroupAsync(RemoteMdnsPacket.Answer(_hostname, _network.Address, 0), timeout.Token);
                    await Task.Delay(250, timeout.Token);
                    await SendGroupAsync(RemoteMdnsPacket.Answer(_hostname, _network.Address, 0), timeout.Token);
                }
            }
            catch { /* Short TTL bounds stale caches if the interface has disappeared. */ }
            finally { foreach (var transport in _transports) transport.Dispose(); _stop.Dispose(); _sendGate.Dispose(); _replies.Dispose(); _deferredQueries.Dispose(); }
        }
    }
}
