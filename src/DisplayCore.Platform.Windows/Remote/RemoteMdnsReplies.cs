using System.Net;
using Haukcode.Mdns;

namespace DisplayCore.Platform.Windows.Remote;

internal sealed record RemoteMdnsReply(byte[] Packet, IPEndPoint Destination, ushort Id);

// A multicast answer can satisfy many queries. A unicast answer cannot satisfy another
// client (or another legacy query ID). Bound and coalesce pending work, not all clients.
internal sealed class RemoteMdnsReplies : IDisposable
{
    internal const int Capacity = 32;
    private readonly Queue<RemoteMdnsReply> _pending = new();
    private readonly HashSet<(IPEndPoint, ushort)> _keys = [];
    private readonly SemaphoreSlim _ready = new(0);
    internal bool TryAdd(RemoteMdnsReply reply)
    {
        lock (_pending)
        {
            var key = (reply.Destination, reply.Id);
            if (_keys.Contains(key)) return true;
            if (_pending.Count == Capacity) return false;
            _keys.Add(key); _pending.Enqueue(reply); _ready.Release(); return true;
        }
    }
    internal async Task<RemoteMdnsReply> TakeAsync(CancellationToken ct)
    {
        await _ready.WaitAsync(ct);
        lock (_pending)
        {
            var reply = _pending.Dequeue(); _keys.Remove((reply.Destination, reply.Id)); return reply;
        }
    }
    public void Dispose() => _ready.Dispose();

    internal static RemoteMdnsReply? Plan(DnsMessage message, string hostname, IPAddress address,
        IPEndPoint peer, IPEndPoint group, long sinceMulticast)
    {
        if (message.IsResponse) return null;
        // We uniquely own this hostname and only publish A. Missing RR types,
        // including modern HTTPS/SVCB lookups, need authoritative NSEC rather than
        // silence (RFC 6762 §6.1). Never answer another name or forward a query.
        var questions = message.Questions.Where(q => RemoteMdnsPacket.Matches(q.Name, hostname)
            && (ushort)q.Type != 0 && ((ushort)q.Class & 0x7fff) == 1).ToArray();
        if (questions.Length == 0) return null;
        var legacy = peer.Port != 5353;
        // RFC 6762 §5.3/5.4: any QM needs multicast. QU may also use multicast;
        // refresh peer caches if the record has not been multicast in a quarter TTL.
        var multicast = !legacy && (questions.Any(q => ((ushort)q.Class & 0x8000) == 0)
            || (message.Authorities.Count == 0 && sinceMulticast >= 30_000));
        var id = legacy ? message.Id : (ushort)0;
        return new(RemoteMdnsPacket.AddressReply(hostname, address, legacy ? 10u : 120u,
            id, legacy ? questions[0] : null), multicast ? group : peer, id);
    }
}
