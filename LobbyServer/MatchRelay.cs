using System.Net.WebSockets;
using System.Threading.Channels;
using CloudberryKingdom.Online;

namespace CloudberryKingdom.LobbyServer;

internal sealed class MatchRelay
{
    private readonly object gate = new();
    private readonly Peer?[] peers = new Peer?[MatchWire.Slots];
    private readonly Queue<byte[]> frames = new();
    private int nextTick;
    private bool ended;

    public async Task RunAsync(WebSocket socket, int slot, int from, Action heartbeat, CancellationToken cancellation)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        var peer = new Peer(stop);
        lock (gate)
        {
            if (ended || peers[slot] != null || from < nextTick - frames.Count || from > nextTick ||
                (slot == 0 && nextTick != 0))
                return;
            if (slot != 0)
                foreach (var frame in frames)
                    if (MatchWire.Sequence(frame) >= from)
                        peer.Send(frame);
            peers[slot] = peer;
        }

        var receive = ReadAsync(socket, slot, heartbeat, stop.Token);
        var send = SendAsync(socket, peer, stop.Token);
        try
        {
            await Task.WhenAny(receive, send).ConfigureAwait(false);
            await stop.CancelAsync().ConfigureAwait(false);
            await Task.WhenAll(receive, send).ConfigureAwait(false);
        }
        finally
        {
            lock (gate)
            {
                peers[slot] = null;
                if (slot == 0)
                {
                    ended = true;
                    foreach (var guest in peers)
                        guest?.Stop.Cancel();
                }
            }
        }
    }

    private async Task ReadAsync(WebSocket socket, int slot, Action heartbeat, CancellationToken cancel)
    {
        int lastInput = -1;
        var lastHeartbeat = System.Diagnostics.Stopwatch.GetTimestamp();
        while (await MatchWire.ReceiveAsync(socket, cancel).ConfigureAwait(false) is { } packet)
        {
            if (System.Diagnostics.Stopwatch.GetElapsedTime(lastHeartbeat) >= TimeSpan.FromSeconds(10))
            {
                heartbeat();
                lastHeartbeat = System.Diagnostics.Stopwatch.GetTimestamp();
            }
            lock (gate)
            {
                if (slot == 0)
                {
                    if (packet[0] != MatchWire.Frame || MatchWire.Sequence(packet) != nextTick)
                        throw new InvalidDataException("Host frame is out of sequence.");
                    nextTick++;
                    frames.Enqueue(packet);
                    if (frames.Count > MatchWire.History)
                        frames.Dequeue();
                    for (int guest = 1; guest < peers.Length; guest++)
                        peers[guest]?.Send(packet);
                }
                else
                {
                    if (packet[0] != MatchWire.Input || MatchWire.Sequence(packet) <= lastInput)
                        throw new InvalidDataException("Guest input is out of sequence.");
                    lastInput = MatchWire.Sequence(packet);
                    MatchWire.AssignSlot(packet, slot);
                    peers[0]?.Send(packet);
                }
            }
        }
    }

    private static async Task SendAsync(WebSocket socket, Peer peer, CancellationToken cancel)
    {
        await foreach (var packet in peer.Outbound.Reader.ReadAllAsync(cancel).ConfigureAwait(false))
            await socket.SendAsync(packet.AsMemory(), WebSocketMessageType.Binary, true, cancel).ConfigureAwait(false);
    }

    private sealed class Peer(CancellationTokenSource stop)
    {
        public CancellationTokenSource Stop { get; } = stop;
        public Channel<byte[]> Outbound { get; } = Channel.CreateBounded<byte[]>(MatchWire.History + 16);

        public void Send(byte[] packet)
        {
            if (!Outbound.Writer.TryWrite(packet))
                Stop.Cancel();
        }
    }
}
