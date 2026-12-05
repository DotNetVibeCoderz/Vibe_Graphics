using Blitz.Net.Networking;

namespace Blitz.Net.Online;

/// <summary>
/// Message ids and shared encoders of the lobby protocol. Every message is one reliable-ordered
/// <see cref="NetConnection"/> message: a type byte followed by <see cref="BitWriter"/> fields (varints, strings).
/// </summary>
internal static class OnlineProtocol
{
    public const ushort NetProtocolId = 0xB10B;
    public const byte Version = 1;

    // client -> server
    public const byte Hello = 1, Heartbeat = 2, CreateLobby = 3, ListLobbies = 4, JoinLobby = 5, LeaveLobby = 6,
        Chat = 7, SetReady = 8, StartGame = 9, QuickMatch = 10, CancelQuickMatch = 11, ReportResult = 12, SetLobbyData = 13;

    // server -> client
    public const byte Welcome = 64, HeartbeatAck = 65, LobbyList = 66, LobbyUpdate = 67, LobbyLeft = 68, ChatMessage = 69,
        GameStarting = 70, QuickMatchUpdate = 71, Error = 72, RatingUpdate = 73;

    public const int MaxName = 32, MaxText = 200, MaxKey = 32, MaxValue = 64, MaxPairs = 16, MaxPlayers = 16;

    public static string Clamp(string? s, int max) => string.IsNullOrEmpty(s) ? "" : s.Length <= max ? s : s[..max];

    public static void WriteData(ref BitWriter w, IReadOnlyDictionary<string, string> data)
    {
        int n = Math.Min(MaxPairs, data.Count);
        w.WriteVarUInt((ulong)n);
        foreach (var (k, v) in data)
        {
            if (n-- == 0) break;
            w.WriteString(Clamp(k, MaxKey));
            w.WriteString(Clamp(v, MaxValue));
        }
    }

    public static Dictionary<string, string> ReadData(ref BitReader r)
    {
        var d = new Dictionary<string, string>();
        ulong n = r.ReadVarUInt();
        if (n > MaxPairs) return d; // garbage: callers validate the rest
        for (ulong i = 0; i < n && !r.Overflowed; i++)
        {
            var k = Clamp(r.ReadString(), MaxKey);
            var v = Clamp(r.ReadString(), MaxValue);
            d[k] = v;
        }
        return d;
    }

    public static void WriteIntroduction(ref BitWriter w, in PeerIntroduction p)
    {
        w.WriteUInt32(p.RelayId);
        w.WriteUInt64(p.PunchToken);
        p.Public.Write(ref w);
        p.Private.Write(ref w);
        w.WriteByte(p.Side);
    }

    public static PeerIntroduction ReadIntroduction(ref BitReader r)
    {
        uint relay = r.ReadUInt32();
        ulong token = r.ReadUInt64();
        var pub = WireEndpoint.Read(ref r);
        var priv = WireEndpoint.Read(ref r);
        byte side = r.ReadByte();
        return new PeerIntroduction(relay, token, pub, priv, side);
    }

    public static void WriteLobby(ref BitWriter w, LobbyInfo l)
    {
        w.WriteVarUInt(l.Id);
        w.WriteString(l.Name);
        w.WriteString(l.GameMode);
        w.WriteString(l.Region);
        w.WriteByte((byte)l.MaxPlayers);
        w.WriteBool(l.IsPublic);
        w.WriteByte((byte)l.State);
        w.WriteVarUInt(l.HostSessionId);
        w.WriteVarUInt((ulong)l.Members.Count);
        foreach (var m in l.Members)
        {
            w.WriteVarUInt(m.SessionId);
            w.WriteString(m.Name);
            w.WriteBool(m.Ready);
            w.WriteVarInt(m.Rating);
        }
        WriteData(ref w, l.Data);
    }

    public static LobbyInfo? ReadLobby(ref BitReader r)
    {
        uint id = (uint)r.ReadVarUInt();
        string name = r.ReadString(), mode = r.ReadString(), region = r.ReadString();
        int max = r.ReadByte();
        bool pub = r.ReadBool();
        var state = (LobbyState)r.ReadByte();
        uint host = (uint)r.ReadVarUInt();
        ulong count = r.ReadVarUInt();
        if (count > MaxPlayers) return null;
        var members = new List<LobbyMember>((int)count);
        for (ulong i = 0; i < count; i++)
            members.Add(new LobbyMember((uint)r.ReadVarUInt(), r.ReadString(), r.ReadBool(), (int)r.ReadVarInt()));
        var data = ReadData(ref r);
        return r.Overflowed ? null : new LobbyInfo(id, name, mode, region, max, pub, state, host, members, data);
    }

    public static void WriteSummary(ref BitWriter w, LobbySummary s)
    {
        w.WriteVarUInt(s.Id);
        w.WriteString(s.Name);
        w.WriteString(s.GameMode);
        w.WriteString(s.Region);
        w.WriteByte((byte)s.Players);
        w.WriteByte((byte)s.MaxPlayers);
        w.WriteString(s.HostName);
        WriteData(ref w, s.Data);
    }

    public static LobbySummary ReadSummary(ref BitReader r)
    {
        uint id = (uint)r.ReadVarUInt();
        string name = r.ReadString(), mode = r.ReadString(), region = r.ReadString();
        int players = r.ReadByte(), max = r.ReadByte();
        string host = r.ReadString();
        var data = ReadData(ref r);
        return new LobbySummary(id, name, mode, region, players, max, host, data);
    }

    public static void WriteFilter(ref BitWriter w, LobbyFilter f)
    {
        w.WriteString(Clamp(f.GameMode, MaxName));
        w.WriteString(Clamp(f.Region, MaxName));
        w.WriteVarUInt((ulong)Math.Clamp(f.MinFreeSlots, 0, MaxPlayers));
        w.WriteString(Clamp(f.NameContains, MaxName));
        w.WriteVarUInt((ulong)Math.Max(0, f.Offset));
        w.WriteVarUInt((ulong)Math.Clamp(f.MaxResults, 1, 100));
        WriteData(ref w, f.Data);
    }

    public static LobbyFilter ReadFilter(ref BitReader r) => new()
    {
        GameMode = r.ReadString(),
        Region = r.ReadString(),
        MinFreeSlots = (int)Math.Min(r.ReadVarUInt(), MaxPlayers),
        NameContains = r.ReadString(),
        Offset = (int)Math.Min(r.ReadVarUInt(), int.MaxValue),
        MaxResults = (int)Math.Min(r.ReadVarUInt(), 100),
        Data = ReadData(ref r),
    };
}
