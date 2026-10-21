using System.Diagnostics.Tracing;

namespace DisplayCore.Platform.Windows.Remote;

// Opt-in runtime diagnostics only. No hostname, peer address, raw packet or authentication data.
[EventSource(Name = "DisplayCore-RemoteDiscovery")]
internal sealed class RemoteDiscoveryEvents : EventSource
{
    internal static readonly RemoteDiscoveryEvents Log = new();
    [Event(1, Level = EventLevel.Informational)]
    public void Query(int family, int type, int questionClass, int self = 0)
    {
        try { if (IsEnabled()) WriteEvent(1, family, type, questionClass, self); } catch { }
    }
    [Event(2, Level = EventLevel.Informational)]
    public void Reply(int family, int unicast)
    {
        try { if (IsEnabled()) WriteEvent(2, family, unicast); } catch { }
    }
    // Stage: 0 parsed, 1 peer/interface rejected, 2 size/truncation, 3 invalid framing, 4 peer ICMP.
    // self=-1 when a receive exception supplies no endpoint; otherwise 0 remote, 1 self-generated.
    // Includes no payload bytes, DNS names, addresses or HTTP/authentication data.
    [Event(3, Level = EventLevel.Informational)]
    public void Datagram(int family, int stage, int self = 0)
    {
        try { if (IsEnabled()) WriteEvent(3, family, stage, self); } catch { }
    }
}
