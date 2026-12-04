# Blitz.Net.AI — AI Game, Navigasi, dan AI Generatif

`Blitz.Net.AI` adalah satu paket dengan empat namespace:

| Namespace | Isinya |
|---|---|
| `Blitz.Net.AI.Behavior` | Behavior tree, state machine, utility AI, steering, flocking, dan spatial hash |
| `Blitz.Net.AI.Navigation` | A* managed (mengimplementasikan `IGridPathfinder` dari core), flow field, penghalusan jalur, dan navmesh dengan algoritma funnel |
| `Blitz.Net.AI.Procedural` | Noise, gua, dungeon BSP, drunkard walk, Wave Function Collapse, dan Poisson disk (lihat [procedural.md](procedural.md)) |
| `Blitz.Net.AI.Llm` | Klien LLM (OpenAI, Azure OpenAI, DeepSeek, Anthropic), dialog NPC, generator level AI, asisten kode, dan prompt aset |

Paket ini aman untuk Native AOT dan trimming (tanpa reflection, JSON dibuat lewat source generator) dan berjalan di WebAssembly.

```xml
<PackageReference Include="Blitz.Net.AI" Version="0.1.0" />
```

---

## 1. Behavior

### Mulai cepat: behavior tree untuk penjaga

```csharp
using Blitz.Net.AI.Behavior;

static readonly BlackboardKey<bool> SeesPlayer = BlackboardKey<bool>.Create("seesPlayer");

var tree = new BehaviorTreeBuilder()
    .ReactiveSelector("root")
        .Sequence("attack")
            .Condition("lihat pemain", c => c.Blackboard.Get(SeesPlayer))
            .Cooldown(1.5f).Do("tebas", c => { c.AgentAs<Guard>().Swing(); return NodeStatus.Success; })
        .End()
        .Sequence("patroli")
            .Do("jalan ke waypoint", c => c.AgentAs<Guard>().MoveToWaypoint())   // Running sampai tiba
            .Wait(2f)
        .End()
    .End()
    .Build();

// Satu tree untuk banyak penjaga; setiap instance menyimpan state-nya sendiri.
var brain = tree.CreateInstance(agent: guard);
brain.Blackboard.Set(SeesPlayer, false);

// setiap frame
brain.Tick(time.Delta);
```

### Konsep utama

- **Status**: setiap node mengembalikan `Success`, `Failure`, atau `Running`. Node yang `Running` dilanjutkan pada tick berikutnya.
- **Definisi dipakai bersama, state per agen**: `BehaviorTree` bersifat immutable. `CreateInstance()` memberi tiap agen satu array `NodeState[]` yang datar, sehingga tick tidak mengalokasi memori dan ribuan agen bisa memakai satu tree yang sama.
- **Composite**: `Sequence` (AND, mengingat child yang sedang berjalan), `Selector` (OR, juga mengingat child yang berjalan), `ReactiveSelector` (memeriksa ulang prioritas yang lebih tinggi setiap tick dan menghentikan cabang di bawahnya), `Parallel(successPolicy, failurePolicy)` dengan `RequireOne`/`RequireAll`, dan `RandomSelector` (urutan diacak dengan seed).
- **Decorator** membungkus node berikutnya lalu tertutup otomatis: `Inverter`, `Succeeder`, `Repeat(count)`, `Retry(n)`, `Cooldown(detik)`, `TimeLimit(detik)`, `If(kondisi)`.
- **Leaf**: `Do(aksi)`, `Condition(predikat)`, `Wait(detik)`, `Succeed()`, `Fail()`, atau `BtNode` buatan sendiri lewat `Node(...)`.
- **Halt**: saat sebuah cabang disela (batas waktu habis, reactive selector, kondisi gagal), node yang sedang berjalan menerima `OnHalt`. Berikan callback `onHalt` ke `Do(...)` untuk menghentikan animasi atau melepas reservasi.
- **Blackboard**: key bertipe (`BlackboardKey<T>`) menyimpan nilai di slot bertipe, jadi tidak ada boxing. Blackboard bisa disambungkan ke `Parent` (misalnya memori bersama satu regu).
- **Debug**: `instance.GetSnapshot(list)` mengembalikan nama, kedalaman, status terakhir, dan apakah node dijalankan pada frame ini, siap dipakai untuk overlay editor. `ToDebugString()` menampilkannya sebagai teks berindentasi.

### State machine

