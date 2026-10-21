namespace DisplayCore.Remote;

public enum RemoteDiscoveryOutcome { Announced, Conflict, Unavailable }
public sealed record RemoteDiscoveryResult(RemoteDiscoveryOutcome Outcome, string? Reason = null);
public enum RemoteDiscoveryHealth { Unknown, Responding, NoResponse, OtherResponderPresent }

/// <summary>Discovery never selects an interface, binds HTTP, or grants permissions.</summary>
public interface IRemoteDiscovery
{
    RemoteDiscoveryOutcome? Failure => null;
    // A debounced selected-network/resume epoch, independent of an unchanged IPv4 address.
    long NetworkGeneration => 0;
    Task<RemoteDiscoveryHealth> CheckHealthAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(RemoteDiscoveryHealth.Unknown);
    Task<RemoteDiscoveryResult> AnnounceAsync(RemoteLanInterface network, string hostname, int port,
        CancellationToken cancellationToken = default);
    Task WithdrawAsync(CancellationToken cancellationToken = default);
}

public static class RemoteHostname
{
    public static string For(Guid serverId, int ordinal = 1)
    {
        if (serverId == Guid.Empty || ordinal is < 1 or > 99) throw new ArgumentException("Invalid local hostname identity.");
        var label = "displaycore-" + serverId.ToString("N")[..8];
        return label + (ordinal == 1 ? "" : "-" + ordinal) + ".local";
    }

    public static int Ordinal(Guid serverId, string hostname)
    {
        for (var ordinal = 1; ordinal <= 99; ordinal++)
            if (string.Equals(hostname, For(serverId, ordinal), StringComparison.Ordinal)) return ordinal;
        return 0;
    }

    public static string PairingUrl(string address, DesktopPairing pairing) =>
        address + "/pair"; // QR opens the page only; name and the PC's six-digit code are always required.
}
