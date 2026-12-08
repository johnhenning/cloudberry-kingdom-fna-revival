using System.Security.Cryptography;
using CloudberryKingdom.Online;

namespace CloudberryKingdom.LobbyServer;

internal sealed class LobbyRegistry(TimeProvider clock)
{
    private const int Capacity = 4;
    private const int MaxLobbies = 500;
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(90);

    private readonly object gate = new();
    private readonly Dictionary<Guid, Room> rooms = new();
    private readonly Dictionary<string, Room> codes = new(StringComparer.Ordinal);

    public LobbyMembership Create(CreateLobby request)
    {
        var name = ValidateName(request.Name);
        if (!Enum.IsDefined(request.Visibility))
            throw new LobbyRequestException(400, "Choose public or private visibility.");

        if (request.Mode is { } mode && !Enum.IsDefined(mode))
            throw new LobbyRequestException(400, "Choose Story or Free Play.");

        lock (gate)
        {
            var now = clock.GetUtcNow();
            Prune(now);
            if (rooms.Count >= MaxLobbies)
                throw new LobbyRequestException(503, "The lobby service is full. Try again later.");

            string code;
            do { code = RandomNumberGenerator.GetString(LobbyCode.Alphabet, LobbyCode.Length); }
            while (codes.ContainsKey(code));

            var room = new Room(Guid.NewGuid(), request.Visibility, code, request.Mode);
            var host = new Member(0, name, now);
            room.Members[host.Slot] = host;
            rooms.Add(room.Id, room);
            codes.Add(code, room);
            return Membership(room, host);
        }
    }

    public LobbyListing[] Browse(CoopMode? mode = null)
    {
        lock (gate)
        {
            Prune(clock.GetUtcNow());
            return rooms.Values
                .Where(room => room.Visibility == LobbyVisibility.Public && room.Match is null &&
                    (mode is null || room.Mode == mode))
                .Select(room => new LobbyListing(
                    room.Id, room.Members[0]!.Name, room.Members.Count(member => member is not null), Capacity, room.Mode))
                .Where(listing => listing.PlayerCount < listing.Capacity)
                .Take(100)
                .ToArray();
        }
    }

    public LobbyMembership JoinByCode(JoinByCode request)
    {
        var name = ValidateName(request.Name);
        var code = request.Code?.Trim().ToUpperInvariant();
        if (code is not { Length: LobbyCode.Length } || code.Any(value => !LobbyCode.Alphabet.Contains(value)))
            throw new LobbyRequestException(400, "Enter the six-character lobby code.");

        lock (gate)
        {
            var now = clock.GetUtcNow();
            Prune(now);
            if (!codes.TryGetValue(code, out var room))
                throw MissingRoom();
            return Join(room, name, now, request.Mode);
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
            return Join(room, name, now, request.Mode);
        }
    }

    public LobbyState Read(Guid id, string token, bool? ready = null)
    {
        lock (gate)
        {
            var now = clock.GetUtcNow();
            var (room, member) = RequireMember(id, token, now);
            member.LastSeen = now;
            if (ready.HasValue && room.Match is null)
                member.Ready = ready.Value;
            return Snapshot(room, member);
        }
    }

    public LobbyState Start(Guid id, string token, MatchSetup setup)
    {
        lock (gate)
        {
            var now = clock.GetUtcNow();
            var (room, member) = RequireMember(id, token, now);
            if (member.Slot != 0)
                throw new LobbyRequestException(403, "Only the host can start the game.");
            if (room.Match == setup)
                return Snapshot(room, member);
            if (room.Match is not null)
                throw new LobbyRequestException(409, "That game has already started.");
            var players = room.Members.OfType<Member>().ToArray();
            if (players.Length < 2 || players.Any(player => !player.Ready))
                throw new LobbyRequestException(409, "At least two players must be ready.");
            if (room.Mode == CoopMode.Story ? setup.StoryLevel < 0 || setup.LevelSeed is not null
                : room.Mode != CoopMode.FreePlay || setup.LevelSeed is not { Length: > 0 and <= 2000 })
                throw new LobbyRequestException(400, "Invalid game setup.");

            member.LastSeen = now;
            room.Match = setup;
            return Snapshot(room, member);
        }
    }

    public MatchFrame Exchange(Guid id, string token, FrameExchange input)
    {
        lock (gate)
        {
            var now = clock.GetUtcNow();
            var (room, member) = RequireMember(id, token, now);
            if (room.Match is null)
                throw new LobbyRequestException(409, "That game has not started.");
            if (input.Tick < member.Tick || input.Tick - member.Tick > 1)
                throw new LobbyRequestException(409, "Input frame is out of sequence.");

            if (input.Tick > member.Tick &&
                (!room.Frames.TryGetValue(member.Tick, out var last) || !IsComplete(room, last)))
                throw new LobbyRequestException(409, "The previous input frame is incomplete.");

            member.Tick = input.Tick;
            member.LastSeen = now;
            var oldest = room.Members.OfType<Member>().Min(player => player.Tick);
            while (room.Frames.Count > 0 && room.Frames.First().Key < oldest)
                room.Frames.Remove(room.Frames.First().Key);
            if (!room.Frames.TryGetValue(input.Tick, out var frame))
            {
                frame = new MatchInput?[Capacity];
                room.Frames.Add(input.Tick, frame);
            }
            frame[member.Slot] ??= input.Input;
            return new MatchFrame(IsComplete(room, frame)
                ? frame.Select(value => value.GetValueOrDefault()).ToArray()
                : null);
        }
    }

    private static bool IsComplete(Room room, MatchInput?[] frame)
    {
        for (var slot = 0; slot < Capacity; slot++)
            if (room.Members[slot] is not null && !frame[slot].HasValue)
                return false;
        return true;
    }

    public void Leave(Guid id, string token)
    {
        lock (gate)
        {
            var (room, member) = RequireMember(id, token, clock.GetUtcNow());
            if (member.Slot == 0 || room.Match is not null)
                Remove(room);
            else
                room.Members[member.Slot] = null;
        }
    }

    private static string ValidateName(string? name)
    {
        var clean = name?.Trim();
        if (!LobbyName.IsValid(clean))
            throw new LobbyRequestException(400, "Use 1 to 24 letters, digits, spaces, hyphens, or underscores for your name.");
        return clean!;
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

    private static LobbyMembership Join(Room room, string name, DateTimeOffset now, CoopMode? mode)
    {
        if (mode != room.Mode)
            throw new LobbyRequestException(409, "This lobby is for a different game mode.");
        if (room.Match is not null)
            throw new LobbyRequestException(409, "That game has already started.");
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
        room.Members.OfType<Member>().Select(player => new LobbyPlayer(player.Slot, player.Name, player.Ready)).ToArray(),
        room.Mode, room.Match);

    private void Prune(DateTimeOffset now)
    {
        foreach (var room in rooms.Values)
        {
            if (now - room.Members[0]!.LastSeen >= IdleTimeout ||
                (room.Match is not null && room.Members.OfType<Member>().Any(player => now - player.LastSeen >= IdleTimeout)))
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

    private sealed class Room(Guid id, LobbyVisibility visibility, string code, CoopMode? mode)
    {
        public CoopMode? Mode { get; } = mode;
        public MatchSetup? Match { get; set; }
        public SortedDictionary<int, MatchInput?[]> Frames { get; } = new();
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
        public int Tick { get; set; }
        public DateTimeOffset LastSeen { get; set; } = lastSeen;
    }
}

internal sealed class LobbyRequestException(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}
