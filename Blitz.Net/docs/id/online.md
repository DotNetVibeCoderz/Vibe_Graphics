# Layanan online (`Blitz.Net.Online` + `blitz-master`)

![Demo layanan online](../images/demo-online.png)

## Apa ini

`Blitz.Net.Online` menambahkan layanan yang dibutuhkan game multipemain di sekitar netcode-nya:

- **Lobby.** Buat lobby, cari lobby dengan filter (mode game, region, slot kosong, nama, data key/value bebas),
  gabung, keluar, chat, tandai siap, ubah data lobby sebagai host, dan **migrasi host** otomatis saat host keluar
  atau terputus.
- **Quick-match.** Rating Elo per pemain dan antrean yang **jendela pencariannya melebar** makin lama pemain
  menunggu, untuk grup berisi 2–16 pemain.
- **NAT punch-through.** `NatTransport` adalah dekorator `ITransport`. Saat match dimulai, master server
  memperkenalkan setiap pasangan peer, lalu keduanya melubangi NAT (UDP hole punching) secara bersamaan. Kalau gagal,
  misalnya karena NAT simetris, lalu lintas beralih ke **relay** milik master. `NetClient`, `NetServer`, dan
  `RollbackSession` berjalan di atasnya tanpa perubahan.
- **Master server.** `MasterServer` bisa ditanam di tes, listen server, atau demo. `blitz-master` adalah aplikasi
  konsol Native AOT yang dilengkapi Dockerfile.
- **Uji di satu mesin.** `SimulatedNatTransport` meniru NAT terbuka, restricted cone, dan simetris di atas
  `LoopbackNetwork`.

Koneksi lobby berjalan di channel reliable `NetClient` dengan protokol `BitWriter` yang ringkas, dan bisa dienkripsi
dengan `NetSecurity` (lihat [networking.md](networking.md)).

## Mulai cepat

```csharp
// --- server (atau cukup jalankan: blitz-master --port 27900) ---
var udp = new UdpTransport(27900);
var master = new MasterServer(udp, new UdpEndpointCodec(udp), new MasterServerOptions { Name = "EU-1" }, Console.WriteLine);
while (running) { master.Update(clock.Seconds); Thread.Sleep(2); }

// --- client ---
var sock = new UdpTransport();
var online = new OnlineClient(sock, new UdpEndpointCodec(sock), sock.Resolve("master.example.com", 27900),
    new OnlineClientOptions { PlayerId = "steam:7656119...", DisplayName = "Ada" });
online.Connect(clock.Seconds);

online.Welcomed += () => online.CreateLobby(new LobbyCreateOptions
    { Name = "Arena Ada", GameMode = "duel", Region = "eu", MaxPlayers = 2, Data = { ["map"] = "canyon" } });
// atau: online.ListLobbies(new LobbyFilter { GameMode = "duel", Data = { ["map"] = "canyon" } });  -> LobbyListReceived
// atau: online.QuickMatch("duel", "eu");
online.LobbyChanged += l => GambarLobby(l);
online.ChatReceived += (id, nama, teks) => TambahChat(nama, teks);

// host: online.StartGame() setelah semua anggota memanggil SetReady(true)
online.MatchStarted += match =>
{
    var session = new RollbackSession<Input>(game, online.Transport,
        new RollbackOptions { PlayerCount = match.PlayerCount, LocalPlayer = match.LocalSlot });
    foreach (var p in match.Peers) session.AddRemotePlayer(p.Slot, p.Address);   // alamat virtual di online.Transport
};

online.Update(clock.Seconds);   // setiap frame
```

Paket ke sebuah peer dibuang selama link-nya belum siap (`match.AllLinksReady` atau `PeerLink.IsReady`). Rollback
dan `NetClient` tidak terganggu, karena keduanya mengirim ulang.

## Konsep utama

- **Endpoint.** `NetAddress` hanya berlaku di satu transport, jadi master mendeskripsikan peer dengan `WireEndpoint`
  (IPv4, IPv6, atau opaque). `IEndpointCodec` mengonversi keduanya: `UdpEndpointCodec` untuk socket dan
  `LoopbackEndpointCodec` untuk simulasi. Client melaporkan endpoint LAN-nya, sedangkan master mencatat endpoint
  publik yang ia lihat.
- **Satu socket, dua tampilan.** Paket dari `MasterAddress` diarahkan ke `ServerChannel`, yang dipakai `NetClient`
  lobby. Paket lain masuk ke tampilan game. Karena socket-nya sama, mapping NAT yang dilihat master adalah mapping
  yang sama yang akan dilubangi oleh peer.
- **Punching.** Untuk tiap pasangan, master membuat token punch 64-bit acak dan id relay. Tiap peer mengirim paket
  punch setiap `PunchInterval` ke kandidat publik, privat, dan peer-reflexive milik lawannya. Paket punch yang
  diterima dibalas dengan ack. Link menjadi `Direct` begitu ack tiba, yang membuktikan jalur bekerja dua arah.
- **Relay cadangan.** Setelah `PunchTimeout`, link menjadi `Relayed` (atau `Failed` kalau `AllowRelay` bernilai
  false). Paket dibungkus amplop 9 byte lalu dikirim ke master. Master hanya meneruskannya di antara dua alamat yang
  ia pasangkan dengan id relay tersebut, dengan batas bandwidth per pasangan. Isi relay tidak dibaca master, jadi
  enkripsi sesi game dengan `NetSecurity` bila perlu.
