using System.Net;
using Haukcode.Mdns;

namespace DisplayCore.Platform.Windows.Remote;

internal sealed record RemoteMdnsReply(byte[] Packet, IPEndPoint Destination, ushort Id, IPEndPoint? CacheRefresh = null,
    RemoteMdnsKnowledge Suppressed = default);

// A multicast answer can satisfy many queries. A unicast answer cannot satisfy another
// client (or another legacy query ID). Partial known-answer variants must stay distinct too.
// Bound and coalesce equivalent pending work, not all clients.
internal sealed class RemoteMdnsReplies : IDisposable
{
    internal const int Capacity = 32;
    private readonly Queue<RemoteMdnsReply> _pending = new();
    private readonly HashSet<(IPEndPoint, ushort, RemoteMdnsKnowledge)> _keys = [];
    private readonly SemaphoreSlim _ready = new(0);
    internal bool TryAdd(RemoteMdnsReply reply)
    {
        lock (_pending)
        {
            var key = (reply.Destination, reply.Id, reply.Suppressed);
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
            var reply = _pending.Dequeue(); _keys.Remove((reply.Destination, reply.Id, reply.Suppressed)); return reply;
        }
    }
    public void Dispose() => _ready.Dispose();

    internal static RemoteMdnsReply? Plan(DnsMessage message, string hostname, IPAddress address,
        IPEndPoint peer, IPEndPoint group, long sinceMulticast, RemoteMdnsKnowledge knowledge = default)
    {
        if (message.IsResponse) return null;
        // We uniquely own this hostname and only publish A. Missing RR types,
        // including modern HTTPS/SVCB lookups, need authoritative NSEC rather than
        // silence (RFC 6762 §6.1). Never answer another name or forward a query.
        var questions = message.Questions.Where(q => RemoteMdnsPacket.Matches(q.Name, hostname)
            && (ushort)q.Type != 0 && ((ushort)q.Class & 0x7fff) is 1 or 255).ToArray();
        if (questions.Length == 0) return null;
        var legacy = peer.Port != 5353;
        // Known answers are query Answer-section cache entries, never authoritative claims.
        // Probe defense and legacy DNS replies must not be suppressed by those entries.
        if (!legacy && message.Authorities.Count == 0)
            knowledge |= RemoteMdnsDeferredQueries.Knowledge(message, hostname, address);
        else knowledge = default;
        if (knowledge == RemoteMdnsKnowledge.Both) return null;
        // Do not replace a requested QU unicast reply with multicast after an idle period.
        // Deliver directly to the querier, and separately refresh multicast caches when due.
        // This keeps cold QU lookup independent of multicast reply delivery on Wi-Fi/extenders.
        var multicast = !legacy && questions.Any(q => ((ushort)q.Class & 0x8000) == 0);
        var refresh = !legacy && !multicast && message.Authorities.Count == 0 && sinceMulticast >= 30_000;
        var id = legacy ? message.Id : (ushort)0;
        return new(RemoteMdnsPacket.AddressReply(hostname, address, legacy ? 10u : 120u,
            id, legacy ? questions[0] : null, !knowledge.HasFlag(RemoteMdnsKnowledge.Address),
            !knowledge.HasFlag(RemoteMdnsKnowledge.Negative)), multicast ? group : peer, id, refresh ? group : null, knowledge);
    }
}