```csharp
enum Mode { Idle, Chase, Attack }
var fsm = new StateMachine<Mode>(Mode.Idle);
fsm.Configure(Mode.Idle).Transition(Mode.Chase, () => seesPlayer);
fsm.Configure(Mode.Chase)
   .OnEnter(() => speed = 120)
   .OnUpdate(dt => MoveTowardsPlayer(dt))
   .Transition(Mode.Attack, () => inRange)
   .Transition(Mode.Idle, () => !seesPlayer, minTime: 0.5f);   // cegah bolak-balik
fsm.AnyTransition(Mode.Idle, () => stunned);
fsm.StateChanged += (from, to) => Log($"{from} -> {to}");
fsm.Update(dt);
fsm.RevertToPrevious();   // misalnya kembali setelah disela
```

### Utility AI

```csharp
var ai = new UtilityReasoner<Villager>();
ai.Add("makan", v => v.Eat())
  .Consider("lapar", v => v.Hunger, ResponseCurve.Quadratic)
  .Consider("punya makanan", v => v.Food > 0 ? 1 : 0, ResponseCurve.Threshold(0.5f));
ai.Add("tidur", v => v.Sleep()).Consider("lelah", v => v.Fatigue, ResponseCurve.Logistic(12, 0.6f));
ai.Think(villager);   // hitung skor, pilih (dengan inersia), lalu jalankan
```

Setiap consideration menerima input 0..1 yang dibentuk oleh `ResponseCurve` (linear, polinomial, logistik, step, sinus). Skor dikalikan dengan faktor kompensasi dari *Behavioral Mathematics for Game AI*, dan skor nol membatalkan aksi tersebut. `UtilitySelection.WeightedRandomTop` memilih acak di antara N skor tertinggi (memakai seed, jadi tetap deterministik).

### Steering dan flocking

```csharp
var agent = new SteeringAgent(position, maxSpeed: 120, maxForce: 400);
var force = Steering.Arrive(agent.Position, agent.Velocity, target, agent.MaxSpeed, slowingRadius: 80)
          + Steering.ObstacleAvoidance(agent.Position, agent.Velocity, obstacles, lookAhead: 60, agentRadius: 8, maxForce: 400);
agent.Integrate(force, dt);

// ribuan boid
var flock = new FlockSimulation(10_000, new FlockSettings { Bounds = new Rect(0, 0, 1920, 1080) });
flock.Settings.Target = mouseWorld;
flock.Step(dt);
foreach (var p in flock.Positions) batch.FillCircle(p, 1.5f, Color.Cyan);
```

Semua behaviour adalah fungsi murni yang mengembalikan gaya: `Seek`, `Flee`, `Arrive`, `Wander`, `Pursue`, `Evade`, `ObstacleAvoidance` (lingkaran), `Separation`, `Alignment`, `Cohesion`. `SpatialHash` menjawab query radius dalam O(jumlah tetangga) dan dibangun ulang tiap frame dengan counting sort.

---

## 2. Navigasi

```csharp
using Blitz.Net.Navigation;      // NavGrid, GridPoint, IGridPathfinder dari core
using Blitz.Net.AI.Navigation;

var grid = new NavGrid(64, 48) { CellSize = 16 };
grid.FillRect(10, 0, 2, 40, 0);         // dinding
grid.SetCost(30, 20, 4);                // lumpur

IGridPathfinder finder = new AStarPathfinder();
var path = new List<GridPoint>();
if (finder.FindPath(grid, new(1, 1), new(60, 40), path))
{
    var waypoints = new List<GridPoint>();
    PathSmoother.Smooth(grid, path, waypoints, maxCost: 1);   // string pulling hanya lewat medan murah
}

// Banyak unit, satu tujuan: flow field
var field = new FlowField(grid);
field.Compute(new GridPoint(60, 40));
Vector2 dir = field.SampleWorld(unit.Position);
if (field.IsStale) field.Compute(goal);   // grid berubah

// Jalur bebas sudut lewat navmesh yang dibangun dari grid
var mesh = NavMesh.FromGrid(grid);
var corners = new List<Vector2>();
mesh.FindPath(startWorld, goalWorld, corners);
```

**Aturan biaya** (sama dengan pathfinder Rust, dan keduanya harus menghasilkan biaya optimal yang identik): biaya 0 berarti terblokir; langkah lurus bernilai biaya sel tujuan; langkah diagonal bernilai √2 × biaya sel tujuan dan hanya boleh bila kedua tetangga ortogonalnya bisa dilewati (tidak boleh memotong sudut). `GridMoves.PathCost(grid, path)` menghitung biaya sebuah jalur dengan aturan ini.

