# Networking (`Blitz.Net.Networking`)

## Apa ini

`Blitz.Net.Networking` adalah toolkit jaringan yang ringkas untuk game real-time. Ada empat lapisan, dan setiap
lapisan bisa dipakai sendiri-sendiri:

1. **Serialisasi.** `BitWriter` dan `BitReader` adalah pengemas bit tanpa alokasi. Keduanya mendukung varint,
   integer berjangkauan, float dan vektor terkuantisasi, string, serta blok byte.
2. **Transport.** `ITransport` mengirim dan menerima datagram tanpa jaminan sampai. `UdpTransport` dibangun di atas
   `System.Net.Sockets`. `LoopbackNetwork`/`LoopbackTransport` menyimulasikan latensi, jitter, packet loss, dan
   duplikasi secara deterministik berdasarkan *seed*, untuk tes, sampel, dan main lokal.
3. **Rollback netcode.** `RollbackSession<TInput>` adalah netcode peer-to-peer ala GGPO untuk 2–4 pemain.
   `SyncTestSession<TInput>` membantu menemukan kode simulasi yang tidak deterministik.
4. **Client/server.** `NetServer`/`NetClient` menyediakan handshake koneksi, nomor urut dan bitfield ack, RTT,
   timeout, serta channel *reliable-ordered* opsional. `DedicatedServerHost` menjalankan loop server headless
   dengan tick tetap. Helper lag compensation-nya adalah `HistoryBuffer<T>`, `LagCompensator`, dan
   `SnapshotInterpolator<T>`.

## Mulai cepat: rollback netcode

```csharp
using Blitz.Net.Mathematics;   // FastRandom
using Blitz.Net.Networking;

public struct Input { public byte Buttons; }   // kecil, unmanaged, tanpa float

public sealed class GameTarung : IRollbackGame<Input>
{
    int _p1X, _p2X; FastRandom _rng = new(1);
    public void SaveState(StateBuffer s) { s.Write(_p1X); s.Write(_p2X); s.Write(_rng); }
    public void LoadState(StateBuffer s) { _p1X = s.Read<int>(); _p2X = s.Read<int>(); _rng = s.Read<FastRandom>(); }
    public void AdvanceFrame(ReadOnlySpan<Input> inputs) { /* langkah deterministik memakai inputs[0], inputs[1] */ }
    public ulong Checksum() { var b = new StateBuffer(); SaveState(b); return b.Hash(); }
}

var udp = new UdpTransport(port: 7000);
var session = new RollbackSession<Input>(game, udp, new RollbackOptions
{
    PlayerCount = 2, LocalPlayer = 0, InputDelay = 2, MaxPredictionFrames = 8,
});
session.AddRemotePlayer(1, udp.Resolve("203.0.113.7", 7000));
session.RolledBack += r => Debug.WriteLine($"rollback {r.FromFrame}->{r.ToFrame}");
session.DesyncDetected += d => Debug.WriteLine($"DESYNC di frame {d.Frame}");

// di Game.OnFixedUpdate (60 Hz)
if (session.RecommendedWaitFrames > 0 && frameCounter % 4 == 0) session.Poll();   // beri waktu peer yang lebih lambat
else session.Tick(BacaInputLokal());   // Advanced atau Stalled (kalau Stalled, panggil lagi frame berikutnya dengan input yang sama)
// render state game seperti biasa: selalu frame terkini, yang mungkin masih hasil prediksi
```

Selama pengembangan, jalankan game yang sama dengan `SyncTestSession` untuk membuktikan bahwa game itu deterministik:

```csharp
var sync = new SyncTestSession<Input>(new GameTarung(), playerCount: 2, checkDistance: 6);
sync.Desync += d => throw new Exception($"tidak deterministik di frame {d.Frame}");
sync.Tick(stackalloc Input[] { p1, p2 });
```

## Mulai cepat: client/server

```csharp
// Server (konsol)
using var host = new DedicatedServerHost(new NetServer(new UdpTransport(7777)), tickRate: 30);
host.Server.MessageReceived += (client, msg, delivery) => host.Server.Broadcast(msg, delivery, except: client);
host.Tick += t => world.Step(t.DeltaTime);
host.RunConsole();   // Ctrl+C untuk berhenti

// Client (game loop)
var udp = new UdpTransport();
var client = new NetClient(udp);
client.Connected += c => Console.WriteLine($"terhubung sebagai {c.Id}");
client.MessageReceived += (c, msg, delivery) => TanganiPesan(msg);
client.Connect(udp.Resolve("127.0.0.1", 7777), clock.Seconds);
// setiap frame:
client.Send(chatBytes, NetDelivery.ReliableOrdered);
client.Send(inputBytes, NetDelivery.Unreliable);
client.Update(clock.Seconds);
```

