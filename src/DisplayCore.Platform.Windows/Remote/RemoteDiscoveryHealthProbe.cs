using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using DisplayCore.Remote;
using Haukcode.Mdns;

namespace DisplayCore.Platform.Windows.Remote;

internal static class RemoteDiscoveryHealthProbe
{
    internal static async Task<RemoteDiscoveryHealth> CheckAsync(IPAddress address, string hostname, CancellationToken ct, bool broker = false)
    {
        using var client = new UdpClient(new IPEndPoint(address, 0));
        client.Client.Ttl = 255;
        var query = new DnsMessage { Id = (ushort)RandomNumberGenerator.GetInt32(1, 65536) };
        query.Questions.Add(new(hostname, DnsRecordType.A, DnsClass.IN));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromMilliseconds(750));
        try
        {
            await client.SendAsync(DnsEncoder.Encode(query), new IPEndPoint(address, 5353), deadline.Token);
            while (true)
            {
                var received = await client.ReceiveAsync(deadline.Token);
                if (Matches(received, address, hostname, query.Id)) return RemoteDiscoveryHealth.Responding;
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            if (broker) return RemoteDiscoveryHealth.NoResponse; // The broker normally owns a different PID.
            return OtherExactOwner(address) switch
            { true => RemoteDiscoveryHealth.OtherResponderPresent, false => RemoteDiscoveryHealth.NoResponse, null => RemoteDiscoveryHealth.Unknown };
        }
        catch (SocketException) { return RemoteDiscoveryHealth.Unknown; }
    }
    internal static bool Matches(UdpReceiveResult received, IPAddress address, string hostname, ushort id) =>
        received.RemoteEndPoint.Equals(new IPEndPoint(address, 5353))
        && RemoteMdnsPacket.TryRead(received.Buffer, out var message) && message!.IsResponse && message.Id == id
        && message.Answers.Any(r => RemoteMdnsPacket.Matches(r.Name, hostname) && r.Type == DnsRecordType.A
            && ((ushort)r.Class & 0x7fff) == 1 && r.Ttl > 0 && r.Data.SequenceEqual(address.GetAddressBytes()));

    // Read-only UDP ownership metadata. Presence is a reason to avoid disruptive retries,
    // not proof that this process received a particular packet or blocked a remote phone.
    private static bool? OtherExactOwner(IPAddress address)
    {
        IntPtr buffer = IntPtr.Zero;
        try
        {
            var size = 0;
            var result = GetExtendedUdpTable(IntPtr.Zero, ref size, false, 2, 1, 0);
            if (result != 122 || size < 4) return null;
            buffer = Marshal.AllocHGlobal(size);
            if (GetExtendedUdpTable(buffer, ref size, false, 2, 1, 0) != 0) return null;
            var count = Marshal.ReadInt32(buffer);
            if (count < 0 || count > (size - 4) / 12) return null;
            var expected = BitConverter.ToInt32(address.GetAddressBytes());
            for (var i = 0; i < count; i++)
            {
                var row = IntPtr.Add(buffer, 4 + i * 12);
                var port = new byte[4]; Marshal.Copy(IntPtr.Add(row, 4), port, 0, 4);
                if (Marshal.ReadInt32(row) == expected && BinaryPrimitives.ReadUInt16BigEndian(port) == 5353
                    && Marshal.ReadInt32(row, 8) != Environment.ProcessId) return true;
            }
            return false;
        }
        catch { return null; }
        finally { if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer); }
    }
    [DllImport("iphlpapi.dll")] private static extern uint GetExtendedUdpTable(IntPtr table, ref int size,
        [MarshalAs(UnmanagedType.Bool)] bool order, int family, int tableClass, uint reserved);
}
