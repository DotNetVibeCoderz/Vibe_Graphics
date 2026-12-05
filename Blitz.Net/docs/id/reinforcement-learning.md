# Reinforcement learning (Blitz.Net.RL)

`Blitz.Net.RL` menghubungkan game Blitz.Net dengan **RLNet** (`Gravicode.RLNet` 0.3.0), library reinforcement
learning untuk .NET tanpa dependensi tambahan, dengan PPO, A2C, dan DQN.

- Anda menjelaskan game Anda sebagai `IBlitzEnvironment`.
- Anda melatihnya secara headless dengan langkah tetap, sekaligus dalam satu panggilan atau sedikit demi sedikit setiap
  frame selagi game tetap dirender.
- Anda menjalankan policy hasil latihan di dalam scene dengan `RlAgentNode`.
- Policy yang sama bisa dipakai sebagai **bot playtest**, yang melaporkan apakah level bisa diselesaikan, seberapa luas
  level dijelajahi, dan di mana bot macet.

![Demo agen RL](../images/demo-rl.png)

## Mulai cepat

```csharp
using Blitz.Net.RL;

// 1. Jelaskan game Anda.
public sealed class Chase : IBlitzEnvironment
{
    public string Name => "Chase";
    public int ObservationSize => 4;
    public int ActionCount => 4;
    public bool IsTerminal => _caught;
    public void Reset(int seed) { /* letakkan objek hanya dengan `seed` */ }
    public void BuildObservation(Span<float> o) { /* posisi relatif, diskalakan ke [-1, 1] */ }
    public void ApplyAction(int action) => _move = action;
    public void Advance(float dt) { /* satu langkah simulasi tetap */ }
    public float CollectReward() { var r = _reward; _reward = 0; return r; }
    // ...
}

// 2. Latih (headless, 8 salinan dijalankan bersamaan).
var spec = new PolicySpec(observationSize: 4, actionCount: 4) { HiddenSizes = [32, 32] };
var result = RlTrainer.Train(() => new Chase(), spec, new RlTrainingOptions
{
    Copies = 8, MaxSteps = 100_000, SolveThreshold = 0.9f,
    Environment = new BlitzEnvironmentOptions { StepsPerDecision = 4, MaxEpisodeSteps = 300 },
});
result.Policy.Save("chase.rlnet");                 // format checkpoint RLNet

// 3. Jalankan di game.
var brain = RlPolicy.Load("chase.rlnet", spec);
npc.AddChild(new RlAgentNode
{
    Policy = brain, DecisionInterval = 4 / 60f,
    ObservationBuilder = o => npcLogic.Observe(o),
    ActionHandler = a => npcLogic.Act(a),
});
```

Melatih secara langsung selagi game dirender, seperti yang dilakukan demo galeri:

```csharp
var session = new RlTrainingSession(() => new Chase(), spec, new RlTrainingOptions { Copies = 8 });
// setiap frame:
session.StepFor(TimeSpan.FromMilliseconds(8));     // atau session.Step(64) untuk jatah tetap
float avg = session.AverageReturn;                  // EpisodeReturns berisi seluruh kurva
```

Playtest sebuah level:

```csharp
var report = PlaytestBot.Run(() => new MyLevel(), brain, new PlaytestOptions { Episodes = 50, Bounds = new Rect(0, 0, 40, 20) });
Console.WriteLine(report);   // "47/50 completed (94%), coverage 81%, 2 stuck point(s) ..."
report.RenderHeatmap(8).SavePng("coverage.png");
```

## Konsep utama

- **`IBlitzEnvironment`** punya lima tugas:
  - `Reset(seed)`
  - `BuildObservation(span)`
  - `ApplyAction(int)`
  - `Advance(dt)`, satu langkah tetap
  - `CollectReward()` dan `IsTerminal`

  Gunakan hanya seed sebagai sumber acak, agar setiap episode bisa diputar ulang persis.
- **`SceneTreeEnvironment`** adalah kelas dasar untuk environment yang dibangun dari `SceneTree`. Pohonnya dibangun
  ulang saat reset dan dijalankan dengan `FixedUpdate` dan `Update`, tanpa pernah digambar.
- **`BlitzRlEnvironment`** menyesuaikan `IBlitzEnvironment` ke `IDiscreteEnvironment` milik RLNet.
  - Ia menerapkan `StepsPerDecision` (frame skip) dan menjumlahkan reward selama langkah-langkah itu.
  - Pemisahan terminated/truncated dari RLNet dihormati. Batas waktu hanya memotong episode (truncate), tidak
    pernah mengakhirinya (terminate), sehingga target value tetap benar.
- **Training tervektorisasi.** `RlTrainingSession` membungkus `DiscreteVectorEnvironment` milik RLNet, sehingga satu
  kali lintasan jaringan memilih aksi untuk semua salinan.
  - `Parallel` menjalankan salinan di thread pekerja. Pakai hanya bila satu langkah memang mahal, misalnya fisika.
  - Langkah paralel otomatis dimatikan bila `JobScheduler.Enabled` bernilai false, seperti di browser.
