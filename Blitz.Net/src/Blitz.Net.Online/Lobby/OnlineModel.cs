using Blitz.Net.Networking;

namespace Blitz.Net.Online;

/// <summary>Lifecycle of a lobby.</summary>
public enum LobbyState : byte
{
    /// <summary>Accepting players.</summary>
    Open = 0,
    /// <summary>The host started the game; the lobby is hidden from searches.</summary>
    InGame = 1,
}

/// <summary>A member of a lobby as every member sees it.</summary>
public sealed record LobbyMember(uint SessionId, string Name, bool Ready, int Rating);

/// <summary>Full lobby snapshot, sent to members whenever anything changes.</summary>
public sealed record LobbyInfo(
    uint Id, string Name, string GameMode, string Region, int MaxPlayers, bool IsPublic, LobbyState State,
    uint HostSessionId, IReadOnlyList<LobbyMember> Members, IReadOnlyDictionary<string, string> Data)
{
    /// <summary>Open slots.</summary>
    public int FreeSlots => MaxPlayers - Members.Count;

    /// <summary>The host member.</summary>
    public LobbyMember? Host => Members.FirstOrDefault(m => m.SessionId == HostSessionId);
}

/// <summary>One row of a lobby search.</summary>
public sealed record LobbySummary(uint Id, string Name, string GameMode, string Region, int Players, int MaxPlayers,
    string HostName, IReadOnlyDictionary<string, string> Data)
{
    /// <summary>Open slots.</summary>
    public int FreeSlots => MaxPlayers - Players;
}

/// <summary>Options for <see cref="OnlineClient.CreateLobby"/>.</summary>
public sealed class LobbyCreateOptions
{
    public string Name { get; init; } = "Lobby";
    public string GameMode { get; init; } = "default";
    public string Region { get; init; } = "";
    public int MaxPlayers { get; init; } = 4;
    /// <summary>Private lobbies never show up in searches; join them by id.</summary>
    public bool IsPublic { get; init; } = true;
    /// <summary>Custom searchable key/value pairs (map, difficulty, version...).</summary>
    public Dictionary<string, string> Data { get; init; } = [];
}

/// <summary>Search filter for <see cref="OnlineClient.ListLobbies"/>. Empty strings mean "any".</summary>
public sealed class LobbyFilter
{
    public string GameMode { get; init; } = "";
    public string Region { get; init; } = "";
    /// <summary>Only lobbies with at least this many open slots.</summary>
    public int MinFreeSlots { get; init; } = 1;
    /// <summary>Every pair must match exactly.</summary>
    public Dictionary<string, string> Data { get; init; } = [];
    /// <summary>Text that must appear in the lobby name (case-insensitive).</summary>
    public string NameContains { get; init; } = "";
    public int Offset { get; init; }
    /// <summary>Maximum results (the server also caps by message size).</summary>
    public int MaxResults { get; init; } = 20;

    /// <summary>True when a lobby with these properties passes the filter (used by the server).</summary>
    public bool Matches(string name, string gameMode, string region, int freeSlots, IReadOnlyDictionary<string, string> data)
    {
        if (GameMode.Length > 0 && !string.Equals(GameMode, gameMode, StringComparison.OrdinalIgnoreCase)) return false;
        if (Region.Length > 0 && !string.Equals(Region, region, StringComparison.OrdinalIgnoreCase)) return false;
        if (freeSlots < MinFreeSlots) return false;
        if (NameContains.Length > 0 && !name.Contains(NameContains, StringComparison.OrdinalIgnoreCase)) return false;
        foreach (var (k, v) in Data)
            if (!data.TryGetValue(k, out var actual) || actual != v) return false;
        return true;
    }
}

/// <summary>How a started match connects.</summary>
public enum MatchTopology : byte
{
    /// <summary>Peers connect to each other (punch-through, relay fallback).</summary>
    PeerToPeer = 0,
    /// <summary>Everyone connects to a dedicated server.</summary>
    DedicatedServer = 1,
}

/// <summary>One other participant of a started match.</summary>
public sealed class MatchPeer
{
    internal MatchPeer(int slot, uint sessionId, string name, int rating, PeerIntroduction introduction)
    {
        Slot = slot; SessionId = sessionId; Name = name; Rating = rating; Introduction = introduction;
    }

    /// <summary>Player index (0 = lobby host at start time).</summary>
    public int Slot { get; }
    public uint SessionId { get; }
    public string Name { get; }
    public int Rating { get; }
    public PeerIntroduction Introduction { get; }

    /// <summary>The NAT link to this peer (set by <see cref="OnlineClient"/> when it starts punching).</summary>
    public PeerLink? Link { get; internal set; }

    /// <summary>Address to use with game layers: the link's virtual address.</summary>
    public NetAddress Address => Link?.Address ?? NetAddress.None;
}

/// <summary>A match handed out by the master server (from a lobby start or a quick-match).</summary>
public sealed class MatchInfo
{
    internal MatchInfo(uint matchId, uint lobbyId, int localSlot, MatchTopology topology, string gameMode,
        IReadOnlyList<MatchPeer> peers, WireEndpoint dedicatedEndpoint, string dedicatedHost, int dedicatedPort, bool fromQuickMatch)
    {
        MatchId = matchId; LobbyId = lobbyId; LocalSlot = localSlot; Topology = topology; GameMode = gameMode;
        Peers = peers; DedicatedEndpoint = dedicatedEndpoint; DedicatedHost = dedicatedHost; DedicatedPort = dedicatedPort;
        FromQuickMatch = fromQuickMatch;
    }

    public uint MatchId { get; }
    public uint LobbyId { get; }
    /// <summary>This client's player index.</summary>
    public int LocalSlot { get; }
    public MatchTopology Topology { get; }
    public string GameMode { get; }
    /// <summary>The other participants (peer-to-peer topology).</summary>
    public IReadOnlyList<MatchPeer> Peers { get; }
    /// <summary>Dedicated server endpoint (dedicated topology), if given as an address.</summary>
    public WireEndpoint DedicatedEndpoint { get; }
    /// <summary>Dedicated server host name (dedicated topology), if given as a name.</summary>
    public string DedicatedHost { get; }
    public int DedicatedPort { get; }
    public bool FromQuickMatch { get; }

    /// <summary>Total players including us.</summary>
    public int PlayerCount => Peers.Count + 1;

    /// <summary>True when every peer link is direct or relayed (always true for dedicated matches).</summary>
    public bool AllLinksReady => Peers.All(p => p.Link is { IsReady: true });
}

/// <summary>Error codes sent by the master server.</summary>
public enum OnlineError : byte
{
    None = 0,
    LobbyNotFound = 1,
    LobbyFull = 2,
    NotInLobby = 3,
    NotHost = 4,
    NotAllReady = 5,
    AlreadyInLobby = 6,
    InvalidRequest = 7,
    LobbyInGame = 8,
    TooFewPlayers = 9,
    NotInMatch = 10,
}

/// <summary>Quick-match progress.</summary>
public readonly record struct QuickMatchStatus(bool Searching, int Rating, int Window, double WaitedSeconds, int QueueSize);