- **Lobby.** Pembuat lobby menjadi host. Bila host keluar atau timeout, anggota yang paling lama bergabung menjadi
  host baru. Dengan `RequireAllReady` (default true), game baru bisa dimulai setelah semua anggota selain host siap.
  Lobby yang sudah mulai tidak muncul di pencarian, dan lobby privat hanya bisa dimasuki lewat id-nya.
- **Quick-match.** Jendela tiket adalah `InitialWindow + WidenPerSecond × lama menunggu`, dibatasi `MaxWindow`. Dua
  tiket cocok bila selisih rating keduanya masuk ke *kedua* jendela. Setelah `RegionRelaxSeconds`, region diabaikan.
- **Rating.** Rating memakai Elo dengan K = 32, dikunci per `PlayerId`. Peserta melaporkan urutan finis sekali per
  match lewat `ReportResult`. `blitz-master --ratings file.json` menyimpan rating ke berkas.
- **Heartbeat.** Client mengirim heartbeat setiap `HeartbeatInterval` (2 detik). Sesi yang diam selama
  `HeartbeatTimeout` (15 detik) diputus.

## Menjalankan master server

```bash
dotnet run --project tools/Blitz.Net.MasterServer -- --port 27900 --stats-interval 30
dotnet publish tools/Blitz.Net.MasterServer -c Release -r win-x64 -p:PublishAot=true   # exe native ~2,6 MB
docker build -f tools/Blitz.Net.MasterServer/Dockerfile -t blitz-master .               # dari folder Blitz.Net
docker run -p 27900:27900/udp blitz-master
blitz-master gen-identity master.key     # lalu --identity master.key untuk mengenkripsi dan menandatangani lalu lintas lobby
```

Setiap opsi juga punya variabel lingkungan: `BLITZ_MASTER_PORT`, `_BIND`, `_NAME`, `_MAX_CLIENTS`, `_RELAY_KBPS`,
`_STATS_INTERVAL`, `_IDENTITY`, `_RATINGS`, dan `_QUIET`. Server mencatat baris kesehatan secara berkala. Server
berhenti dengan rapi saat menerima Ctrl+C atau SIGTERM: ia memberi tahu client lalu menyimpan rating.

## Ringkasan API

| Tipe | Kegunaan |
|---|---|
| `OnlineClient` | `Connect`, `Update`, `CreateLobby`, `ListLobbies`, `JoinLobby`, `LeaveLobby`, `Chat`, `SetReady`, `SetLobbyData`, `StartGame`, `StartGameOnDedicatedServer`, `QuickMatch`, `CancelQuickMatch`, `ReportResult`; event `Welcomed`, `LobbyChanged`, `HostMigrated`, `LobbyListReceived`, `ChatReceived`, `MatchStarted`, `QuickMatchUpdated`, `RatingChanged`, `Error` |
| `MasterServer`, `MasterServerOptions`, `MasterServerStats` | `Update`, `Stats`, `GetRating`/`SetRating`/`Ratings`, event `Event` |
| `NatTransport`, `NatOptions`, `PeerLink`, `PeerIntroduction` | `Introduce`, `Update`, `ServerChannel`, `MasterAddress`, `Links`; status link Punching/Direct/Relayed/Failed |
| `SimulatedNatTransport`, `NatBehavior` | Router simulasi Open / RestrictedCone / Symmetric |
| `WireEndpoint`, `IEndpointCodec`, `UdpEndpointCodec`, `LoopbackEndpointCodec` | Endpoint yang netral terhadap transport |
| `LobbyInfo`, `LobbySummary`, `LobbyFilter`, `LobbyCreateOptions`, `MatchInfo`, `MatchPeer`, `OnlineError`, `QuickMatchStatus` | Tipe data |
| `Matchmaker`, `MatchmakerOptions`, `MatchTicket`, `EloRating` | Logika matchmaking yang bisa dipakai terpisah |

## Catatan performa

- `NatTransport` tidak melakukan alokasi per paket, karena antrean dan buffer kirimnya dialokasikan di awal. Relay
  menambah 9 byte per paket dan satu lompatan latensi.
- Pesan lobby kecil dan jarang dikirim, jadi alokasi string di sana tidak masalah.
- Master berjalan di satu thread. Daftar lobby dipecah per halaman agar muat dalam satu pesan.

## Keterbatasan

- **Cakupan uji.** Logika NAT sudah diuji dengan `SimulatedNatTransport` dan socket localhost sungguhan, tetapi
  belum dengan router rumahan nyata atau CGNAT. UPnP dan NAT-PMP belum didukung.
- **Kepercayaan.** Master memercayai `PlayerId` dan laporan hasil dari client. Pasang autentikasi sungguhan, misalnya
  tiket sesi Steam, sebelum rating dipakai untuk kompetisi.
- **Relay.** Relay bukan server TURN dan tidak terenkripsi ujung ke ujung, kecuali sesi game memakai `NetSecurity`.
- **Skala.** Hanya ada satu proses master, tanpa klaster. Lobby hilang saat master di-restart.
- **Shutdown rapi.** Jalur Ctrl+C/SIGTERM sudah diimplementasikan tetapi baru sebagian diuji. Dockerfile belum
  di-build di repo ini karena Docker tidak tersedia.

---

Blitz.Net — dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.
