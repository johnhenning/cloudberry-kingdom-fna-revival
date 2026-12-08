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
