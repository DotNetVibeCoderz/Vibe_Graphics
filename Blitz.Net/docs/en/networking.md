# Networking (`Blitz.Net.Networking`)

## What it is

`Blitz.Net.Networking` is a compact networking toolkit for real-time games. It has four layers, and you can use any
of them on its own:

1. **Serialization.** `BitWriter` and `BitReader` are allocation-free bit packers. They handle varints, ranged
   integers, quantized floats and vectors, strings and blocks.
2. **Transports.** `ITransport` sends and receives unreliable datagrams. `UdpTransport` is built on
   `System.Net.Sockets`. `LoopbackNetwork`/`LoopbackTransport` simulate latency, jitter, loss and duplication
   deterministically from a seed, for tests, samples and local play.
3. **Rollback netcode.** `RollbackSession<TInput>` is GGPO-style peer-to-peer netcode for 2–4 players.
   `SyncTestSession<TInput>` catches non-deterministic simulation code.
4. **Client/server.** `NetServer`/`NetClient` provide a connection handshake, sequence numbers and ack bitfields,
   RTT, timeouts and an optional reliable-ordered channel. `DedicatedServerHost` runs a headless fixed-tick loop.
   The lag compensation helpers are `HistoryBuffer<T>`, `LagCompensator` and `SnapshotInterpolator<T>`.

## Quick start: rollback netcode

```csharp
using Blitz.Net.Mathematics;   // FastRandom
using Blitz.Net.Networking;

public struct Input { public byte Buttons; }   // small, unmanaged, no floats

public sealed class FightGame : IRollbackGame<Input>
{
    int _p1X, _p2X; FastRandom _rng = new(1);
    public void SaveState(StateBuffer s) { s.Write(_p1X); s.Write(_p2X); s.Write(_rng); }
    public void LoadState(StateBuffer s) { _p1X = s.Read<int>(); _p2X = s.Read<int>(); _rng = s.Read<FastRandom>(); }
    public void AdvanceFrame(ReadOnlySpan<Input> inputs) { /* deterministic step using inputs[0], inputs[1] */ }
    public ulong Checksum() { var b = new StateBuffer(); SaveState(b); return b.Hash(); }
}

var udp = new UdpTransport(port: 7000);
var session = new RollbackSession<Input>(game, udp, new RollbackOptions
{
    PlayerCount = 2, LocalPlayer = 0, InputDelay = 2, MaxPredictionFrames = 8,
});
session.AddRemotePlayer(1, udp.Resolve("203.0.113.7", 7000));
session.RolledBack += r => Debug.WriteLine($"rollback {r.FromFrame}->{r.ToFrame}");
session.DesyncDetected += d => Debug.WriteLine($"DESYNC at {d.Frame}");

// in Game.OnFixedUpdate (60 Hz)
if (session.RecommendedWaitFrames > 0 && frameCounter % 4 == 0) session.Poll();   // let the slower peer catch up
else session.Tick(ReadLocalInput());   // Advanced or Stalled (when stalled, call again next frame with the same input)
// render the game state as usual: it is always the current, possibly predicted, frame
```

During development, run the same game under `SyncTestSession` to prove that it is deterministic:

```csharp
var sync = new SyncTestSession<Input>(new FightGame(), playerCount: 2, checkDistance: 6);
sync.Desync += d => throw new Exception($"non-deterministic at frame {d.Frame}");
sync.Tick(stackalloc Input[] { p1, p2 });
```

## Quick start: client/server

```csharp
// Server (console)
using var host = new DedicatedServerHost(new NetServer(new UdpTransport(7777)), tickRate: 30);
host.Server.MessageReceived += (client, msg, delivery) => host.Server.Broadcast(msg, delivery, except: client);
host.Tick += t => world.Step(t.DeltaTime);
host.RunConsole();   // Ctrl+C to stop

// Client (game loop)
var udp = new UdpTransport();
var client = new NetClient(udp);
client.Connected += c => Console.WriteLine($"connected as {c.Id}");
client.MessageReceived += (c, msg, delivery) => HandleMessage(msg);
client.Connect(udp.Resolve("127.0.0.1", 7777), clock.Seconds);
// every frame:
client.Send(chatBytes, NetDelivery.ReliableOrdered);
client.Send(inputBytes, NetDelivery.Unreliable);
client.Update(clock.Seconds);
```

Lag compensation on the server, and interpolation on the client:

```csharp
lag.Record(serverTime, entity.Id, entity.Position);                          // every server tick
double view = LagCompensator.ComputeViewTime(serverTime, conn.Rtt, 0.1);
if (lag.Raycast(view, muzzle, aim, 800, hitRadius: 12, out int hitId, out _, ignoreId: shooter)) ApplyDamage(hitId);

var interp = new SnapshotInterpolator<Vector2>(32, (in Vector2 a, in Vector2 b, float t) => Vector2.Lerp(a, b, t));
interp.AddSnapshot(snapshot.ServerTime, snapshot.Position);                 // on receive
interp.Update(dt); interp.TrySample(out var drawPos);                       // every render frame
```

