using System.Net;
using System.Net.Sockets;

namespace DisplayCore.Platform.Windows.Remote;

internal static class RemoteMdnsIo
{
    // Windows reports an oversized UDP message and a previous peer's ICMP rejection
    // as receive exceptions. Neither means that our selected NIC or socket is gone.
    internal static bool IsDatagramError(SocketError error) => error is SocketError.MessageSize
        or SocketError.ConnectionReset or SocketError.ConnectionRefused;

    internal static async ValueTask<SocketReceiveMessageFromResult?> ReadAsync(Socket socket, Memory<byte> buffer,
        EndPoint wildcard, CancellationToken ct)
    {
        try { return await socket.ReceiveMessageFromAsync(buffer, SocketFlags.None, wildcard, ct).ConfigureAwait(false); }
        catch (SocketException exception) when (IsDatagramError(exception.SocketErrorCode))
        {
            // No endpoint is available on this error path; -1 means unknown, not a remote phone.
            RemoteDiscoveryEvents.Log.Datagram((int)socket.AddressFamily,
                exception.SocketErrorCode == SocketError.MessageSize ? 2 : 4, -1);
            return null;
        }
    }

    internal static async ValueTask<bool> SendAsync(Socket socket, ReadOnlyMemory<byte> packet, EndPoint destination, CancellationToken ct)
    {
        // Winsock may surface a previous peer's ICMP error on the next send too.
        // Consume it and retry once, never loop indefinitely or claim a failed send succeeded.
        for (var attempt = 0; attempt < 2; attempt++)
        {
            try { await socket.SendToAsync(packet, SocketFlags.None, destination, ct).ConfigureAwait(false); return true; }
            catch (SocketException exception) when (IsDatagramError(exception.SocketErrorCode))
            {
                RemoteDiscoveryEvents.Log.Datagram((int)socket.AddressFamily,
                    exception.SocketErrorCode == SocketError.MessageSize ? 2 : 4, -1);
                if (exception.SocketErrorCode == SocketError.MessageSize || attempt == 1) return false;
            }
        }
        return false;
    }
}
