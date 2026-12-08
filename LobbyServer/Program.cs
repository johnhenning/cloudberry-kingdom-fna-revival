using System.Net.Http.Headers;
using System.Threading.RateLimiting;
using CloudberryKingdom.LobbyServer;
using CloudberryKingdom.Online;
using Microsoft.AspNetCore.RateLimiting;

var builder = WebApplication.CreateBuilder(args);
// A match exchanges input every simulation step. Keep the console readable.
builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<LobbyRegistry>();
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 4096);
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (context, cancellationToken) =>
        await context.HttpContext.Response.WriteAsJsonAsync(
            new LobbyError("Too many lobby attempts. Try again in a minute."), cancellationToken);
    options.AddPolicy("join", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? string.Empty,
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 30,
            Window = TimeSpan.FromMinutes(1),
        }));
});

var app = builder.Build();
app.UseRateLimiter();
app.UseWebSockets();
var lobbies = app.MapGroup("/api/v1/lobbies")
    .AddEndpointFilter(async (context, next) =>
    {
        context.HttpContext.Response.Headers.CacheControl = "no-store";
        try
        {
            return await next(context);
        }
        catch (LobbyRequestException error)
        {
            return Results.Json(new LobbyError(error.Message), statusCode: error.Status);
        }
    });

lobbies.MapGet("", (CoopMode? mode, LobbyRegistry registry) => registry.Browse(mode));
lobbies.MapPost("", (CreateLobby request, LobbyRegistry registry) => registry.Create(request))
    .RequireRateLimiting("join");
lobbies.MapPost("/join", (JoinByCode request, LobbyRegistry registry) => registry.JoinByCode(request))
    .RequireRateLimiting("join");
lobbies.MapPost("/{id:guid}/join", (Guid id, JoinPublicLobby request, LobbyRegistry registry) =>
    registry.JoinPublic(id, request))
    .RequireRateLimiting("join");
lobbies.MapGet("/{id:guid}", (Guid id, HttpRequest request, LobbyRegistry registry) =>
    registry.Read(id, GetToken(request)));
lobbies.MapPut("/{id:guid}/ready", (Guid id, HttpRequest request, SetLobbyReady ready, LobbyRegistry registry) =>
    registry.Read(id, GetToken(request), ready.Ready));
lobbies.MapPost("/{id:guid}/match", (Guid id, HttpRequest request, MatchSetup setup, LobbyRegistry registry) =>
    registry.Start(id, GetToken(request), setup));
lobbies.MapPut("/{id:guid}/frames", (Guid id, HttpRequest request, FrameExchange input, LobbyRegistry registry) =>
    registry.Exchange(id, GetToken(request), input));
lobbies.MapGet("/{id:guid}/stream/v1", async (Guid id, int from, HttpContext context,
    LobbyRegistry registry, ILogger<MatchRelay> logger) =>
{
    if (!context.WebSockets.IsWebSocketRequest || from < 0)
        return Results.BadRequest();
    var token = GetToken(context.Request);
    var (relay, slot) = registry.GetRelay(id, token);
    using var socket = await context.WebSockets.AcceptWebSocketAsync();
    try
    {
        await relay.RunAsync(socket, slot, from, () => registry.Read(id, token), context.RequestAborted);
    }
    catch (Exception error) when (error is OperationCanceledException
        or System.Net.WebSockets.WebSocketException or InvalidDataException)
    {
        logger.LogDebug(error, "Gameplay stream closed for lobby {LobbyId} slot {Slot}", id, slot);
    }
    return Results.Empty;
});
lobbies.MapDelete("/{id:guid}/membership", (Guid id, HttpRequest request, LobbyRegistry registry) =>
{
    registry.Leave(id, GetToken(request));
    return Results.NoContent();
});

app.Run();

static string GetToken(HttpRequest request)
{
    if (AuthenticationHeaderValue.TryParse(request.Headers.Authorization.ToString(), out var header)
        && header.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase)
        && header.Parameter is { Length: 64 } token)
        return token;

    throw new LobbyRequestException(401, "A lobby membership is required.");
}
