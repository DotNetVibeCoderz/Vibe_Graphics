# Online services (`Blitz.Net.Online` + `blitz-master`)

![Online services demo](../images/demo-online.png)

## What it is

`Blitz.Net.Online` adds the services a multiplayer game needs around its netcode:

- **Lobbies.** Create a lobby, list lobbies with filters (game mode, region, free slots, name, custom key/value
  data), join, leave, chat, mark yourself ready, edit lobby data as the host, and get **host migration** when the
  host leaves or drops.
- **Quick-match.** An Elo rating per player, a queue whose search window **widens** the longer a player waits, and
  groups of 2–16 players.
- **NAT punch-through.** `NatTransport` is an `ITransport` decorator. When a match starts, the master server
  introduces every pair of peers, which then punch UDP holes simultaneously. When punching fails (symmetric NATs),
  traffic falls back to the master's **relay**. `NetClient`, `NetServer` and `RollbackSession` run over it unchanged.
- **Master server.** `MasterServer` is embeddable: use it in tests, a listen server or the demo. `blitz-master` is a
  Native AOT console app with a Dockerfile.
- **Testing on one machine.** `SimulatedNatTransport` models open, restricted-cone and symmetric NATs on a
  `LoopbackNetwork`.

The lobby connection is a `NetClient` reliable channel carrying a compact `BitWriter` protocol. It can be encrypted
with `NetSecurity` (see [networking.md](networking.md)).

## Quick start

```csharp
// --- server (or just run: blitz-master --port 27900) ---
var udp = new UdpTransport(27900);
var master = new MasterServer(udp, new UdpEndpointCodec(udp), new MasterServerOptions { Name = "EU-1" }, Console.WriteLine);
while (running) { master.Update(clock.Seconds); Thread.Sleep(2); }

// --- client ---
var sock = new UdpTransport();
var online = new OnlineClient(sock, new UdpEndpointCodec(sock), sock.Resolve("master.example.com", 27900),
    new OnlineClientOptions { PlayerId = "steam:7656119...", DisplayName = "Ada" });
online.Connect(clock.Seconds);

online.Welcomed += () => online.CreateLobby(new LobbyCreateOptions
    { Name = "Ada's Arena", GameMode = "duel", Region = "eu", MaxPlayers = 2, Data = { ["map"] = "canyon" } });
// or: online.ListLobbies(new LobbyFilter { GameMode = "duel", Data = { ["map"] = "canyon" } });  -> LobbyListReceived
// or: online.QuickMatch("duel", "eu");
online.LobbyChanged += l => DrawLobby(l);         // members, ready flags, host
online.ChatReceived += (id, name, text) => AddChat(name, text);

// host: online.StartGame() once everyone called SetReady(true)
online.MatchStarted += match =>
{
    // match.Peers[i].Address is a virtual address on online.Transport; punching runs in the background
    var session = new RollbackSession<Input>(game, online.Transport,
        new RollbackOptions { PlayerCount = match.PlayerCount, LocalPlayer = match.LocalSlot });
    foreach (var p in match.Peers) session.AddRemotePlayer(p.Slot, p.Address);
};

// every frame: pumps the lobby connection, punching and heartbeats
online.Update(clock.Seconds);
```

Packets sent to a peer are dropped until its link is ready (`match.AllLinksReady`, or `PeerLink.IsReady`). Rollback
and `NetClient` both tolerate this, because they resend.

## Key concepts

- **Endpoints.** A `NetAddress` is local to one transport, so the master describes peers with `WireEndpoint`
  (IPv4, IPv6 or opaque). `IEndpointCodec` converts between the two: use `UdpEndpointCodec` for sockets and
  `LoopbackEndpointCodec` for simulations. Each client reports its LAN endpoint in its hello; the master records the
  public endpoint it sees.
- **One socket, two views.** `NatTransport` routes packets from `MasterAddress` to `ServerChannel`, which the lobby
  `NetClient` uses. Everything else goes to the game view. Sharing the socket means the NAT mapping the master
  observed is the same one peers will punch to.
- **Punching.** For each pair, the master creates a random 64-bit punch token and a relay id. Each peer sends punch
  packets every `PunchInterval` to the other's public, private and peer-reflexive candidates. Receiving a punch
  triggers an ack. A link becomes `Direct` when an ack arrives, which proves the path works in both directions.
- **Relay fallback.** After `PunchTimeout`, the link becomes `Relayed` (or `Failed` if `AllowRelay` is false).
  Packets are wrapped in a 9-byte envelope and sent to the master. The master forwards them only between the two
  addresses it paired, under that relay id, with a per-pair token-bucket bandwidth cap. Relayed traffic is opaque
  to the master, so encrypt the game session with `NetSecurity` if it matters.
- **Lobbies.** The host is the creator. When the host leaves or times out, the longest-standing member becomes host.
  `RequireAllReady` (default true) makes the start wait for every non-host member to be ready. Started lobbies are
  hidden from searches. Private lobbies are joinable by id only.
- **Quick-match.** A ticket's window is `InitialWindow + WidenPerSecond × waited`, capped at `MaxWindow`. Two
  tickets are compatible when their rating difference fits inside *both* windows. Groups form oldest ticket first,
  with the closest ratings. After `RegionRelaxSeconds`, the region is ignored.