| Tipe | Kegunaan |
|---|---|
| `AStarPathfinder` | `IGridPathfinder`; binary heap, buffer dengan generation stamp, `Heuristic` = `Auto` (octile/Manhattan dikali biaya sel termurah), `Euclidean`, atau `None` (Dijkstra). Ada `LastPathCost` dan `LastExpandedCount`. |
| `FlowField` | Integration field Dijkstra (`Integration`, `CostAt`) dan direction field (`GetDirection`, `NextCell`, `SampleWorld`); bisa memakai beberapa tujuan. |
| `PathSmoother` | `HasLineOfSight` (supercover, tanpa menyelip di sudut) dan `Smooth` (string pulling greedy). |
| `NavMesh` | Poligon cembung dan portal, `FromGrid` (menggabungkan sel berbiaya sama menjadi persegi panjang), `AddPolygon`/`AutoLink`/`Link`, A* antarpoligon, dan simple stupid funnel algorithm. |
| `GridMoves` | Aturan langkah dan `PathCost`. |

---

## 3. AI Generatif (`Blitz.Net.AI.Llm`)

### Menyiapkan provider

Semua fitur menerima `ILlmClient?`. Kalau nilainya `null`, fitur memakai jalur offline (dialog berskrip, level prosedural, template kode), sehingga game tidak pernah bergantung pada jaringan.

Cara termudah adalah memakai environment variable bersama `LlmClientFactory.FromEnvironment()`:

| Variabel | Arti |
|---|---|
| `BLITZ_LLM_PROVIDER` | `openai`, `azure`, `deepseek`, `anthropic`, `compatible` (server berformat OpenAI seperti Ollama atau vLLM), atau `none` |
| `BLITZ_LLM_ENDPOINT` | Base URL. Wajib untuk `azure` (contoh `https://my-resource.openai.azure.com`) dan `compatible` (contoh `http://localhost:11434/v1`) |
| `BLITZ_LLM_API_KEY` | API key |
| `BLITZ_LLM_MODEL` | ID model atau nama deployment Azure (contoh `gpt-5-mini`, `deepseek-chat`, `claude-opus-5-5`) |
| `BLITZ_LLM_WORKSPACE_ID` | Khusus Anthropic, untuk API key yang tidak terikat ke workspace |

```csharp
ILlmClient? llm = LlmClientFactory.FromEnvironment();

// atau secara eksplisit
var azure  = OpenAICompatibleClient.ForAzure("https://my-res.openai.azure.com", key, "gpt-5-mini"); // {endpoint}/openai/v1/chat/completions + header api-key
var openai = OpenAICompatibleClient.ForOpenAI(key, "gpt-5-mini");
var deep   = OpenAICompatibleClient.ForDeepSeek(key, "deepseek-chat");                              // https://api.deepseek.com
var claude = new AnthropicClient(new AnthropicClientOptions { ApiKey = key, Model = "claude-opus-5-5", Effort = "low" });

string text = await llm!.AskAsync("Kamu seorang bajak laut.", "Sapa pemain dalam satu kalimat.");
await foreach (var chunk in llm.StreamAsync(LlmRequest.From("Kamu seorang penyair.", "Nyanyikan satu bait pendek.")))
    Console.Write(chunk);
```

Catatan per provider:

- **Klien berformat OpenAI** memakai `max_completion_tokens` untuk model gpt-5 dan seri o, dan `max_tokens` untuk model lain. Jika server menolak salah satu parameter itu, atau menolak `temperature` kustom (model kelas gpt-5 hanya menerima nilai default), klien mencoba sekali lagi tanpa parameter tersebut lalu mengingatnya. Pilih header lewat `AuthStyle` (`Bearer` atau `ApiKeyHeader`). Model reasoning memakai sebagian anggaran token untuk penalaran tersembunyi, jadi beri `MaxTokens` yang longgar (default 4096). `ReasoningEffort` mengisi `reasoning_effort`.
- **AnthropicClient** memanggil Messages API (`/v1/messages`, `anthropic-version: 2026-10-21`) lewat HTTP langsung dengan JSON source-generated, tanpa SDK. Model default-nya `claude-opus-5-5`. Versi API ini tidak menerima `temperature`, jadi klien tidak mengirimnya. `Effort` (`low` sampai `max`) mengatur kedalaman berpikir dan latensi; `low` cocok untuk obrolan NPC. Untuk Opus 5.5, Opus 5, Sonnet 5.5, dan Fable 5.1/5.2, fallback penolakan di sisi server (`fallbacks: "default"`) aktif secara default; matikan dengan `ServerSideFallback = false`. Klien hanya mengembalikan blok `text` (blok thinking dilewati), dan `LlmResponse.IsRefusal` menandai `stop_reason: "refusal"`.
- Error dilempar sebagai `LlmException` berisi status HTTP dan pesan dari provider. API key tidak pernah muncul di pesan error.

