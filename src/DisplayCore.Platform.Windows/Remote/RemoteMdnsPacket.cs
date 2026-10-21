using System.Buffers.Binary;
using System.Net;
using Haukcode.Mdns;

namespace DisplayCore.Platform.Windows.Remote;

internal static class RemoteMdnsPacket
{
    internal static bool Matches(string name, string hostname) => name.TrimEnd('.').Equals(hostname, StringComparison.OrdinalIgnoreCase);
    internal static byte[] Probe(string hostname, IPAddress address)
    {
        var message = new DnsMessage();
        // Shared-port queriers cannot rely on receiving unicast conflict replies:
        // an earlier socket may consume them. QM keeps probe defense visible to
        // every responder (RFC 6762 section 15.1).
        message.Questions.Add(new(hostname, (DnsRecordType)255, DnsClass.IN));
        message.Authorities.Add(new(hostname, DnsRecordType.A, DnsClass.IN, 120, DnsEncoder.BuildA(address)));
        return DnsEncoder.Encode(message);
    }
    internal static byte[] Answer(string hostname, IPAddress address, uint ttl = 120, ushort id = 0, DnsQuestion? legacy = null)
        => BuildAnswer(hostname, address, ttl, id, legacy, explicitNegative: false);

    // Publish A and explicit absence of other types; valid known answers may suppress cached records.
    internal static byte[] AddressReply(string hostname, IPAddress address, uint ttl = 120, ushort id = 0, DnsQuestion? legacy = null,
        bool includeAddress = true, bool includeNegative = true)
        => BuildAnswer(hostname, address, ttl, id, legacy, explicitNegative: true, includeAddress, includeNegative);

    private static byte[] BuildAnswer(string hostname, IPAddress address, uint ttl, ushort id, DnsQuestion? legacy, bool explicitNegative,
        bool includeAddress = true, bool includeNegative = true)
    {
        var message = new DnsMessage { Id = id, IsResponse = true, IsAuthoritative = true };
        var cls = legacy is null ? DnsClass.IN_Unicast : DnsClass.IN;
        if (legacy is not null) message.Questions.Add(legacy with { Class = DnsClass.IN });
        if (includeAddress) message.Answers.Add(new(hostname, DnsRecordType.A, cls, ttl, DnsEncoder.BuildA(address)));
        // Negative AAAA answer: own only A. NSEC next-name then bitmap window 0, length 1, A bit.
        if (includeNegative) (explicitNegative ? message.Answers : message.Additionals).Add(new(hostname, DnsRecordType.NSEC, cls, ttl,
            NegativeData(hostname)));
        return DnsEncoder.Encode(message);
    }

    internal static byte[] NegativeData(string hostname) => [.. DnsEncoder.BuildPtr(hostname), 0, 1, 0x40];

    internal static bool Conflicts(DnsMessage message, string hostname, IPAddress address) =>
        (message.IsResponse ? message.Answers.Concat(message.Additionals) : message.Authorities)
        .Any(r => r.Ttl != 0 && Matches(r.Name, hostname) && ((ushort)r.Class & 0x7fff) == 1
            && ((r.Type == DnsRecordType.A && r.Data.Length == 4 && !r.Data.SequenceEqual(address.GetAddressBytes()))
                || ((ushort)r.Type == 28 && r.Data.Length == 16)));

    internal static bool TryRead(byte[] packet, out DnsMessage? message)
    {
        message = null;
        // Bound untrusted DNS framing before the library parser: counts, names, compression and RDATA.
        if (packet.Length is < 12 or > 4096 || (Read16(packet, 2) & 0x780f) != 0
            || (Read16(packet, 2) & 0x8200) == 0x8200) return false;
        var counts = Enumerable.Range(0, 4).Select(i => (int)Read16(packet, 4 + 2 * i)).ToArray();
        if (counts.Sum() > 64) return false;
        var position = 12;
        for (var section = 0; section < 4; section++)
            for (var record = 0; record < counts[section]; record++)
            {
                if (!SkipName(packet, ref position)) return false;
                var header = section == 0 ? 4 : 10;
                if (position + header > packet.Length) return false;
                var dataLength = section == 0 ? 0 : Read16(packet, position + 8);
                position += header + dataLength;
                if (position > packet.Length) return false;
            }
        return position == packet.Length && DnsParser.TryParse(packet, out message);
    }
    private static ushort Read16(byte[] packet, int offset) => BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(offset, 2));
    private static bool SkipName(byte[] packet, ref int position)
    {
        var cursor = position; var end = -1; var expanded = 1; var jumps = 0;
        var seen = new HashSet<int>();
        while (cursor < packet.Length && seen.Add(cursor))
        {
            var length = packet[cursor++];
            if (length == 0) { position = end < 0 ? cursor : end; return true; }
            if ((length & 0xc0) == 0xc0)
            {
                if (cursor >= packet.Length || ++jumps > 10) return false;
                var target = ((length & 0x3f) << 8) | packet[cursor++];
                if (target < 12 || target >= cursor - 2) return false; // Earlier names only; never loops, forward/header pointers.
                if (end < 0) end = cursor;
                cursor = target;
            }
            else
            {
                if (length > 63 || cursor + length > packet.Length || (expanded += length + 1) > 255) return false;
                cursor += length;
            }
        }
        return false;
    }
}