## Key concepts

- **Determinism (rollback).** Every peer runs the whole simulation. Only inputs travel over the network, so
  `AdvanceFrame` must be bit-identical on every machine. Store `FastRandom` in the state, avoid
  `Random.Shared`, wall-clock time and dictionary iteration order, and prefer integer or fixed-point math.
  `TInput` is compared bytewise, so keep it free of floats and uninitialised padding.
- **Prediction and rollback.** A missing remote input is predicted by repeating that player's last known input.
  When the real input arrives and differs from the prediction, the session loads the saved state from before the
  first wrong frame and resimulates up to the present frame within the same tick. The `RolledBack` event reports
  the range of frames.
- **Input delay versus rollback.** `InputDelay` frames of local delay hide that much one-way latency with no
  rollbacks at all. Prediction covers the rest of the latency. `MaxPredictionFrames` limits how far the session may
  run ahead of confirmed input. Past that limit, `Tick` returns `Stalled`.
- **Redundancy.** Every input packet carries all of the local inputs the peer has not acknowledged yet, up to
  `MaxInputsPerPacket`. A lost packet is repaired by the next one, so no resend timers are needed.
- **Time sync.** Packets carry each peer's current frame and its frame advantage. `FrameAdvantage` and
  `RecommendedWaitFrames` tell the faster peer to idle occasionally so that neither side rolls back much more than
  the other.
- **Desync detection.** Every `ChecksumInterval` frames, once a frame is confirmed for all players, peers exchange
  `Checksum()` values. A mismatch raises `DesyncDetected`.
- **Reliable channel (client/server).** Each data packet carries a 16-bit sequence number, the latest received
  sequence and a 32-bit ack bitfield, so it acknowledges the last 33 packets. A reliable message stays in a
  256-slot window and goes out in later packets every `max(30 ms, 1.25 × RTT)` until a packet that carries it is
  acknowledged. The receiver buffers out-of-order messages and delivers each message exactly once, in send order.
  Unreliable messages are batched into the same packets.
- **Handshake.** The client sends a random 64-bit salt and resends it every 0.2 s. The server replies with an accept
  that carries the client id, or a deny when the server is full. A disconnect packet must carry the salt.

## Encryption (opt-in)

Set `NetConfig.Security` on **both** the server and the client to encrypt and authenticate every connection.

```csharp
// Offline, once: create the server identity and ship its public key with the game client.
using var identity = NetSecurity.CreateIdentity();               // ECDSA P-256
File.WriteAllBytes("server.key", identity.ExportPkcs8PrivateKey());
byte[] pin = NetSecurity.ExportPublicKey(identity);              // SubjectPublicKeyInfo

var server = new NetServer(new UdpTransport(7777),
    new NetConfig { Security = new NetSecurity { ServerIdentity = NetSecurity.ImportIdentity(File.ReadAllBytes("server.key")) } });
var client = new NetClient(new UdpTransport(),
    new NetConfig { Security = new NetSecurity { PinnedServerKey = pin } });
client.Disconnected += r => { if (r == DisconnectReason.HandshakeFailed) ShowError("Server identity mismatch"); };
// connection.IsEncrypted, connection.PacketsRejected, host.SecurityStats (sealed/opened/rejected/replayed/handshakes failed)
```

- **Handshake.** The connect request carries the client's ephemeral ECDH P-256 public key and the accept carries
  the server's. Both sides compute the shared secret and run HKDF-SHA256 over it, salted with a SHA-256 hash of the
  transcript (protocol id, salt and both public keys). This yields two AES-256-GCM keys, one per direction.
- **Server identity.** With `ServerIdentity`, the server signs the transcript hash with ECDSA. A client with
  `PinnedServerKey` verifies the signature and aborts with `DisconnectReason.HandshakeFailed` if it is missing or
  wrong, so a man-in-the-middle is detected. Without a pin, traffic is encrypted but the server is not authenticated.
- **Packets.** Data and disconnect packets are sealed as `[3-byte header][64-bit counter][ciphertext][16-byte tag]`.
  The nonce is `direction ‖ counter`, and the header and counter are authenticated as associated data. A 1024-packet
  sliding window rejects replays. Packets that fail authentication are dropped and counted, and a forged plaintext
  disconnect is ignored.
- **Cost.** 24 bytes per packet, so `MaxMessageSize` shrinks by 24. Sealing and opening use span-based `AesGcm`
  with preallocated buffers and stackalloc'd nonces, and a test asserts zero allocations once warm. The handshake
  allocates once per connection.
- **Both ends must agree.** A plain client cannot join a secure server, and a secure client refuses a plain server;
  both fail with `HandshakeFailed`. `NetSecurity.IsSupported` is false where AES-GCM is unavailable, such as the
  browser.

## API overview