### Dialog NPC

```csharp
var dialogue = new DialogueSystem(LlmClientFactory.FromEnvironment());
dialogue.World.Set("time_of_day", "malam");
dialogue.World.Set("player_gold", 12);

var mara = dialogue.Add(new NpcPersona
{
    Name = "Mara", Role = "pemilik penginapan Rusty Mug", Personality = "hangat tapi suka ingin tahu",
    SpeakingStyle = "kalimat pendek, memanggil semua orang 'sayang'",
    Facts = { "Kincir air terbakar minggu lalu.", "Orang asing berjubah merah menyewa loteng." },
    Actions = { "open_shop", "give_quest" },
});
mara.State.Set("mood", "lelah");

NpcReply reply = await dialogue.TalkAsync("Mara", "Ada kabar apa?");
ShowBubble(reply.Text);
PlayEmote(reply.Emotion);                 // salah satu dari persona.Emotions
if (reply.Action == "open_shop") OpenShop();
```

- System prompt berisi persona, fakta yang diketahui NPC (model diminta tidak mengarang fakta lain), state dunia dan state NPC, serta ringkasan percakapan sebelumnya.
- Model menjawab dalam JSON (`say`, `emotion`, `action`, `tags`). `NpcAgent.ParseReply` juga menerima teks biasa dengan tag seperti `[emotion: happy]`. Emosi yang tidak dikenal menjadi `neutral`, dan aksi yang tidak diizinkan dibuang.
- `ConversationMemory` menyimpan giliran terakhir apa adanya. Jika riwayat melewati `TokenBudget`, giliran lama dilipat menjadi ringkasan, oleh LLM bila tersedia atau dengan ringkasan ekstraktif bila tidak.
- **Fallback offline**: setiap NPC punya `DialogueTree` (pilihan dicocokkan lewat kata kunci). Tree default dibuat dari fakta persona, atau kamu bisa memberikan tree sendiri. Error provider, penolakan, dan jawaban kosong juga memakai fallback (`reply.FromFallback`, `reply.Error`).

### Generator level AI

```csharp
var gen = new AiLevelGenerator(llm);   // llm boleh null -> prosedural
GeneratedLevel level = await gen.GenerateAsync(new LevelRequest { Width = 40, Height = 24, Theme = "kripta banjir", Difficulty = 3, Seed = 7 });
// level.Source: Llm, LlmRepaired, atau Procedural; level.Issues menjelaskan alasannya
NavGrid nav = level.Grid.ToNavGrid(16);
```

Model wajib mengembalikan JSON ketat: `{"legend": {...}, "rows": ["#####", ...]}` dengan karakter `# . S E D ~ T M` (dinding, lantai, spawn, exit, pintu, air, harta, monster). Setiap hasil divalidasi: ukuran, karakter yang diizinkan, tepi tertutup, tepat satu `S` dan satu `E`, dan semua sel yang bisa dilewati terjangkau dari `S`. Hasil yang tidak valid diperbaiki (baris ditambah atau dipotong, karakter asing dijadikan dinding, wilayah terpisah disambung dengan koridor, spawn dan exit ditempatkan) atau diminta ulang dengan umpan balik. Kalau tetap gagal, generator beralih ke level prosedural deterministik yang dipilih sesuai tema (gua, organik, atau dungeon).

### Asisten kode

```csharp
var assistant = new AiCodeAssistant(llm);
CodeAssistantResult r = await assistant.GenerateAsync("pesawat top-down yang menembak asteroid dengan mouse");
File.WriteAllText("ShipGame.cs", r.Code);
```

Prompt-nya menyertakan cheat-sheet API publik engine yang tertanam di paket (`AiCodeAssistant.CheatSheet`), jadi kode yang dihasilkan memakai tipe yang memang ada. Saat offline, asisten mengembalikan template `Game` yang bisa langsung dijalankan. CLI nantinya menyediakan fitur ini sebagai `blitz ai "..."`.

### Prompt aset

```csharp
var prompts = new AiAssetPrompts(AssetStyle.PixelArt16);
AssetPrompt sheet = prompts.SpriteSheet("ksatria", ["idle", "jalan", "serang"], framesPerRow: 6, frameSize: 64);
AssetPrompt tile  = prompts.Tile("batu jalan berlumut", 32);
var layers        = prompts.ParallaxLayers("hutan pinus berkabut saat senja");
// kirim sheet.Prompt / sheet.NegativePrompt ke model gambar apa pun; Width/Height/TransparentBackground sudah terisi
```

