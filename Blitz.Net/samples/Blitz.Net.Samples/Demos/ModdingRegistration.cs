using Blitz.Net.Samples.Shared;

namespace Blitz.Net.Samples.Demos;

/// <summary>Registers the demos built on Blitz.Net.Modding.</summary>
public static partial class ModuleDemos
{
    static partial void RegisterModding()
    {
        DemoCatalog.Register(new DemoInfo("modding", "Tools", "Modding: Mod Manager & Sandbox", "Modding: Pengelola Mod & Sandbox",
            "A small arena whose enemies, items and sprites come from data files, with four embedded mods layered over it by the virtual file system. " +
            "Elite Goblins retextures and rebalances through JSON merge patches; Wisp Swarm is a sandboxed visual script that spawns wisps through the game's mod API and makes them orbit the hero; " +
            "Turbo Gold runs away in an endless loop and is disabled by its instruction budget while the game keeps running; Player Spy is refused at load for using a node it has no permission for. " +
            "The in-game mod manager toggles mods live and shows load order, file conflicts and errors.",
            "Arena kecil yang musuh, item, dan sprite-nya berasal dari file data, dengan empat mod tertanam yang dilapiskan oleh virtual file system. " +
            "Elite Goblins mengganti tekstur dan menyeimbangkan ulang lewat JSON merge patch; Wisp Swarm adalah visual script ber-sandbox yang memunculkan wisp lewat API mod milik game dan membuatnya mengorbit sang pahlawan; " +
            "Turbo Gold terjebak loop tanpa akhir lalu dimatikan oleh batas instruksinya sementara game tetap berjalan; Player Spy ditolak saat dimuat karena memakai node tanpa izin. " +
            "Pengelola mod di dalam game menyalakan/mematikan mod secara langsung dan menampilkan urutan muat, konflik file, dan error.",
            "1-4 or click: toggle a mod · R: re-apply · WASD/arrows: move (idle = auto-pilot)",
            "1-4 atau klik: nyalakan/matikan mod · R: terapkan ulang · WASD/panah: bergerak (diam = auto-pilot)",
            "ModdingDemo.cs", ["Mod manifest", "Load order", "Virtual file system", "JSON merge patch", "Script sandbox", "Budgets", "Conflicts"],
            () => new ModdingDemo()));
    }
}
