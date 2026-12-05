# Visual scripting

Visual scripting Blitz.Net adalah bahasa graph node ala blueprint untuk logika game. Sebuah graph disimpan di file `*.bvs.json` dan tersusun dari node event yang memulai alur, link exec (alur) yang menentukan apa yang jalan berikutnya, dan link data yang membawa nilai bertipe. File yang sama bisa dijalankan dengan dua cara:

- **Diinterpretasi** oleh `VisualScriptNode`, di editor, saat play mode, maupun di game yang dirilis. Graph dikompilasi sekali menjadi daftar instruksi datar, dan dalam kondisi stabil tidak ada alokasi memori sama sekali.
- **Dikompilasi ke C#** oleh source generator Roslyn, yang menghasilkan satu subclass `Node` per graph. Jalur ini cocok untuk build Native AOT.

Kedua jalur berjalan di mesin yang sama dan menghasilkan jejak eksekusi yang identik; pengujian memeriksanya frame demi frame.

![Demo galeri: turret, pelat tekan, dan dua pintu yang semuanya dikendalikan graph. Panel menyalakan node dan link saat interpreter menjalankannya](../images/vscript-demo.png)

| Paket | Isinya |
|---|---|
| `Blitz.Net.VisualScripting` | Runtime (aman untuk AOT), model graph dan validator, serta source generator di `analyzers/dotnet/cs`, ditambah lem MSBuild di `buildTransitive` |
| `Blitz.Net.VisualScripting.Physics` | Event opsional *On Body Entered/Exited* untuk `CollisionObject2D`/`Area2D`. Runtime inti tidak bergantung pada modul physics. |
| `Blitz.Net.Editor.VisualScripting` | Panel **Visual Script** di editor (hanya JIT, sama seperti bagian editor lainnya) |

## Mulai cepat

**Menjalankan file secara interpretasi:**

```csharp
using Blitz.Net.VisualScripting;

var doc = VsRuntime.LoadFile("scripts/turret.bvs.json");
var turret = new VisualScriptNode(doc) { Position = new Vector2(200, 150) };
scene.Root.AddChild(turret);            // event OnReady / OnUpdate mulai jalan saat node siap
```

**Merujuk graph lewat nama.** Scene menyimpan `VisualScriptNode` sebagai nama tipe plus path graph, tanpa reflection:

```csharp
VsRuntime.RegisterGraph("vs/bullet", VsRuntime.LoadFile("scripts/bullet.bvs.json"));
VsRuntime.RegisterScene("bullet", PackedScene.Pack(prefabPeluru)); // untuk node Spawn Scene
var node = new VisualScriptNode { GraphPath = "vs/bullet" };       // atau path aset lewat Game.Assets
```

**Menyusun graph lewat kode.** `VsBuilder` menghasilkan data yang sama dengan isi file:

```csharp
var b = new VsBuilder("Spinner");
var update = b.Node("event.update", 0, 0);
var rotate = b.Node("scene.set_rotation", 220, 0);
var time = b.Node("time.total", 0, 120);
b.Exec(update, rotate).Link(time, "seconds", rotate, "rotation");
File.WriteAllText("spinner.bvs.json", VsRuntime.Serialize(b.Document));
```

**Mengompilasi ke C# (AOT).** Cukup referensikan paketnya. Setiap `**/*.bvs.json` di proyek menjadi `AdditionalFile`, dan `turret.bvs.json` menjadi kelas `$(RootNamespace).VisualScripts.TurretGraph`:

```csharp
var turret = new MyGame.VisualScripts.TurretGraph();   // CompiledVisualScript : Node2D
turret.VarRange = 300;                                 // variabel graph menjadi properti bertipe
```

Kelas hasil generator juga mendaftarkan dirinya ke `NodeRegistry` dengan nama kelasnya, sehingga bisa dipakai di dalam scene. Isi `<BlitzVisualScriptCompile>false</BlitzVisualScriptCompile>` untuk merilis versi interpretasi saja, atau `<BlitzVisualScriptNamespace>` untuk memilih namespace. Di dalam repositori ini, referensikan proyek generator dengan `OutputItemType="Analyzer" ReferenceOutputAssembly="false"` lalu import `src/Blitz.Net.VisualScripting/buildTransitive/Blitz.Net.VisualScripting.props`, seperti yang dilakukan `tests/Blitz.Net.VisualScripting.Tests`.

## Konsep utama

### Format file

