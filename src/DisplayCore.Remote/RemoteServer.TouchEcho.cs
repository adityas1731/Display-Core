using System.Net;
using System.Net.WebSockets;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Http;

namespace DisplayCore.Remote;

public sealed partial class RemoteServer
{
    // Pre-authentication occupancy is separate from the authority's single
    // verified consent lease. One silent peer cannot take every hello slot.
    private readonly HashSet<IPAddress> _echoHellos = [];
    private readonly object _echoHelloSync = new();

    private bool TryBeginEchoHello(IPAddress peer)
    {
        lock (_echoHelloSync)
            return _echoHellos.Count < 8 && _echoHellos.Add(peer);
    }

    private void EndEchoHello(IPAddress peer)
    {
        lock (_echoHelloSync) _echoHellos.Remove(peer);
    }
    private sealed class EchoHello { public string? Receipt { get; init; } }
    private sealed class EchoMessage
    {
        public string? Type { get; init; }
        public long Sequence { get; init; }
        public double Progress { get; init; }
    }

    private async Task HandleTouchEchoAsync(HttpContext context)
    {
        var peer = context.Connection.RemoteIpAddress!; // Validated by the HTTP boundary.
        if (!TryBeginEchoHello(peer))
        { await Error(context, 429, "pairing_busy"); return; }
        var helloPending = true;
        Guid? lease = null;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, _lifetime?.Token ?? CancellationToken.None);
        try
        {
            using var socket = await context.WebSockets.AcceptWebSocketAsync();
            using var writes = new SemaphoreSlim(1, 1);
            stop.CancelAfter(TimeSpan.FromSeconds(5));
            var hello = await ReadEchoAsync<EchoHello>(socket, stop.Token);
            if (hello?.Receipt is not { Length: 43 } receipt || !Running) return;
            lease = await authority.AttachTouchEchoAsync(receipt, stop.Token);
            EndEchoHello(peer);
            helloPending = false;
            if (lease is null || authority.PendingApproval is not { } pending) return;
            var remaining = pending.ExpiresAt - _time.GetUtcNow();
            if (remaining <= TimeSpan.Zero) return;
            stop.CancelAfter(remaining); // Original desktop expiry, never a new window on connect.
            var updates = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
            { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true, SingleWriter = false });
            EventHandler changed = (_, _) => updates.Writer.TryWrite(true);
            authority.PairingChanged += changed;
            try
            {
                updates.Writer.TryWrite(true);
                var sending = SendEchoAsync(socket, lease.Value, updates.Reader, writes, stop);
                var receiving = ReceiveEchoAsync(socket, lease.Value, stop.Token);
                await Task.WhenAny(sending, receiving);
                // Send the close frame before cancelling a pending ReceiveAsync, which
                // otherwise aborts the socket and drops the closing handshake.
                await CloseEchoOutputAsync(socket, writes);
                stop.Cancel();
                try { await Task.WhenAll(sending, receiving); }
                catch (Exception e) when (e is OperationCanceledException or WebSocketException or JsonException or InvalidOperationException) { }
            }
            finally { authority.PairingChanged -= changed; }
        }
        catch (Exception e) when (e is OperationCanceledException or WebSocketException or JsonException or InvalidOperationException) { }
        finally
        {
            if (helloPending) EndEchoHello(peer);
            if (lease is { } id) await authority.CancelTouchEchoAsync(id);
        }
    }

    private async Task SendEchoAsync(WebSocket socket, Guid lease, ChannelReader<bool> updates, SemaphoreSlim writes, CancellationTokenSource stop)
    {
        while (!stop.IsCancellationRequested)
        {
            await updates.ReadAsync(stop.Token);
            var state = Running ? authority.TouchEcho(lease) : null;
            var bytes = JsonSerializer.SerializeToUtf8Bytes(state is null ? (object)new { Type = "closed" }
                : new { Type = "state", State = state }, Json);
            await writes.WaitAsync(stop.Token);
            try { await socket.SendAsync(bytes.AsMemory(), WebSocketMessageType.Text, true, stop.Token); }
            finally { writes.Release(); }
            if (state is null) return;
        }
    }

    private static async Task CloseEchoOutputAsync(WebSocket socket, SemaphoreSlim writes)
    {
        if (socket.State is not (WebSocketState.Open or WebSocketState.CloseReceived)) return;
        using var closing = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        try
        {
            await writes.WaitAsync(closing.Token);
            try { await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "Pairing ended", closing.Token); }
            finally { writes.Release(); }
        }
        catch (Exception e) when (e is OperationCanceledException or WebSocketException or InvalidOperationException) { }
    }

    private async Task ReceiveEchoAsync(WebSocket socket, Guid lease, CancellationToken ct)
    {
        var budget = new RemoteRateLimits(_time);
        while (Running && !ct.IsCancellationRequested)
        {
            var message = await ReadEchoAsync<EchoMessage>(socket, ct);
            if (message?.Type is null || !budget.Allow("events", 50, TimeSpan.FromSeconds(1))
                || !await authority.SendTouchEchoAsync(lease,
                    new(message.Type, message.Sequence, message.Progress), ct)) return;
        }
    }

    private static async Task<T?> ReadEchoAsync<T>(WebSocket socket, CancellationToken ct)
    {
        var buffer = new byte[1024]; var length = 0;
        for (var fragment = 0; fragment < 16 && length < buffer.Length; fragment++)
        {
            var result = await socket.ReceiveAsync(buffer.AsMemory(length), ct);
            if (result.MessageType != WebSocketMessageType.Text) return default;
            length += result.Count;
            if (result.EndOfMessage) return JsonSerializer.Deserialize<T>(buffer.AsSpan(0, length), Json);
        }
        return default;
    }
}