Lag compensation di server, dan interpolasi di client:

```csharp
lag.Record(serverTime, entity.Id, entity.Position);                          // setiap tick server
double view = LagCompensator.ComputeViewTime(serverTime, conn.Rtt, 0.1);
if (lag.Raycast(view, moncong, arah, 800, hitRadius: 12, out int hitId, out _, ignoreId: penembak)) BeriDamage(hitId);

var interp = new SnapshotInterpolator<Vector2>(32, (in Vector2 a, in Vector2 b, float t) => Vector2.Lerp(a, b, t));
interp.AddSnapshot(snapshot.ServerTime, snapshot.Position);                 // saat paket diterima
interp.Update(dt); interp.TrySample(out var posisiGambar);                  // setiap frame render
```

## Konsep utama

- **Determinisme (rollback).** Setiap peer menjalankan seluruh simulasi. Yang dikirim lewat jaringan hanya input,
  jadi `AdvanceFrame` harus menghasilkan nilai yang identik sampai level bit di semua mesin. Simpan `FastRandom` di
  dalam state, hindari `Random.Shared`, waktu jam dinding, dan urutan iterasi dictionary, dan utamakan matematika
  integer atau fixed-point. `TInput` dibandingkan byte per byte, jadi jangan isi dengan float atau padding yang
  tidak diinisialisasi.
- **Prediksi dan rollback.** Input remote yang belum tiba diprediksi dengan mengulang input terakhir pemain itu.
  Kalau input asli datang dan ternyata berbeda dari prediksi, session memuat state yang disimpan sebelum frame
  salah yang pertama, lalu menyimulasikan ulang sampai frame sekarang dalam tick yang sama. Event `RolledBack`
  melaporkan rentang frame-nya.
- **Input delay vs rollback.** Delay lokal sebanyak `InputDelay` frame menutupi latensi satu arah sebesar itu tanpa
  rollback sama sekali. Sisa latensinya ditutupi oleh prediksi. `MaxPredictionFrames` membatasi seberapa jauh
  session boleh mendahului input yang sudah terkonfirmasi. Lewat dari batas itu, `Tick` mengembalikan `Stalled`.
- **Redundansi.** Setiap paket input membawa semua input lokal yang belum di-ack oleh peer, maksimal
  `MaxInputsPerPacket`. Paket yang hilang langsung diperbaiki oleh paket berikutnya, jadi tidak perlu timer kirim
  ulang.
- **Sinkronisasi waktu.** Paket membawa frame terkini dan keunggulan frame milik pengirim. `FrameAdvantage` dan
  `RecommendedWaitFrames` memberi tahu peer yang lebih cepat untuk sesekali menunggu, supaya rollback tidak hanya
  terjadi di satu sisi.
- **Deteksi desync.** Setiap `ChecksumInterval` frame, setelah frame itu terkonfirmasi untuk semua pemain, para peer
  bertukar nilai `Checksum()`. Kalau berbeda, event `DesyncDetected` dipicu.
- **Channel reliable (client/server).** Setiap paket data membawa nomor urut 16-bit, nomor urut terakhir yang
  diterima, dan bitfield ack 32-bit, sehingga satu paket meng-ack 33 paket terakhir. Pesan reliable disimpan dalam
  jendela 256 slot dan ikut dikirim di paket-paket berikutnya setiap `max(30 ms, 1,25 × RTT)`, sampai paket yang
  membawanya di-ack. Penerima menampung pesan yang datang tidak berurutan dan menyerahkan setiap pesan tepat
  sekali, sesuai urutan kirim. Pesan unreliable digabung ke dalam paket yang sama.
- **Handshake.** Client mengirim *salt* acak 64-bit dan mengirimnya ulang setiap 0,2 detik. Server membalas dengan
  accept yang membawa id client, atau deny kalau server penuh. Paket disconnect wajib membawa salt tersebut.

## Enkripsi (opsional)

Isi `NetConfig.Security` di server **dan** client untuk mengenkripsi serta mengautentikasi setiap koneksi.

