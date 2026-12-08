using CloudberryKingdom.Online;

var addresses = new (string? Input, string? Expected)[]
{
    (null, "http://127.0.0.1:5050/"),
    ("  ", "http://127.0.0.1:5050/"),
    ("192.168.1.50", "http://192.168.1.50:5050/"),
    ("  \"192.168.1.50:5051\" ", "http://192.168.1.50:5051/"),
    ("host.local:80", "http://host.local/"),
    ("::1", "http://[::1]:5050/"),
    ("[::1]:5051", "http://[::1]:5051/"),
    ("https://relay.example.com/game", "https://relay.example.com/game/"),
    ("http://127.0.0.1:5050;http://192.168.1.50:5050", null),
    ("http://0.0.0.0:5050", null),
    ("http://[::]:5050", null),
    ("ftp://host.local", null),
    ("http://user@host.local", null),
    ("<host-LAN-IP>:5050", null),
    ("host.local:0", null),
    ("http://host.local?port=5050", null),
};
foreach (var (input, expected) in addresses)
{
    bool success = LobbyClient.TryParseAddress(input, out var address);
    if (success != (expected != null) || address?.AbsoluteUri != expected)
        throw new InvalidOperationException($"Expected {expected ?? "<invalid>"} for {input}, got {address}.");
}

if (!LobbyClient.TryParseAddress(args.Single(), out var baseAddress))
    throw new InvalidOperationException("The live test service address did not parse.");
using var http = new HttpClient { BaseAddress = baseAddress, Timeout = TimeSpan.FromSeconds(5) };
var client = new LobbyClient(http);
var lobby = await client.HostAsync("Address check", LobbyVisibility.Public, CancellationToken.None);
try
{
    var listings = await client.BrowseAsync(CancellationToken.None);
    if (!listings.Any(listing => listing.Id == lobby.Lobby.Id))
        throw new InvalidOperationException("The client failed to browse the live lobby service.");
}
finally
{
    await client.LeaveAsync(lobby, CancellationToken.None);
}

using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
var stop = deadline.Token;
var owner = await client.HostAsync("Stream host", LobbyVisibility.Private, stop, CoopMode.Story);
var guest = await client.JoinByCodeAsync("Stream guest", owner.Lobby.JoinCode!, stop, CoopMode.Story);
await client.SetReadyAsync(owner, true, stop);
await client.SetReadyAsync(guest, true, stop);
await client.StartAsync(owner, new MatchSetup(0, null, Protocol: MatchWire.Version), stop);

var hostStream = new MatchStream(baseAddress, owner, stop);
var hostFrame = new MatchFrame([new MatchInput(-100, 200, 1), default, default, default], 3);
if (!hostStream.Send(MatchWire.EncodeFrame(0, hostFrame)))
    throw new InvalidOperationException("Host frame was not queued.");
var guestStream = new MatchStream(baseAddress, guest, stop);
var packet = await ReceiveAsync(guestStream, stop);
if (packet[0] != MatchWire.Frame || MatchWire.Sequence(packet) != 0 ||
    !MatchWire.ReadFrame(packet).Inputs.SequenceEqual(hostFrame.Inputs))
    throw new InvalidOperationException("Guest did not receive the canonical starting frame.");

var guestInput = new MatchInput(120, -300, 7);
guestStream.Send(MatchWire.EncodeInput(0, guestInput));
packet = await ReceiveAsync(hostStream, stop);
if (packet[0] != MatchWire.Input || MatchWire.Slot(packet) != 1 || MatchWire.ReadInput(packet) != guestInput)
    throw new InvalidOperationException("Guest input did not arrive with its authenticated slot.");

guestStream.Send(MatchWire.EncodeFrame(1, hostFrame));
await Task.WhenAny(guestStream.Completion, Task.Delay(Timeout.Infinite, stop));
stop.ThrowIfCancellationRequested();
_ = guestStream.Completion.Exception;
if (!hostStream.Send(MatchWire.EncodeFrame(1, hostFrame)) || hostStream.Completion.IsCompleted)
    throw new InvalidOperationException("Rejecting a guest frame interrupted the host.");
await client.LeaveAsync(owner, stop);

static async Task<byte[]> ReceiveAsync(MatchStream stream, CancellationToken stop)
{
    byte[]? packet;
    while (!stream.Receive(out packet))
    {
        if (stream.Completion.IsCompleted)
            await stream.Completion;
        await Task.Delay(5, stop);
    }
    return packet!;
}