- **Ratings.** Ratings are Elo with K = 32, keyed by `PlayerId`. Any participant reports the finishing order once
  per match with `ReportResult`. Multiplayer results apply pairwise Elo with K split. `blitz-master --ratings file.json`
  persists them.
- **Heartbeats.** Clients send an application heartbeat every `HeartbeatInterval` (2 s). The server drops sessions
  silent for `HeartbeatTimeout` (15 s), on top of the transport timeout. Departures update lobbies, tickets and
  relays.

## Running the master server

```bash
dotnet run --project tools/Blitz.Net.MasterServer -- --port 27900 --stats-interval 30
dotnet publish tools/Blitz.Net.MasterServer -c Release -r win-x64 -p:PublishAot=true   # ~2.6 MB native exe
docker build -f tools/Blitz.Net.MasterServer/Dockerfile -t blitz-master .               # from the Blitz.Net folder
docker run -p 27900:27900/udp blitz-master
blitz-master gen-identity master.key     # then --identity master.key to encrypt and sign lobby traffic
```

Every option also has an environment variable (`BLITZ_MASTER_PORT`, `_BIND`, `_NAME`, `_MAX_CLIENTS`,
`_RELAY_KBPS`, `_STATS_INTERVAL`, `_IDENTITY`, `_RATINGS`, `_QUIET`). The server logs a health line on an interval
(clients, lobbies, queue, relays, relay KB/s, memory). It shuts down gracefully on Ctrl+C or SIGTERM: it notifies
clients and saves ratings.

## API overview

| Type | Purpose |
|---|---|
| `OnlineClient` | `Connect`, `Update`, `CreateLobby`, `ListLobbies`, `JoinLobby`, `LeaveLobby`, `Chat`, `SetReady`, `SetLobbyData`, `StartGame`, `StartGameOnDedicatedServer`, `QuickMatch`, `CancelQuickMatch`, `ReportResult`; events `Welcomed`, `LobbyChanged`, `HostMigrated`, `LobbyListReceived`, `ChatReceived`, `MatchStarted`, `QuickMatchUpdated`, `RatingChanged`, `Error`; `Transport`, `CurrentLobby`, `CurrentMatch`, `Rating` |
| `MasterServer`, `MasterServerOptions`, `MasterServerStats` | `Update`, `Stats`, `GetRating`/`SetRating`/`Ratings`, event `Event`; options for limits, timeouts, relay cap, `RequireAllReady`, `Security`, `Matchmaking`, `RatingK` |
| `NatTransport`, `NatOptions`, `PeerLink`, `PeerIntroduction` | `Introduce`, `Update`, `ServerChannel`, `MasterAddress`, `Links`, counters, event `LinkResolved`; link `Address`, `State` (Punching/Direct/Relayed/Failed), `DirectAddress` |
| `SimulatedNatTransport`, `NatBehavior` | Open / RestrictedCone / Symmetric routers over `LoopbackNetwork`; `PublicAddress`, `MappingCount`, `DroppedUnsolicited` |
| `WireEndpoint`, `IEndpointCodec`, `UdpEndpointCodec`, `LoopbackEndpointCodec` | Transport-neutral endpoints |
| `LobbyInfo`, `LobbyMember`, `LobbySummary`, `LobbyFilter`, `LobbyCreateOptions`, `MatchInfo`, `MatchPeer`, `MatchTopology`, `OnlineError`, `QuickMatchStatus` | Data types |
| `Matchmaker`, `MatchmakerOptions`, `MatchTicket`, `EloRating` | Matchmaking logic, usable on its own |

## Performance notes

- `NatTransport` adds no per-packet allocations: preallocated receive queues and send scratch, and dictionary
  lookups keyed by `NetAddress`. Relaying costs 9 bytes per packet plus one extra hop of latency.
- Lobby messages are small and infrequent. They allocate strings and snapshots, which is fine off the hot path.
- The master is single-threaded. In-process tests handle a few hundred clients easily. Lobby lists are paged to fit
  in one message.

## Limitations

- **Tested scope.** The NAT logic is verified against `SimulatedNatTransport` (cone, symmetric and open) and on real
  localhost sockets. It has not been tested across real consumer routers or carrier-grade NAT. UPnP, NAT-PMP and
  hairpinning detection are not implemented. Peers on the same LAN connect through the private-endpoint candidate.
- **Trust.** The master trusts clients' `PlayerId` and their match reports, and ratings are in memory unless you use
  `--ratings`. Put real authentication in front of it, such as Steam session tickets or your own tokens, before
  using ratings competitively.
- **Relay.** The relay only forwards between the two paired addresses and is bandwidth-capped. It is not a TURN
  server, and it is not encrypted end to end unless your game session uses `NetSecurity`.
- **Scale.** There is a single master process, with no clustering or persistence of lobbies. Lobbies and matches
  vanish on restart.
- **Graceful shutdown.** The shutdown path (Ctrl+C or SIGTERM, then notify clients and save ratings) is
  implemented but was only partly exercised in this repo. The AOT binary was smoke-tested for serving clients and
  being killed. The Dockerfile has not been built here, because no Docker is available.

---

Blitz.Net — made by Gravicode Studios, led by Kang Fadhil.