```csharp
// Sekali saja, secara offline: buat identitas server lalu sertakan kunci publiknya di client game.
using var identity = NetSecurity.CreateIdentity();               // ECDSA P-256
File.WriteAllBytes("server.key", identity.ExportPkcs8PrivateKey());
byte[] pin = NetSecurity.ExportPublicKey(identity);              // SubjectPublicKeyInfo

var server = new NetServer(new UdpTransport(7777),
    new NetConfig { Security = new NetSecurity { ServerIdentity = NetSecurity.ImportIdentity(File.ReadAllBytes("server.key")) } });
var client = new NetClient(new UdpTransport(),
    new NetConfig { Security = new NetSecurity { PinnedServerKey = pin } });
client.Disconnected += r => { if (r == DisconnectReason.HandshakeFailed) ShowError("Identitas server tidak cocok"); };
// connection.IsEncrypted, connection.PacketsRejected, host.SecurityStats
```

- **Handshake.** Connect request membawa kunci publik ECDH P-256 sementara (ephemeral) milik client, dan accept
  membawa milik server. Kedua sisi menghitung shared secret lalu menjalankan HKDF-SHA256 dengan salt berupa hash
  SHA-256 dari transkrip (protocol id, salt, dan kedua kunci publik). Hasilnya dua kunci AES-256-GCM, satu untuk tiap
  arah.
- **Identitas server.** Dengan `ServerIdentity`, server menandatangani hash transkrip memakai ECDSA. Client yang
  memasang `PinnedServerKey` memverifikasi tanda tangan itu. Kalau tanda tangannya tidak ada atau salah, koneksi
  dibatalkan dengan `DisconnectReason.HandshakeFailed`, sehingga serangan man-in-the-middle ketahuan. Tanpa pin, lalu
  lintas tetap terenkripsi tetapi identitas server tidak terverifikasi.
- **Paket.** Paket data dan disconnect dibungkus menjadi `[header 3 byte][counter 64-bit][ciphertext][tag 16 byte]`.
  Nonce-nya adalah `arah ‖ counter`, dan header serta counter ikut diautentikasi sebagai associated data. Jendela
  geser 1024 paket menolak paket ulangan (replay). Paket yang gagal autentikasi dibuang dan dihitung, dan paket
  disconnect palsu tanpa enkripsi diabaikan.
- **Biaya.** Tambahan 24 byte per paket, jadi `MaxMessageSize` berkurang 24. Proses seal dan open memakai `AesGcm`
  berbasis span dengan buffer yang sudah dialokasikan di awal dan nonce di stack. Ada tes yang memastikan nol alokasi
  setelah pemanasan. Handshake hanya melakukan alokasi sekali per koneksi.
- **Kedua sisi harus sepakat.** Client biasa tidak bisa masuk ke server aman, dan client aman menolak server biasa.
  Keduanya gagal dengan `HandshakeFailed`. `NetSecurity.IsSupported` bernilai false di platform tanpa AES-GCM,
  misalnya browser.

## Ringkasan API

