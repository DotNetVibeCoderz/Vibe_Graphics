using Blitz.Net.Samples.Shared;

namespace Blitz.Net.Samples.Demos;

/// <summary>Registers the demos built on Blitz.Net.AI (behavior, navigation, procedural generation, LLM dialogue).</summary>
public static partial class ModuleDemos
{
    static partial void RegisterAi()
    {
        DemoCatalog.Register(new DemoInfo("ai-agents", "AI", "AI Agents: Behavior Trees & Flow Fields", "Agen AI: Behavior Tree & Flow Field",
            "Guards share one behavior tree: they patrol, spot you in their vision cone, chase with A*, search your last known position, then return to their route. " +
            "A swarm of 140 critters follows a flow field. A live tree inspector shows each node's status every frame.",
            "Para penjaga memakai satu behavior tree yang sama: berpatroli, melihatmu di kerucut pandangnya, mengejar dengan A*, mencari di posisi terakhirmu, lalu kembali ke rutenya. " +
            "Kawanan 140 makhluk kecil mengikuti flow field. Inspektur pohon menampilkan status setiap node secara langsung.",
            "WASD: move · F: flow field arrows · Tab: inspect next guard · Hold left click: lure the swarm",
            "WASD: bergerak · F: panah flow field · Tab: periksa penjaga berikutnya · Tahan klik kiri: pancing kawanan",
            "AiAgentsDemo.cs", ["Behavior trees", "Blackboard", "A* pathfinding", "Path smoothing", "Flow fields", "Spatial hash", "Vision cones"],
            () => new AiAgentsDemo(), RunsInBrowser: true));

        DemoCatalog.Register(new DemoInfo("procgen", "AI", "Procedural Level Generation", "Pembuatan Level Prosedural",
            "Four seeded generators (BSP dungeon, cellular-automata caves, drunkard walk and Wave Function Collapse) rendered as a real tilemap with auto-tiled walls. " +
            "The level floods in from the spawn, then A* traces the route to the exit. Loot and monsters are scattered with Poisson-disk sampling.",
            "Empat generator ber-seed (dungeon BSP, gua cellular automata, drunkard walk, dan Wave Function Collapse) digambar sebagai tilemap sungguhan dengan dinding auto-tile. " +
            "Level muncul menyebar dari titik awal, lalu A* menelusuri rute ke pintu keluar. Koin dan monster disebar dengan Poisson-disk sampling.",
            "1-4: generator · R / click: new seed · Space: replay reveal",
            "1-4: pilih generator · R / klik: seed baru · Spasi: ulangi animasi",
            "ProceduralDemo.cs", ["BSP dungeon", "Cellular automata", "Drunkard walk", "Wave Function Collapse", "AutoTiler", "Poisson disk", "A*"],
            () => new ProceduralDemo(), RunsInBrowser: true));

        DemoCatalog.Register(new DemoInfo("npc-dialogue", "AI", "LLM NPC Dialogue", "Dialog NPC dengan LLM",
            "Walk up to an innkeeper, an herbalist or a blacksmith and ask anything. With an LLM provider configured (BLITZ_LLM_* variables) each NPC answers in character " +
            "with an emotion and an action, without ever blocking a frame. Without one, as in the browser, scripted offline replies take over.",
            "Datangi pemilik penginapan, peramu herbal, atau pandai besi lalu tanyakan apa saja. Bila penyedia LLM diatur (variabel BLITZ_LLM_*), setiap NPC menjawab sesuai karakternya " +
            "lengkap dengan emosi dan aksi, tanpa pernah menahan frame. Tanpa LLM, seperti di browser, jawaban offline yang sudah ditulis akan dipakai.",
            "WASD: walk · E: talk · Type + Enter: ask · 1-3: preset question · Esc: leave",
            "WASD: berjalan · E: bicara · Ketik + Enter: bertanya · 1-3: pertanyaan cepat · Esc: keluar",
            "NpcDialogueDemo.cs", ["DialogueSystem", "NPC personas", "Emotions & actions", "Async polling", "Offline fallback", "Typewriter text"],
            () => new NpcDialogueDemo(), RunsInBrowser: true));
    }
}