```json
{
  "format": "blitz.visualscript", "version": 1, "name": "Turret", "seed": 1,
  "variables": [ { "name": "range", "type": "float", "value": "240" } ],
  "graph": {
    "nodes": [ { "id": "u", "type": "event.update", "x": 0, "y": 0 },
               { "id": "br", "type": "flow.branch", "x": 220, "y": 0, "inputs": { "cond": "true" } } ],
    "links": [ { "from": "u", "fromPin": "then", "to": "br", "toPin": "exec" } ],
    "comments": [ { "id": "c1", "text": "Bidik dan tembak", "x": 0, "y": -60, "w": 300, "h": 40 } ],
    "groups": [ { "id": "g1", "title": "Kendali tembak", "nodes": [ "br" ], "color": "#FFC400" } ]
  },
  "functions": [ { "name": "Fib", "inputs": [ { "name": "n", "type": "int" } ],
                   "outputs": [ { "name": "r", "type": "int" } ], "graph": { "nodes": [], "links": [] } } ]
}
```

- **Literal.** Literal (nilai awal variabel, input yang tidak tersambung di `inputs`, pengaturan node di `props`) ditulis sebagai string invarian. Angka dan boolean juga diterima.
  - Skalar: `true`, `42`, `1.5`.
  - Vektor: `3,4`.
  - Warna: `#RRGGBB` atau `#RRGGBBAA`.
  - List: `a;b;c`.
  - Referensi node: path relatif terhadap Self, atau `$self` / `$parent`.
- **Serialisasi.** JSON diproses lewat source generation System.Text.Json (`VsRuntime.Parse/Serialize/LoadFile/SaveFile`).

### Tipe dan konversi

Pin dan variabel bertipe: `bool`, `int`, `float`, `string`, `vector2`, `color`, `node`, `entity`, `any`, serta list `list<T>`. Pin exec bertipe `exec`.

| Dari → Ke | Aturan |
|---|---|
| Tipe sama, `list<T>` → `list<any>` | Identitas |
| `int` → `float`, apa pun → `string`, apa pun → `any` | Implisit (muncul sebagai petunjuk di link) |
| `any` → `T`, `list<any>` → `list<T>` | Dinamis: dicek saat runtime; jika tidak cocok, hasilnya nilai default |
| Selain itu (misalnya `float` → `int`) | Error validasi: pakai node seperti *To Int* |

### Validasi

`VsRuntime.Compile(doc)` (atau `GraphCompiler.Compile` dengan `IVsSignatureProvider` apa pun) tidak pernah melempar exception untuk graph yang salah. Hasilnya berupa diagnostik dengan kode, tingkat keparahan, serta fungsi, id node, dan pin tempat masalahnya.

| Kode | Arti |
|---|---|
| BVS001 | Tipe node tidak dikenal |
| BVS002 | Id node ganda atau kosong |
| BVS003 | Link ke node atau pin yang tidak ada |
| BVS004 | Tipe tidak cocok, atau pin exec disambung ke pin data |
| BVS005 | Output exec atau input data dengan lebih dari satu link |
| BVS006 | Input wajib belum tersambung |
| BVS007 | Literal tidak valid |
| BVS008 | Siklus data antar node pure |
| BVS009 | Node di tempat yang salah (event atau delay di dalam fungsi, node entry di luar fungsi) |
| BVS010 | Variabel atau fungsi tidak dikenal |
| BVS011 | Deklarasi variabel tidak valid |
| BVS012 | Fungsi tidak punya tepat satu node entry |
| BVS100, BVS101 | Peringatan: node yang tidak pernah jalan, atau sinyal tanpa nama |

Menjalankan graph yang masih ber-error akan melempar `VsCompileException`, lengkap dengan hasil kompilasinya.

### Model eksekusi

- **Instruksi.** Node event dan node impure menjadi *instruksi* sesuai urutan di file. Setiap output exec menyimpan targetnya sebagai `pc << 8 | entryPin`.
- **Node pure.** Node tanpa pin exec (matematika, getter) dievaluasi *saat dibutuhkan*. Sebelum sebuah instruksi jalan, node pure yang menjadi dependensinya dievaluasi dalam urutan tetap: penelusuran depth-first atas input-inputnya, mengikuti urutan pin. Seperti blueprint Unreal, node pure dijalankan ulang untuk setiap instruksi yang membacanya.
- **Return stack.** *Sequence* dan node perulangan minta dimasuki kembali ketika alur yang mereka mulai sudah selesai (`ReturnHere`). Mesin memakai return stack tetap berisi 256 entri.
- **Coroutine.** *Delay* dan *Wait Frames* menangguhkan alur yang sedang berjalan ke dalam *fiber* dari pool, lengkap dengan return stack-nya, lalu melanjutkannya di frame berikutnya.
  - Setiap aktivasi berdiri sendiri: delay yang dimulai tiap frame menghasilkan banyak fiber yang berjalan bersamaan.
  - Fiber tidak pernah dilanjutkan di frame yang sama dengan saat ia dibuat.