| Tipe | Kegunaan |
|---|---|
| `BitWriter` / `BitReader` | `WriteBits`, `WriteBool`, `WriteVarUInt`/`WriteVarInt`, `WriteRangedInt`, `WriteQuantized` (float/Vector2), `WriteString`, `WriteBlock`, `Align`; reader menyetel `Overflowed`, bukan melempar exception |
| `ITransport`, `NetAddress` | `Send(to, span)`, `TryReceive(buffer, out len, out from)`, `MaxPacketSize` |
| `UdpTransport` | `Resolve(host, port)`, `Resolve(IPEndPoint)`, `GetEndPoint`, `Forget`, `LocalEndPoint` |
| `LoopbackNetwork`, `LoopbackTransport`, `LoopbackConditions` | `CreateEndpoint`, `CreatePair`, `Advance(dt)`, `Conditions` (Latency, Jitter, LossRate, DuplicateRate), penghitung paket |
| `IRollbackGame<TInput>` | `SaveState`, `LoadState`, `AdvanceFrame(ReadOnlySpan<TInput>)`, `Checksum` |
| `StateBuffer` | `Write<T>`, `Read<T>`, `WriteSpan`/`ReadSpan`, `Hash()` (FNV-1a) |
| `RollbackSession<TInput>` | `Tick`, `Poll`, `SendKeepAlive`, `AddRemotePlayer`, `CurrentFrame`, `ConfirmedFrame`, statistik, `FrameAdvantage`, `RecommendedWaitFrames`; event `RolledBack`, `DesyncDetected`, `PeerTimedOut` |
| `RollbackOptions` | PlayerCount, LocalPlayer, InputDelay, MaxPredictionFrames, MaxInputsPerPacket, ChecksumInterval, PeerTimeoutTicks |
| `SyncTestSession<TInput>` | `Tick(inputs)`, `DesyncDetected`, `FirstDesyncFrame`, event `Desync` |
| `NetServer` / `NetClient` / `NetConnection` | `Update(now)`, `Send(msg, NetDelivery)`, `Broadcast`, `Connect`, `Disconnect`; event `ClientConnected`, `ClientDisconnected`, `Connected`, `Disconnected`, `MessageReceived`; `Rtt`, `PendingReliable`, `ReliableResends` |
| `NetConfig` | ProtocolId, TimeoutSeconds, KeepAliveInterval, ConnectRetryInterval, ConnectTimeoutSeconds, MaxClients, Security |
| `NetSecurity`, `NetSecurityStats` | `ServerIdentity`, `PinnedServerKey`, `CreateIdentity`, `ExportPublicKey`, `ImportIdentity`, `IsSupported`; `NetHost.SecurityStats`, `NetConnection.IsEncrypted`/`PacketsRejected` |
| `DedicatedServerHost` | `Step(now)`, `Run(token)`, `RunConsole()`, event `Tick` |
| `HistoryBuffer<T>`, `HistoryBuffer` | `Add(time, value)`, `TrySample(time)`, `TrimBefore`, factory `ForVector2`/`ForFloat`/`ForAngle` |
| `LagCompensator` | `Record`, `TryGetPosition`, `Rewind`, `CheckHit`, `Raycast`, `ComputeViewTime` |
| `SnapshotInterpolator<T>` | `AddSnapshot`, `Update(dt)`, `TrySample`, `InterpolationDelay` |

## Catatan performa

- `BitWriter` dan `BitReader` adalah `ref struct` di atas span dan tidak pernah melakukan alokasi. Tulis paket ke
  `byte[]` yang dipakai ulang atau ke buffer `stackalloc`.
- `RollbackSession` mengalokasikan ring input, buffer state, dan buffer paket di awal, lalu memakai ulang instance
  `StateBuffer`. Satu tick tidak melakukan alokasi, kecuali game-nya sendiri yang mengalokasikan. Biaya rollback
  adalah `LoadState` ditambah N × (`SaveState` + `AdvanceFrame`), jadi buat keduanya murah: pakai struct berisi
  array, bukan graf objek.
- `UdpTransport` menyimpan cache `SocketAddress` per peer dan memakai `SendTo`/`ReceiveFrom` versi span, jadi hanya
  paket pertama dari setiap peer yang melakukan alokasi.
- `NetConnection` memakai ring tetap berukuran 256 dan buffer pesan dari pool.
- `LoopbackNetwork` ditujukan untuk tes dan sampel. Kelas ini memakai array dari pool, tetapi berjalan di satu
  thread dan memindai inbox secara linear.

## Keterbatasan

- Rollback-nya murni peer-to-peer dengan tepat satu pemain lokal per peer. Belum ada penonton, dan belum ada
  kesepakatan bersama untuk memutus peer: `PeerTimedOut` hanya memberi notifikasi. Semua peer harus memakai
  `RollbackOptions` yang sama persis. Input dikirim apa adanya, tanpa kompresi delta.
- Tanpa `NetConfig.Security`, lapisan client/server tidak punya enkripsi atau autentikasi, dan salt hanya mencegah
  spoofing yang asal-asalan. Enkripsi tidak mengautentikasi *pemain*: identifikasi mereka lewat pesan login Anda sendiri.
  Lapisan ini menyediakan satu channel reliable-ordered ditambah pesan unreliable. Belum ada fragmentasi, jadi satu
  pesan harus muat dalam satu paket (`MaxMessageSize`, sekitar 1176 byte).
- Kelas host berjalan di satu thread: panggil `Update` dari satu thread saja. `LoopbackNetwork` tidak thread-safe.
- Lag compensation hanya memundurkan posisi, dengan uji tabrakan berbentuk lingkaran. Hitbox khusus game perlu
  `HistoryBuffer<T>` sendiri.
- NAT punch-through, relay, lobby, dan matchmaking ada di `Blitz.Net.Online` (lihat [online.md](online.md)).

---

Blitz.Net — dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.