- **`PolicySpec`** mencatat hal yang tidak disimpan checkpoint RLNet: algoritma (Ppo, A2C, atau Dqn), ukuran layer,
  dan hyper-parameter.
  - `RlPolicy.Load(path, spec)` membangun ulang jaringan lalu memulihkan checkpoint.
  - Bentuk yang tidak cocok melempar `InvalidDataException` sebelum ada yang berubah.
  - Checkpoint-nya adalah file `.rlnet` milik RLNet sendiri, jadi konsol RLNet juga bisa membukanya.
- **Inferensi deterministik.** `RlPolicy.Act(obs)` mengembalikan aksi yang paling mungkin menurut policy. Tidak ada
  pengacakan dan tidak ada alokasi, sehingga observasi yang sama selalu menghasilkan aksi yang sama: replay dan NPC
  bisa direproduksi, begitu pula playtest.
  - `RlAgentNode.Deterministic = false` memakai sampling, agar NPC yang berbagi satu policy tidak bergerak persis sama.
  - Training dengan seed yang sama juga bisa direproduksi; ada test yang memeriksanya.
- **Policy NPC.** Latih sekali, kirim file `.rlnet` bersama game, lalu biarkan `RlAgentNode` setiap NPC merujuk ke satu
  `RlPolicy` bersama.
  - Scene menyimpan `PolicyPath` dan spec node, lalu memuat ulang checkpoint lewat `AssetManager` milik scene.
  - `RlAgentNode` terdaftar di `NodeRegistry` secara otomatis, lewat module initializer tanpa reflection.
- **Bot playtest.** Environment mengimplementasikan `IPlaytestProbe`: `AgentPosition`, `LevelCompleted`, dan
  `IsWalkable` (opsional). `PlaytestBot.Run` melaporkan:
  - tingkat penyelesaian dan rata-rata jumlah keputusan sampai selesai
  - grid cakupan beserta heatmap
  - titik macet, yaitu tempat agen bertahan dalam radius `StuckRadius` selama `StuckDecisions` keputusan

  `TrainAndPlaytest` melatih lalu langsung menjalankan playtest dalam satu panggilan.

## Ringkasan API

| Tipe | Fungsi |
|---|---|
| `IBlitzEnvironment`, `BlitzEnvironmentOptions` | Kontrak game dan cara menjalankannya (langkah tetap, frame skip, batas episode) |
| `BlitzRlEnvironment` | Adapter ke `IDiscreteEnvironment` RLNet |
| `SceneTreeEnvironment` | Kelas dasar untuk environment headless berbasis scene |
| `PolicySpec`, `RlPolicy` | Bentuk jaringan, `Act`, `Save`/`Load`, `ToBytes`/`FromBytes` |
| `RlTrainingSession` | Training tervektorisasi bertahap: `Step`, `StepFor`, `EpisodeReturns`, `AverageReturn`, `EpisodeCompleted` |
| `RlTrainer` | `Train` (memblokir), `Run(session)`, `Evaluate` (rata-rata return deterministik) |
| `RlAgentNode` | Menjalankan policy di scene secara berkala; bisa diserialisasi |
| `PlaytestBot`, `PlaytestOptions`, `PlaytestReport`, `IPlaytestProbe`, `StuckPoint` | Playtest |

## Catatan performa

- Arena koin di galeri berlatih sekitar **40.000 transisi per detik** di satu core desktop, dengan PPO, jaringan
  [24, 24], dan 8 salinan. Policy yang bagus (rata-rata return sekitar 18) tercapai dalam kira-kira 3 detik.
- Loop langkahnya tidak mengalokasikan memori. Observasi disalin ke buffer yang dipakai ulang, dan lintasan maju dan
  mundur RLNet bebas alokasi. Hanya episode yang selesai yang menambah entri ke `EpisodeReturns`.
- Untuk training langsung, `StepFor(budget)` menjaga frame rate tetap stabil. Rollout yang lebih panjang
  (`RolloutLength` milik PPO) berarti update yang lebih jarang tetapi lebih lama, dan itu bisa membuat frame tersendat.
  Atur ukuran rollout dan anggaran waktu secara bersamaan.
- RLNet sepenuhnya managed dan memakai SIMD `Vector<T>`, jadi bisa berjalan di browser (WASM) tanpa kode native. Di
  sana lebih lambat, jadi gunakan anggaran yang kecil untuk training langsung.

## Keterbatasan

- Hanya aksi diskret yang didukung (PPO, A2C, DQN). Agen kontinu RLNet (SAC, TD3, PPO kontinu) belum dibungkus.
- `PolicySpec` harus disimpan bersama checkpoint. Checkpoint RLNet hanya menyimpan bobot, bukan arsitektur.
- Observasi berupa piksel tidak didukung. Vektor fitur jauh lebih efektif untuk ukuran jaringan sekecil ini.
- Playtest hanya mencakup apa yang dilakukan policy. Ia hanya bisa membuktikan bahwa level *bisa* diselesaikan, bukan
  bahwa level itu seru. Deteksi macet bersifat heuristik, berdasarkan radius dan durasi.
- Policy pra-latih untuk demo RL disimpan sebagai base64 di `AiContentRegistration.cs`, karena proyek samples hanya
  menyematkan source demo. Game sungguhan sebaiknya mengirim file `.rlnet` sebagai aset.

---
Blitz.Net — dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.