- **Urutan dalam frame.** Di `OnUpdate`, fiber yang sudah jatuh tempo dilanjutkan lebih dulu, baru kemudian event update (*On Update*, *On Input*, *On Timer*) dijalankan sesuai urutan file. *On Fixed Update* jalan di `OnFixedUpdate`.
- **Sinyal.** *Emit Signal* memicu *On Signal* di skrip-skrip pada sebuah node, baik node itu sendiri maupun anak langsungnya yang berupa skrip. *Broadcast Signal* melakukan hal yang sama untuk semua node dalam satu grup.
- **Event engine.** Modul engine memicu event bernama lewat `VisualScriptBase.RaiseEvent(key, value)`.
- **Self.** `SelfPath` (default `"."`) menentukan node yang dikendalikan skrip. Dengan `".."`, skrip yang menjadi anak bisa mengendalikan induknya.

### Fungsi

Fungsi adalah sub-graph dengan satu *Function Entry* (output-nya adalah input fungsi) dan sejumlah node *Return*. Node *Call Function* memanggilnya dari event graph maupun dari fungsi lain, dan rekursi diizinkan hingga 64 tingkat.

Fungsi selalu berjalan sampai selesai, sehingga node laten tidak boleh dipakai di dalamnya. Setiap pemanggilan mendapat slot dan state node yang baru, jadi *Do Once* di dalam fungsi akan reset di setiap pemanggilan.

### Debugging langsung

```csharp
var dbg = script.EnableDebugging();
dbg.SetBreakpoint("fire");            // id node (khusus instruksi)
dbg.Paused += d => Console.WriteLine($"berhenti di {d.PausedNodeId}");
// … game terus berdetak; selama pause, skrip tidak memproses event …
foreach (var pin in dbg.CapturePins("fire")) Console.WriteLine($"{pin.Pin} = {pin.Value}");
dbg.StepOver();                       // atau dbg.Continue(); keduanya berlaku di update berikutnya
```

- **Yang dipantau.**
  - `CurrentNodeId` adalah node yang sedang dieksekusi.
  - `NodeCounts` (per instruksi) dan `LinkCounts` (per link exec) hanya bertambah. Editor dan galeri membandingkannya antar frame untuk menyalakan link yang sedang dialiri.
- **Nilai pin.** Saat berhenti di breakpoint, input node tersebut dievaluasi untuk ditampilkan di inspektur, kecuali jika ada node random yang mengisinya, sehingga debugging tidak pernah menggeser urutan bilangan acak.

### Node kustom

Daftarkan deskriptor dan delegate. Tidak ada reflection sama sekali:

```csharp
VsNodeRegistry.Register(new VsNodeDefinition(
    new VsNodeInfo("game.heal", "Heal", "Game", "Menambah darah pemain.", VsNodeKind.Impure),
    s => s.ExecIn().In("amount", VsType.Int, "10").ExecOut(),
    static (ref VsContext c) => { Player.Health += c.I(0); return 0; }));   // kembalikan output exec yang dijalankan
```

`VsContext` menyediakan input bertipe (`B/I/F/V/C/S/N/L`), output (`OutF`…), `State(k)` per node, `ReturnHere`, `WaitSeconds`, `Self`, `Input`, `Random`, dan `EventArg`.

Node kustom hanya bisa diinterpretasi. Source generator hanya mengenal node bawaan, sehingga graph yang memakai node kustom dilewati dengan peringatan **BVSG002** dan tetap bisa dijalankan lewat `VisualScriptNode`.

### Event physics (opsional)

```csharp
Blitz.Net.VisualScripting.Physics.VsPhysics.Register();
```

Ini menambahkan *On Body Entered* dan *On Body Exited* (output `other: node`). Ini juga menambahkan binder yang meneruskan `CollisionObject2D.BodyEntered/BodyExited` dari Self skrip, atau dari induknya, ke skrip.

### Panel editor

![Panel Visual Script berhenti di breakpoint: petunjuk konversi di link, inspektur nilai pin, dan output sandbox](../images/editor-visualscript.png)

**View › Visual Script** (id panel `visualscript`) dipakai untuk mengedit file `.bvs.json`.

