using System.Security.Cryptography;
using CloudberryKingdom.Online;

namespace CloudberryKingdom.LobbyServer;

internal sealed class LobbyRegistry(TimeProvider clock)
{
    private const int Capacity = 4;
    private const int MaxLobbies = 500;
    private const int CodeLength = 6;
    private const string CodeAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(90);

    private readonly object gate = new();
    private readonly Dictionary<Guid, Room> rooms = new();
    private readonly Dictionary<string, Room> codes = new(StringComparer.Ordinal);

    public LobbyMembership Create(CreateLobby request)
    {
        var name = ValidateName(request.Name);
        if (!Enum.IsDefined(request.Visibility))
            throw new LobbyRequestException(400, "Choose public or private visibility.");

        lock (gate)
        {
            var now = clock.GetUtcNow();
            Prune(now);
            if (rooms.Count >= MaxLobbies)
                throw new LobbyRequestException(503, "The lobby service is full. Try again later.");

            string code;
            do { code = RandomNumberGenerator.GetString(CodeAlphabet, CodeLength); }
            while (codes.ContainsKey(code));

            var room = new Room(Guid.NewGuid(), request.Visibility, code);
            var host = new Member(0, name, now);
            room.Members[host.Slot] = host;
            rooms.Add(room.Id, room);
            codes.Add(code, room);
            return Membership(room, host);
        }
    }

    public LobbyListing[] Browse()
    {
        lock (gate)
        {
            Prune(clock.GetUtcNow());
            return rooms.Values
                .Where(room => room.Visibility == LobbyVisibility.Public)
                .Select(room => new LobbyListing(
                    room.Id, room.Members[0]!.Name, room.Members.Count(member => member is not null), Capacity))
                .Where(listing => listing.PlayerCount < listing.Capacity)
                .Take(100)
                .ToArray();
        }
    }

    public LobbyMembership JoinByCode(JoinByCode request)
    {
        var name = ValidateName(request.Name);
        var code = request.Code?.Trim().ToUpperInvariant();
        if (code is not { Length: CodeLength } || code.Any(value => !CodeAlphabet.Contains(value)))
            throw new LobbyRequestException(400, "Enter the six-character lobby code.");

        lock (gate)
        {
            var now = clock.GetUtcNow();
            Prune(now);
            if (!codes.TryGetValue(code, out var room))
                throw MissingRoom();
            return Join(room, name, now);
        }
    }

    public LobbyMembership JoinPublic(Guid id, JoinPublicLobby request)
    {
        var name = ValidateName(request.Name);
        lock (gate)
        {
            var now = clock.GetUtcNow();
            Prune(now);
            if (!rooms.TryGetValue(id, out var room) || room.Visibility != LobbyVisibility.Public)
                throw MissingRoom();
            return Join(room, name, now);
        }
    }

    public LobbyState Read(Guid id, string token, bool? ready = null)
    {
        lock (gate)
        {
            var now = clock.GetUtcNow();
            var (room, member) = RequireMember(id, token, now);
            member.LastSeen = now;
            if (ready.HasValue)
                member.Ready = ready.Value;
            return Snapshot(room, member);
        }
    }

    public void Leave(Guid id, string token)
    {
        lock (gate)
        {
            var (room, member) = RequireMember(id, token, clock.GetUtcNow());
            if (member.Slot == 0)
                Remove(room);
            else
                room.Members[member.Slot] = null;
        }
    }

    private static string ValidateName(string? name)
    {
        var clean = name?.Trim();
        if (clean is not { Length: >= 1 and <= 24 }
            || clean.Any(value => !char.IsAsciiLetterOrDigit(value) && value is not (' ' or '-' or '_')))
            throw new LobbyRequestException(400, "Use 1 to 24 letters, digits, spaces, hyphens, or underscores for your name.");
        return clean;
    }

    private static LobbyRequestException MissingRoom() => new(404, "That lobby is no longer available.");

    private (Room Room, Member Member) RequireMember(Guid id, string token, DateTimeOffset now)
    {
        Prune(now);
        if (!rooms.TryGetValue(id, out var room))
            throw MissingRoom();
        var member = Array.Find(room.Members, candidate => candidate?.Token == token);
        return member is null
            ? throw new LobbyRequestException(403, "That lobby membership is no longer valid.")
            : (room, member);
    }

    private static LobbyMembership Join(Room room, string name, DateTimeOffset now)
    {
        var slot = Array.FindIndex(room.Members, member => member is null);
        if (slot == -1)
            throw new LobbyRequestException(409, "That lobby is full.");
        var member = new Member(slot, name, now);
        room.Members[slot] = member;
        return Membership(room, member);
    }

    private static LobbyMembership Membership(Room room, Member member) =>
        new(member.Token, member.Slot, Snapshot(room, member));

    private static LobbyState Snapshot(Room room, Member member) => new(
        room.Id, room.Visibility, member.Slot == 0 ? room.Code : null, Capacity,
        room.Members.OfType<Member>().Select(player => new LobbyPlayer(player.Slot, player.Name, player.Ready)).ToArray());

    private void Prune(DateTimeOffset now)
    {
        foreach (var room in rooms.Values)
        {
            if (now - room.Members[0]!.LastSeen >= IdleTimeout)
            {
                Remove(room);
                continue;
            }
            for (var slot = 1; slot < room.Members.Length; slot++)
                if (room.Members[slot] is { } guest && now - guest.LastSeen >= IdleTimeout)
                    room.Members[slot] = null;
        }
    }

    private void Remove(Room room)
    {
        rooms.Remove(room.Id);
        codes.Remove(room.Code);
    }

    private sealed class Room(Guid id, LobbyVisibility visibility, string code)
    {
        public Guid Id { get; } = id;
        public LobbyVisibility Visibility { get; } = visibility;
        public string Code { get; } = code;
        public Member?[] Members { get; } = new Member?[Capacity];
    }

    private sealed class Member(int slot, string name, DateTimeOffset lastSeen)
    {
        public int Slot { get; } = slot;
        public string Name { get; } = name;
        public string Token { get; } = RandomNumberGenerator.GetHexString(64);
        public bool Ready { get; set; }
        public DateTimeOffset LastSeen { get; set; } = lastSeen;
    }
}

internal sealed class LobbyRequestException(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}