| Type | Purpose |
|---|---|
| `BitWriter` / `BitReader` | `WriteBits`, `WriteBool`, `WriteVarUInt`/`WriteVarInt`, `WriteRangedInt`, `WriteQuantized` (float/Vector2), `WriteString`, `WriteBlock`, `Align`; the reader sets `Overflowed` instead of throwing |
| `ITransport`, `NetAddress` | `Send(to, span)`, `TryReceive(buffer, out len, out from)`, `MaxPacketSize` |
| `UdpTransport` | `Resolve(host, port)`, `Resolve(IPEndPoint)`, `GetEndPoint`, `Forget`, `LocalEndPoint` |
| `LoopbackNetwork`, `LoopbackTransport`, `LoopbackConditions` | `CreateEndpoint`, `CreatePair`, `Advance(dt)`, `Conditions` (Latency, Jitter, LossRate, DuplicateRate), packet counters |
| `IRollbackGame<TInput>` | `SaveState`, `LoadState`, `AdvanceFrame(ReadOnlySpan<TInput>)`, `Checksum` |
| `StateBuffer` | `Write<T>`, `Read<T>`, `WriteSpan`/`ReadSpan`, `Hash()` (FNV-1a) |
| `RollbackSession<TInput>` | `Tick`, `Poll`, `SendKeepAlive`, `AddRemotePlayer`, `CurrentFrame`, `ConfirmedFrame`, stats, `FrameAdvantage`, `RecommendedWaitFrames`; events `RolledBack`, `DesyncDetected`, `PeerTimedOut` |
| `RollbackOptions` | PlayerCount, LocalPlayer, InputDelay, MaxPredictionFrames, MaxInputsPerPacket, ChecksumInterval, PeerTimeoutTicks |
| `SyncTestSession<TInput>` | `Tick(inputs)`, `DesyncDetected`, `FirstDesyncFrame`, event `Desync` |
| `NetServer` / `NetClient` / `NetConnection` | `Update(now)`, `Send(msg, NetDelivery)`, `Broadcast`, `Connect`, `Disconnect`; events `ClientConnected`, `ClientDisconnected`, `Connected`, `Disconnected`, `MessageReceived`; `Rtt`, `PendingReliable`, `ReliableResends` |
| `NetConfig` | ProtocolId, TimeoutSeconds, KeepAliveInterval, ConnectRetryInterval, ConnectTimeoutSeconds, MaxClients, Security |
| `NetSecurity`, `NetSecurityStats` | `ServerIdentity`, `PinnedServerKey`, `CreateIdentity`, `ExportPublicKey`, `ImportIdentity`, `IsSupported`; `NetHost.SecurityStats`, `NetConnection.IsEncrypted`/`PacketsRejected` |
| `DedicatedServerHost` | `Step(now)`, `Run(token)`, `RunConsole()`, event `Tick` |
| `HistoryBuffer<T>`, `HistoryBuffer` | `Add(time, value)`, `TrySample(time)`, `TrimBefore`, factories `ForVector2`/`ForFloat`/`ForAngle` |
| `LagCompensator` | `Record`, `TryGetPosition`, `Rewind`, `CheckHit`, `Raycast`, `ComputeViewTime` |
| `SnapshotInterpolator<T>` | `AddSnapshot`, `Update(dt)`, `TrySample`, `InterpolationDelay` |

## Performance notes

- `BitWriter` and `BitReader` are `ref struct`s over spans and never allocate. Write packets into a reused
  `byte[]` or `stackalloc` buffer.
- `RollbackSession` preallocates its input rings, state buffers and packet buffers, and reuses the `StateBuffer`
  instances. A tick does not allocate unless the game does. A rollback costs `LoadState` plus N × (`SaveState` +
  `AdvanceFrame`), so keep both cheap: structs of arrays, no object graphs.
- `UdpTransport` caches a `SocketAddress` per peer and uses the span-based `SendTo` and `ReceiveFrom`, so only a
  peer's first packet allocates.
- `NetConnection` uses fixed 256-entry rings and pooled message buffers.
- `LoopbackNetwork` is for tests and samples. It uses pooled arrays, but it is single-threaded and does a linear
  inbox scan.

## Limitations

- Rollback is pure peer-to-peer with exactly one local player per peer. There are no spectators, and no shared
  agreement to disconnect a peer: `PeerTimedOut` only notifies you. All peers must use identical
  `RollbackOptions`. Inputs travel raw, without delta compression.
- Without `NetConfig.Security`, the client/server layer has no encryption or authentication, and the salt only stops
  casual spoofing. Encryption does not authenticate *players*: identify them in your own login message. The layer provides one
  reliable-ordered channel plus unreliable messages. There is no fragmentation, so a single message must fit in one
  packet (`MaxMessageSize`, about 1176 bytes).
- Host classes are single-threaded: call `Update` from one thread. `LoopbackNetwork` is not thread-safe.
- Lag compensation rewinds positions only, with circles for hit tests. Game-specific hitboxes need your own
  `HistoryBuffer<T>`.
- NAT punch-through, relay, lobbies and matchmaking live in `Blitz.Net.Online` (see [online.md](online.md)).

---

Blitz.Net — made by Gravicode Studios, led by Kang Fadhil.
