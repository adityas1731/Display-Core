using System.Net;
using Haukcode.Mdns;

namespace DisplayCore.Platform.Windows.Remote;

[Flags]
internal enum RemoteMdnsKnowledge { None = 0, Address = 1, Negative = 2, Both = Address | Negative }

internal sealed record RemoteMdnsDeferredQuery(DnsMessage Query, IPEndPoint Peer, IPEndPoint Group, RemoteMdnsKnowledge Knowledge);

// RFC 6762 §7.2: TC queries are complete DNS packets, followed by more cache entries.
// Keep only two knowledge bits and one representative owned question, not peer RDATA.
// No task per datagram or idle polling; one publication-owned worker drains 32 bounded batches.
internal sealed class RemoteMdnsDeferredQueries : IDisposable
{
    internal const int Capacity = 32;
    private sealed class Batch(RemoteMdnsDeferredQuery query, long now, int delay)
    {
        internal RemoteMdnsDeferredQuery Query = query;
        internal readonly long Expires = now + 2000;
        internal long Due = now + delay;
    }
    private readonly Dictionary<(IPEndPoint, IPEndPoint), Batch> _pending = [];
    private readonly SemaphoreSlim _changed = new(0, 1);

    // Return true only if this query/continuation is deferred or deliberately shed at capacity.
    internal bool Observe(DnsMessage message, bool truncated, string hostname, IPAddress address,
        IPEndPoint peer, IPEndPoint group, long now, int delay)
    {
        if (delay is < 400 or > 500) throw new ArgumentOutOfRangeException(nameof(delay));
        if (message.IsResponse || peer.Port != 5353 || message.Authorities.Count != 0) return false;
        var questions = message.Questions.Where(q => RemoteMdnsPacket.Matches(q.Name, hostname)
            && (ushort)q.Type != 0 && ((ushort)q.Class & 0x7fff) is 1 or 255).ToArray();
        var knowledge = Knowledge(message, hostname, address);
        lock (_pending)
        {
            var key = (peer, group);
            if (_pending.TryGetValue(key, out var batch))
            {
                // Continuation packets normally have zero questions; only our records contribute.
                // A foreign query must not keep another batch alive or change its reply destination.
                if (questions.Length == 0 && knowledge == RemoteMdnsKnowledge.None) return false;
                batch.Query = batch.Query with { Knowledge = batch.Query.Knowledge | knowledge };
                if (questions.Any(q => ((ushort)q.Class & 0x8000) == 0))
                    batch.Query.Query.Questions[0] = batch.Query.Query.Questions[0] with { Class = DnsClass.IN };
                if (truncated) batch.Due = Math.Min(now + delay, batch.Expires);
                return true;
            }
            if (!truncated || questions.Length == 0) return false;
            if (_pending.Count == Capacity) return true;
            var query = new DnsMessage();
            query.Questions.Add(questions[0] with
            { Class = questions.Any(q => ((ushort)q.Class & 0x8000) == 0) ? DnsClass.IN : questions[0].Class });
            _pending.Add(key, new(new(query, peer, group, knowledge), now, delay));
            if (_changed.CurrentCount == 0) _changed.Release();
            return true;
        }
    }

    internal async Task<IReadOnlyList<RemoteMdnsDeferredQuery>> WaitReadyAsync(CancellationToken ct)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            long? next;
            lock (_pending) next = _pending.Count == 0 ? null : _pending.Values.Min(b => b.Due);
            if (next is null) await _changed.WaitAsync(ct);
            else
            {
                var delay = (int)Math.Clamp(next.Value - Environment.TickCount64, 0, 2000);
                await _changed.WaitAsync(delay, ct);
                var ready = TakeReady(Environment.TickCount64);
                if (ready.Count != 0) return ready;
            }
        }
    }

    public void Dispose() => _changed.Dispose();

    internal IReadOnlyList<RemoteMdnsDeferredQuery> TakeReady(long now)
    {
        lock (_pending)
        {
            var ready = _pending.Where(p => p.Value.Due <= now).ToArray();
            foreach (var entry in ready) _pending.Remove(entry.Key);
            return ready.Select(p => p.Value.Query).ToArray();
        }
    }

    internal static RemoteMdnsKnowledge Knowledge(DnsMessage message, string hostname, IPAddress address)
    {
        var known = RemoteMdnsKnowledge.None;
        foreach (var record in message.Answers.Where(r => r.Ttl >= 60 && RemoteMdnsPacket.Matches(r.Name, hostname)
            && ((ushort)r.Class & 0x7fff) == 1))
        {
            if (record.Type == DnsRecordType.A && record.Data.SequenceEqual(address.GetAddressBytes()))
                known |= RemoteMdnsKnowledge.Address;
            // Only exact canonical RDATA suppresses our synthesized negative record. Do not trust
            // malformed/foreign bitmaps or unresolved compression pointers from untrusted peers.
            if (record.Type == DnsRecordType.NSEC && record.Data.SequenceEqual(RemoteMdnsPacket.NegativeData(hostname)))
                known |= RemoteMdnsKnowledge.Negative;
        }
        return known;
    }
}