Kelas ini hanya menyusun prompt teks dan tidak pernah memanggil API gambar. Memakai satu `AssetStyle` yang sama membuat seluruh set aset tetap konsisten.

---

## Ringkasan API

| Tipe | Namespace | Kegunaan |
|---|---|---|
| `BehaviorTreeBuilder`, `BehaviorTree`, `BehaviorTreeInstance` | Behavior | Membangun, berbagi, dan menjalankan behavior tree |
| `BtNode`, `CompositeNode`, `DecoratorNode`, `NodeState` | Behavior | Node kustom |
| `Blackboard`, `BlackboardKey<T>` | Behavior | Memori agen bertipe tanpa boxing |
| `StateMachine<TState>` | Behavior | FSM berbasis enum dengan transisi dan riwayat |
| `UtilityReasoner<T>`, `UtilityAction<T>`, `ResponseCurve` | Behavior | Utility AI |
| `Steering`, `SteeringAgent`, `FlockSimulation`, `SpatialHash` | Behavior | Gerak, kerumunan, dan query tetangga |
| `AStarPathfinder`, `FlowField`, `PathSmoother`, `NavMesh`, `GridMoves` | Navigation | Pencarian jalur |
| `ILlmClient`, `LlmRequest`, `LlmResponse`, `ChatMessage` | Llm | Chat yang tidak terikat provider |
| `OpenAICompatibleClient`, `AnthropicClient`, `LlmClientFactory` | Llm | Provider |
| `NpcAgent`, `NpcPersona`, `DialogueSystem`, `DialogueTree`, `ConversationMemory`, `GameStateContext` | Llm | Dialog NPC |
| `AiLevelGenerator`, `LevelRequest`, `GeneratedLevel` | Llm | Level dari LLM dengan validasi dan fallback |
| `AiCodeAssistant`, `AiAssetPrompts`, `AssetStyle` | Llm | Prompt kode dan aset gambar |

## Catatan performa

- `BehaviorTreeInstance.Tick` dan `AStarPathfinder.FindPath` tidak mengalokasi memori setelah warm-up, dan hal ini diuji. A* memakai generation stamp alih-alih mengosongkan array, serta binary heap dengan lazy deletion.
- Di CPU desktop, satu langkah `FlockSimulation` butuh sekitar 0,8 ms untuk 2.000 boid dan sekitar 4 ms untuk 10.000 boid. Kecepatan disimpan dalam double buffer dan update berjalan lewat `JobScheduler`, sehingga hasil paralel dan serial sama persis. Di WebAssembly simulasi berjalan di satu thread.
- Pada grid 256×256 dengan 25% rintangan, A* dari sudut ke sudut butuh sekitar 10 ms dan satu flow field penuh sekitar 19 ms. Hitung ulang flow field hanya saat `IsStale` bernilai true atau tujuan berpindah.
- `SpatialHash` bekerja paling baik bila ukuran sel mendekati radius query.
- Panggilan LLM bersifat async dan tidak pernah memblokir game loop. Mulai dari `Update`, lalu terapkan hasilnya ketika task selesai.

## Keterbatasan

- `ParallelNode` mendukung paling banyak 64 child dan `RandomSelectorNode` paling banyak 256. Satu instance node hanya boleh muncul sekali dalam satu tree.
- Heuristik A* dikali biaya sel termurah, yang di-cache per `NavGrid.Version`. Jika kamu menulis langsung ke `NavGrid.Costs`, panggil `SetCost` (atau buat pathfinder baru) supaya cache diperbarui.
- `NavMesh.FromGrid` menghasilkan persegi panjang (4-arah). A*-nya berjalan antarpoligon, jadi jalurnya terpendek di dalam koridornya tetapi tidak dijamin optimal secara global. Mesh poligon umum harus cembung dan tersambung lewat sisi yang sama.
- Penghalusan jalur hanya memeriksa apakah sel bisa dilewati (pakai `maxCost` pada grid berbobot).
- Klien LLM mencakup chat completion dan streaming teks. Klien belum mendukung tool calling atau gambar. Estimasi token untuk memangkas memori bersifat kira-kira (sekitar 4 karakter per token).
- Keluaran LLM tidak deterministik. Pakai jalur offline atau fallback prosedural bila butuh hasil yang bisa direproduksi.

---

Blitz.Net — dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.
