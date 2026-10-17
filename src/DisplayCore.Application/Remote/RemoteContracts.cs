namespace DisplayCore.Application.Remote;

// No raw bearer, pairing or CSRF secret belongs in a persisted document.
public sealed record RemoteDevice(Guid Id, string Name, string Browser, string CredentialHash,
    DateTimeOffset CreatedAt, DateTimeOffset LastSeenAt, DateTimeOffset ExpiresAt, bool Revoked = false);
public sealed record RemotePreferences(int SchemaVersion, Guid ServerId, bool Enabled,
    string? InterfaceId, int Port, IReadOnlyList<RemoteDevice> Devices)
{
    public string? SelectedAddress { get; init; }
    public string? LocalHostname { get; init; }
    // Transport generations: 0 original HTTP, 1 HTTPS, 2 name/code + PC-approved trusted-LAN HTTP.
    // Keep the persisted field name for compatibility; cutovers revoke older credentials once.
    public int SecureTransportVersion { get; init; }
    public static RemotePreferences Create() => new(1, Guid.NewGuid(), false, null, 48721, []);
}
public interface IRemoteControlStore
{
    Task<RemotePreferences?> LoadAsync(CancellationToken cancellationToken = default);
    Task SaveAsync(RemotePreferences preferences, CancellationToken cancellationToken = default);
}
public sealed class RemoteControlException(string message, Exception? innerException = null, string? reason = null)
    : Exception(message, innerException)
{
    public string? Reason { get; } = reason;
}