- **Membuka graph.** Pemilih graph menampilkan graph milik proyek beserta contoh-contoh bawaan.
- **Kanvas.**
  - Kanvas memakai `GraphCanvas` dari `Blitz.Net.Editor.Tools` yang bisa dipakai ulang, sehingga mendukung pan dan zoom serta punya minimap.
  - Klik kanan membuka menu tambah-node yang bisa dicari, dikelompokkan per kategori. Variabel dan fungsi muncul di sana sebagai entri *Get / Set / Call*.
  - Tarik dari sebuah pin untuk menyambungkan. Warna link mengikuti tipenya, dan konversi ditandai petunjuk seperti `int → float`.
  - *Comment* menambahkan kotak komentar, dan *Group* membingkai node yang dipilih.
- **Daftar samping.** Sisi kiri berisi daftar graph (event graph dan fungsi-fungsi, dengan tombol + untuk menambah) dan daftar variabel (nama, tipe, nilai awal).
- **Inspektur.** Inspektur di sisi kanan dipakai untuk mengedit pengaturan node dan input literal.
- **Problems.** Daftar masalah bisa diklik untuk melompat ke node terkait, dan error juga digambar di bawah node.
- **Undo.** Setiap perubahan adalah perintah snapshot di `UndoStack` milik SDK (Ctrl+Z / Ctrl+Y). Ctrl+S untuk menyimpan.
- **Debugging.**
  - *Simulate* menjalankan graph di scene sandbox yang berisi node "player" bergerak di grup `player`. Saat editor sedang play mode, panel justru terhubung ke skrip play mode yang `GraphPath` atau nama dokumennya cocok.
  - Klik titik di pojok kiri atas sebuah node (atau tekan F9) untuk memasang atau melepas breakpoint.
  - Saat breakpoint kena, play mode di-pause dan panel menampilkan *PAUSED AT* beserta nilai-nilai pin. *Continue* dan *Step* (F10) melanjutkan eksekusi.
  - Node yang aktif menyala amber dan link yang sedang dialiri ikut menyala.

Buat screenshot dengan `Blitz.Net.Editor --screenshot out.png --panel vscript`.

## Referensi node

| Kategori | Node (id tipe) |
|---|---|
| Events | `event.ready`, `event.update` (delta), `event.fixed_update`, `event.input` (action; pressed/released/down), `event.timer` (interval, repeat; count), `event.signal` (name; arg), `event.body_entered`/`event.body_exited` (adapter physics) |
| Flow | `flow.branch`, `flow.sequence` (count), `flow.for` (first..last inklusif), `flow.while` (batas iterasi, default 10000), `flow.foreach`, `flow.gate` (enter/open/close/toggle), `flow.do_once` (+reset), `flow.flip_flop`, `flow.delay`, `flow.wait_frames`, `flow.switch_int`, `flow.switch_string` (cases) |
| Matematika & logika | `math.add/sub/mul/div` (float, int, vector2), `math.mod`, `math.scale`, `math.compare` (lt, le, gt, ge, eq, ne untuk float, int, string, bool), `math.min/max/clamp/lerp`, `math.unary` (abs, sin, cos, sqrt, floor, ceil, round, sign, negate), `math.atan2`, `math.to_int`, `math.random_float/random_int` (`FastRandom` ber-seed), `logic.and/or/xor/not/select` |
| Vektor, string, warna, list | `vec.make/break/length/normalize/distance/dot/lerp/angle/from_angle`, `string.concat`, `color.make/lerp`, `list.get/count/add/clear` |
| Input & waktu | `input.axis`, `input.down`, `input.mouse`, `time.total` |
| Scene | `scene.self`, `scene.get_/set_position` (lokal/global), `get_/set_rotation`, `get_/set_scale`, `get_/set_visible`, `scene.move`, `scene.look_at`, `scene.find_node` (path, di-cache), `scene.find_in_group` (di-cache), `scene.is_valid`, `scene.spawn` (PackedScene), `scene.queue_free`, `scene.play_animation`, `scene.play_sound` (`IVsAudio`), `scene.emit_signal`, `scene.broadcast`, `debug.print` |
| Variabel & fungsi | `var.get`, `var.set`, `function.entry`, `function.return`, `function.call` |

## Ringkasan API

