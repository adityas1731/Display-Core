using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using DisplayCore.Application.Remote;
using Microsoft.AspNetCore.Connections;

namespace DisplayCore.Remote;

public sealed record RemoteStartupFailure(string Reason, string Message)
{
    public RemoteControlException Exception(Exception? inner = null) => new(Message, inner, Reason);
    public static RemoteStartupFailure Create(string reason, int port = 48721, string? network = null) => new(reason, reason switch
    {
        "NetworkCategoryPublic" => $"Your {network ?? "Wi-Fi or Ethernet"} network is currently marked Public in Windows. DisplayCore Remote Control only accepts Private networks. For a trusted LAN, open Windows Settings → Network & internet → your connected network → Network profile type → Private, then retry.",
        "SelectedInterfaceMissing" => "The selected network interface is unavailable. Rediscover and explicitly select a private Wi-Fi or Ethernet network.",
        "SelectedAddressUnavailable" => "The selected IPv4 address is unavailable. Rediscover and select a current address on the intended private network.",
        "SelectionRequired" => "Multiple private LAN addresses are available. Select the intended Wi-Fi or Ethernet address before retrying.",
        "NoEligiblePrivateLanAddress" => "No usable private Wi-Fi or physical Ethernet address is available. Connect to a trusted Private network, then rediscover.",
        "NetworkDiscoveryFailed" => "Windows network classification is unavailable. Remote Control remains offline. Rediscover or check Diagnostics.",
        "InvalidPort" => "Choose a whole-number port from 1024 to 65535.",
        "PortInUse" => $"Port {port} is already in use. Choose another port explicitly, or stop the application using it, then retry.",
        "BindAccessDenied" => $"Windows denied binding port {port}. Check port restrictions or security software. Do not enable Public-network firewall access.",
        "BindFailed" => $"The selected LAN address could not be bound on port {port}. Rediscover and check Diagnostics.",
        "SettingsUnavailable" => "Remote Control settings could not be saved or loaded. The listener is offline; check Diagnostics.",
        _ => "Remote Control could not start. The listener is offline; check Diagnostics and retry."
    });
    public static RemoteStartupFailure From(Exception exception, int port)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is RemoteControlException { Reason: { } reason }) return Create(reason, port);
            if (current is AddressInUseException) return Create("PortInUse", port);
            if (current is SocketException socket) return Create(socket.SocketErrorCode switch
            {
                SocketError.AddressAlreadyInUse => "PortInUse",
                SocketError.AccessDenied => "BindAccessDenied",
                SocketError.AddressNotAvailable => "SelectedAddressUnavailable",
                _ => "BindFailed"
            }, port);
        }
        return Create(exception is RemoteControlException ? "SettingsUnavailable" : "ServerStartupFailed", port);
    }
    public static bool PortInUse(IPAddress address, int port) => IPGlobalProperties.GetIPGlobalProperties()
        .GetActiveTcpListeners().Any(e => e.Port == port &&
            (e.Address.Equals(address) || e.Address.Equals(IPAddress.Any) || e.Address.Equals(IPAddress.IPv6Any)));
}
