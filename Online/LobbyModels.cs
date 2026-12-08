namespace CloudberryKingdom.Online;

public enum LobbyVisibility { Private, Public }

public static class LobbyCode
{
    public const int Length = 6;
    public const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
}

public sealed record CreateLobby(string Name, LobbyVisibility Visibility, CoopMode? Mode = null);

public sealed record JoinByCode(string Name, string Code, CoopMode? Mode = null);

public sealed record JoinPublicLobby(string Name, CoopMode? Mode = null);

public sealed record SetLobbyReady(bool Ready);

public sealed record LobbyPlayer(int Slot, string Name, bool Ready);

public sealed record LobbyListing(Guid Id, string HostName, int PlayerCount, int Capacity, CoopMode? Mode = null);

public sealed record LobbyState(
    Guid Id,
    LobbyVisibility Visibility,
    string? JoinCode,
    int Capacity,
    LobbyPlayer[] Players,
    CoopMode? Mode = null,
    MatchSetup? Match = null);

public sealed record LobbyMembership(string Token, int Slot, LobbyState Lobby)
{
    public bool IsHost => Slot == 0;
}

public sealed record LobbyError(string Message);

public enum CoopMode { Story = 1, FreePlay = 2 }

public static class LobbyName
{
    public const int MaxLength = 24;
    public const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789 -_";

    public static bool IsValid(string? name) =>
        name is { Length: >= 1 and <= MaxLength } &&
        name.All(value => char.IsAsciiLetterOrDigit(value) || value is ' ' or '-' or '_');
}

public sealed record MatchSetup(int StoryLevel, string? LevelSeed, int Difficulty = 0, bool MaxLength = false, int Protocol = 0);

public readonly record struct MatchInput(short X, short Y, byte Buttons);

public sealed record FrameExchange(int Tick, MatchInput Input);

public sealed record MatchFrame(MatchInput[] Inputs, int ActiveSlots, uint PreviousStateChecksum = 0);

public sealed record FrameBatch(MatchFrame[] Frames);