| API | Kegunaan |
|---|---|
| `VsDocument`, `VsGraphDef`, `VsNodeDef`, `VsLinkDef`, `VsVariableDef`, `VsFunctionDef`, `VsCommentDef`, `VsGroupDef` | Model file |
| `VsRuntime` | `Parse`/`Serialize`/`LoadFile`/`SaveFile`/`Clone`, `Compile`/`Validate`, `GetProgram` (di-cache per dokumen), `RegisterGraph`/`RegisterScene`, `Audio`, `AddBinder` |
| `VsBuilder` | Menyusun dokumen lewat kode (`Var`, `Node`, `Lit`, `Link`, `Exec`, `Chain`, `Comment`, `Group`, `BeginFunction`) |
| `GraphCompiler`, `VsCompilation`, `VsDiagnostic`, `VsProgramIR`, `VsOp` | Validasi dan lowering (dipakai bersama dengan generator) |
| `VsType`, `VsKind`, `VsConversions`, `VsLiteral`, `VsValue`, `VsList` | Tipe, aturan konversi, literal, dan nilai tanpa boxing |
| `VisualScriptBase` | Mesin bersama: `RaiseEvent`, `EmitSignal`, `SelfPath`, `InputOverride`, `Audio`, `Trace`, `Printed`, `TryGetVariable`/`TrySetVariable`, `EnableDebugging` |
| `VisualScriptNode` | Interpreter (`Document`, `GraphPath`, `Seed`, `Program`, `CapturePins`) |
| `CompiledVisualScript` | Kelas dasar untuk skrip hasil generator |
| `VsDebugger` | Breakpoint, `StepOver`, `Continue`, `BreakNext`, `NodeCounts`, `LinkCounts`, `CurrentNodeId`, `CapturePins` |
| `INodeDefinition`, `VsNodeDefinition`, `VsNodeRegistry`, `VsContext`, `VsNodeSignature` | Node kustom |
| `IVsAudio`, `IVsBinder` | Kait yang disambungkan oleh game (suara, event engine) |

## Catatan performa

- **Kondisi stabil tanpa alokasi.** Tiap instance punya frame slot `VsValue[]`, state node, dan variabelnya sendiri; programnya (delegate yang sudah di-bind dan tabel alur) dipakai bersama. Alur memakai return stack tetap, fiber coroutine diambil dari pool, dan pencarian node (`find_node`, `find_in_group`) di-cache. Sebuah tes menjalankan graph berisi loop, branch, delay, matematika vektor, `find_in_group`, `look_at`, dan variabel selama 600 frame, lalu memastikan skrip tidak menambah satu byte pun di atas scene tree kosong.
  - Pengecualian: node yang membuat string (*Concat*, *Print* untuk nilai non-string), *Spawn*, dan *Broadcast* (tree mengembalikan array grup) memang mengalokasikan memori.
- **Nilai cepat.** `VsValue` menyimpan angka, vektor, warna, dan entity secara inline (tanpa boxing). Interpreter memanggil satu delegate per node yang dipilih saat graph di-bind, sehingga operator dan tipe ditentukan sekali saja, bukan tiap frame.
- **Graph terkompilasi.** Graph hasil generator memakai field bertipe dan `switch` per instruksi, tanpa delegate dan tanpa `VsValue` kecuali untuk pin `any`. Pemanggilan fungsi memakai struct frame yang dialokasikan di stack.
- **Biaya debugging.** Penghitung debug hanya menambah satu increment array per node dan per link, dan hanya aktif selama debugger terpasang.

## Keterbatasan

- **Cakupan generator.** Generator hanya mengompilasi node bawaan. Graph yang memakai node kustom dilewati (BVSG002) dan harus diinterpretasi.
- **Breakpoint di fungsi.** Breakpoint hanya berlaku di event graph, tidak di dalam fungsi.
- **Event saat pause.** Event yang dipicu ketika skrip sedang berhenti di breakpoint akan dibuang. Breakpoint di dalam dispatch sinyal bersarang hanya menghentikan alur bersarang tersebut.
- **Literal list dipakai bersama.** Literal list pada input pin dipakai bersama oleh semua instance graph. Untuk list yang bisa diubah, pakai *variabel* list, yang dimiliki tiap instance.
- **`$parent` di graph terkompilasi.** Graph terkompilasi membaca `$parent` secara langsung, sedangkan interpreter menentukannya saat skrip mulai. Keduanya hanya berbeda jika skrip dipindah induknya saat sedang berjalan.
- **Asset browser.** Asset browser belum menampilkan file `.bvs.json` karena belum ada titik ekstensi untuk jenis aset baru. Buka graph lewat pemilih di panel.
- **Platform.** Panel editor hanya JIT, sama seperti editor. Runtime aman untuk AOT dan trimming, serta berjalan di browser.

---

Blitz.Net — dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.
