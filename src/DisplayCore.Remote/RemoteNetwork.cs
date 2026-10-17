using System.Net;
using System.Net.Sockets;

namespace DisplayCore.Remote;

public sealed record RemoteLanInterface(string Id, string Name, IPAddress Address, int PrefixLength,
    bool Physical, bool PrivateNetwork, bool Tunnel = false)
{
    public string SelectionKey => Id + "/" + Address;
    public bool IsEligible => Physical && PrivateNetwork && !Tunnel && PrefixLength is >= 8 and <= 30
        && RemoteNetwork.IsPrivate(Address);
    public bool Contains(IPAddress? address)
    {
        if (address is null) return false;
        if (IPAddress.IsLoopback(address)) return true; // Local test clients, never a listener wildcard.
        if (!RemoteNetwork.IsPrivate(address)) return false;
        var left = Address.GetAddressBytes();
        var right = address.GetAddressBytes();
        if (left.Length != 4 || right.Length != 4) return false;
        for (var bit = 0; bit < PrefixLength; bit++)
            if ((left[bit / 8] & (1 << (7 - bit % 8))) != (right[bit / 8] & (1 << (7 - bit % 8)))) return false;
        return true;
    }
    public override string ToString() => $"{Name} · {Address} (Private)";
}
// Desktop diagnostics only. None of this metadata is returned by the remote API.
public sealed record RemoteNetworkCandidate(string Id, string Name, string Description, string Type,
    string Status, string Category, IPAddress? Address, int PrefixLength, bool Physical, bool GatewayPresent,
    bool AddressPreferred = true)
{
    public string? Rejection => RemoteNetwork.Rejection(this);
    public RemoteLanInterface? Eligible => Rejection is null && Address is not null
        ? new(Id, Name, Address, PrefixLength, true, true) : null;
}
public static class RemoteNetwork
{
    public static string? Rejection(RemoteNetworkCandidate n)
    {
        if (IsTunnelOrVirtual(n.Name + " " + n.Description) || n.Type is "Tunnel" or "Loopback") return "TunnelOrVirtualInterface";
        if (n.Status != "Up") return "InterfaceDown";
        if (n.Type is not ("Ethernet" or "Wireless80211") || !n.Physical) return "NotPhysicalWifiOrEthernet";
        if (n.Address is null) return "NoIpv4Address";
        if (n.Address.AddressFamily != AddressFamily.InterNetwork) return "NotIpv4";
        var bytes = n.Address.GetAddressBytes();
        if (bytes[0] == 169 && bytes[1] == 254) return "ApipaAddress";
        if (!IsPrivate(n.Address)) return "NotPrivateIpv4";
        if (!n.AddressPreferred) return "AddressNotPreferred";
        if (n.PrefixLength is < 8 or > 30) return "UnsupportedPrefixLength";
        if (n.Category == "Public") return "NetworkCategoryPublic";
        if (n.Category != "Private") return "NetworkCategoryUntrusted";
        return null;
    }
    public static bool IsTunnelOrVirtual(string description) => new[]
        { "virtual", "hyper-v", "vpn", "tunnel", "warp", "wireguard", "tailscale", "zerotier", "tap-", "vmware", "loopback", "wsl", "docker" }
        .Any(word => description.Contains(word, StringComparison.OrdinalIgnoreCase));

    public static bool IsPrivate(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork) return false;
        var b = address.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168);
    }
}
public interface IRemoteNetworkCatalog
{
    IReadOnlyList<RemoteNetworkCandidate> Candidates => [];
    string? DiscoveryFailure => null;
    Task<IReadOnlyList<RemoteLanInterface>> GetAsync(CancellationToken cancellationToken = default);
}
