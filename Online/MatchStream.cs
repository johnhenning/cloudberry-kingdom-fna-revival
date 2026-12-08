using System.Net.WebSockets;
using System.Threading.Channels;

namespace CloudberryKingdom.Online;

public sealed class MatchStream
{
    private readonly Channel<byte[]> outbound = Channel.CreateBounded<byte[]>(128);
    private readonly Channel<byte[]> inbound = Channel.CreateBounded<byte[]>(MatchWire.History + 16);
    private long sentBytes;
    private long receivedBytes;
    public long SentBytes => Interlocked.Read(ref sentBytes);
    public long ReceivedBytes => Interlocked.Read(ref receivedBytes);
    public Task Completion { get; }

    public MatchStream(Uri service, LobbyMembership membership, CancellationToken cancellation)
    {
        var url = new UriBuilder(new Uri(service, $"api/v1/lobbies/{membership.Lobby.Id}/stream/v1?from=0"))
        {
            Scheme = service.Scheme == Uri.UriSchemeHttps ? "wss" : "ws"
        };
        Completion = RunAsync(url.Uri, membership.Token, cancellation);
    }

    public bool Send(byte[] packet) => outbound.Writer.TryWrite(packet);
    public bool Receive(out byte[]? packet) => inbound.Reader.TryRead(out packet);

    private async Task RunAsync(Uri address, string token, CancellationToken cancellation)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Authorization", "Bearer " + token);
        var connect = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        using (connect)
        {
            connect.CancelAfter(TimeSpan.FromSeconds(4));
            await socket.ConnectAsync(address, connect.Token).ConfigureAwait(false);
        }
        var send = SendAsync(socket, stop.Token);
        var receive = ReadAsync(socket, stop.Token);
        await Task.WhenAny(send, receive).ConfigureAwait(false);
        await stop.CancelAsync().ConfigureAwait(false);
        await Task.WhenAll(send, receive).ConfigureAwait(false);
    }

    private async Task SendAsync(ClientWebSocket socket, CancellationToken stop)
    {
        await foreach (var packet in outbound.Reader.ReadAllAsync(stop).ConfigureAwait(false))
        {
            await socket.SendAsync(packet.AsMemory(), WebSocketMessageType.Binary, true, stop).ConfigureAwait(false);
            Interlocked.Add(ref sentBytes, packet.Length);
        }
    }

    private async Task ReadAsync(ClientWebSocket socket, CancellationToken stop)
    {
        while (await MatchWire.ReceiveAsync(socket, stop).ConfigureAwait(false) is { } packet)
        {
            Interlocked.Add(ref receivedBytes, packet.Length);
            if (!inbound.Writer.TryWrite(packet))
                throw new InvalidDataException("Client cannot keep up with the match stream.");
        }
    }
}
