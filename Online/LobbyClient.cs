using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Diagnostics.CodeAnalysis;
using System.Net.Sockets;

namespace CloudberryKingdom.Online;

public sealed class LobbyClient(HttpClient http)
{
    private const string Lobbies = "api/v1/lobbies";
    private const int DefaultPort = 5050;

    public static bool TryParseAddress(string? value, [NotNullWhen(true)] out Uri? address)
    {
        address = null;
        string input = value?.Trim() ?? string.Empty;
        if (input.Length >= 2 &&
            (input[0] == '"' && input[^1] == '"' || input[0] == '\'' && input[^1] == '\''))
            input = input[1..^1].Trim();
        if (input.Length == 0)
            input = "127.0.0.1";
        if (input.Any(char.IsWhiteSpace) || input.IndexOfAny([';', '\\', '?', '#']) >= 0)
            return false;

        bool addDefaultPort = false;
        if (!input.Contains("://", StringComparison.Ordinal))
        {
            if (!input.StartsWith('[') && IPAddress.TryParse(input, out var ip) && ip.AddressFamily == AddressFamily.InterNetworkV6)
                input = $"[{input}]";
            string authority = input.Split('/', 2)[0];
            addDefaultPort = authority.LastIndexOf(':') <= authority.LastIndexOf(']');
            input = $"http://{input}";
        }

        if (!Uri.TryCreate(input, UriKind.Absolute, out var parsed) ||
            parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps ||
            parsed.HostNameType is not (UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6) ||
            parsed.UserInfo.Length != 0 ||
            parsed.Host is "0.0.0.0" or "[::]" ||
            parsed.Port == 0)
            return false;

        var builder = new UriBuilder(parsed) { Path = parsed.AbsolutePath.TrimEnd('/') + "/" };
        if (addDefaultPort)
            builder.Port = DefaultPort;
        address = builder.Uri;
        return true;
    }

    public Task<LobbyMembership> HostAsync(string name, LobbyVisibility visibility, CancellationToken cancellationToken, CoopMode? mode = null) =>
        ReadAsync<LobbyMembership>(HttpMethod.Post, Lobbies, new CreateLobby(name, visibility, mode), null, cancellationToken);

    public Task<LobbyListing[]> BrowseAsync(CancellationToken cancellationToken, CoopMode? mode = null) =>
        ReadAsync<LobbyListing[]>(HttpMethod.Get, mode is null ? Lobbies : $"{Lobbies}?mode={mode}", null, null, cancellationToken);

    public Task<LobbyMembership> JoinByCodeAsync(string name, string code, CancellationToken cancellationToken, CoopMode? mode = null) =>
        ReadAsync<LobbyMembership>(HttpMethod.Post, $"{Lobbies}/join", new JoinByCode(name, code, mode), null, cancellationToken);

    public Task<LobbyMembership> JoinPublicAsync(string name, Guid id, CancellationToken cancellationToken, CoopMode? mode = null) =>
        ReadAsync<LobbyMembership>(HttpMethod.Post, $"{Lobbies}/{id}/join", new JoinPublicLobby(name, mode), null, cancellationToken);

    public Task<LobbyState> RefreshAsync(LobbyMembership member, CancellationToken cancellationToken) =>
        ReadAsync<LobbyState>(HttpMethod.Get, $"{Lobbies}/{member.Lobby.Id}", null, member.Token, cancellationToken);

    public Task<LobbyState> SetReadyAsync(LobbyMembership member, bool ready, CancellationToken cancellationToken) =>
        ReadAsync<LobbyState>(HttpMethod.Put, $"{Lobbies}/{member.Lobby.Id}/ready", new SetLobbyReady(ready), member.Token, cancellationToken);

    public Task<LobbyState> StartAsync(LobbyMembership member, MatchSetup setup, CancellationToken cancellationToken) =>
        ReadAsync<LobbyState>(HttpMethod.Post, $"{Lobbies}/{member.Lobby.Id}/match", setup, member.Token, cancellationToken);

    public Task<FrameBatch> ExchangeAsync(LobbyMembership member, FrameExchange frame, CancellationToken cancellationToken) =>
        ReadAsync<FrameBatch>(HttpMethod.Put, $"{Lobbies}/{member.Lobby.Id}/frames", frame, member.Token, cancellationToken);

    public async Task LeaveAsync(LobbyMembership member, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(
            HttpMethod.Delete, $"{Lobbies}/{member.Lobby.Id}/membership", null, member.Token, cancellationToken);
    }

    private async Task<T> ReadAsync<T>(
        HttpMethod method, string path, object? body, string? token, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(method, path, body, token, cancellationToken);
        return await response.Content.ReadFromJsonAsync<T>(cancellationToken: cancellationToken)
            ?? throw new LobbyServiceException(response.StatusCode, "The lobby service returned an empty response.");
    }

    private async Task<HttpResponseMessage> SendAsync(
        HttpMethod method, string path, object? body, string? token, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
            request.Content = JsonContent.Create(body, body.GetType());
        if (token is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var response = await http.SendAsync(request, cancellationToken);
        if (response.IsSuccessStatusCode)
            return response;

        using (response)
        {
            var error = response.Content.Headers.ContentType?.MediaType == "application/json"
                ? await response.Content.ReadFromJsonAsync<LobbyError>(cancellationToken: cancellationToken)
                : null;
            throw new LobbyServiceException(
                response.StatusCode, error?.Message ?? "The lobby service could not complete the request.");
        }
    }
}

public sealed class LobbyServiceException(HttpStatusCode statusCode, string message) : Exception(message)
{
    public HttpStatusCode StatusCode { get; } = statusCode;
}
