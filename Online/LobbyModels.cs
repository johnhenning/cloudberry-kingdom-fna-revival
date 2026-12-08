namespace CloudberryKingdom.Online;

public enum LobbyVisibility { Private, Public }

public static class LobbyCode
{
    public const int Length = 6;
    public const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
}

public sealed record CreateLobby(string Name, LobbyVisibility Visibility);

public sealed record JoinByCode(string Name, string Code);

public sealed record JoinPublicLobby(string Name);

public sealed record SetLobbyReady(bool Ready);

public sealed record LobbyPlayer(int Slot, string Name, bool Ready);

public sealed record LobbyListing(Guid Id, string HostName, int PlayerCount, int Capacity);

public sealed record LobbyState(
    Guid Id,
    LobbyVisibility Visibility,
    string? JoinCode,
    int Capacity,
    LobbyPlayer[] Players);

public sealed record LobbyMembership(string Token, int Slot, LobbyState Lobby)
{
    public bool IsHost => Slot == 0;
}

public sealed record LobbyError(string Message);
