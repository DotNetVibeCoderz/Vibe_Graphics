using Blitz.Net.Samples.Shared;

namespace Blitz.Net.Samples.Demos;

/// <summary>Registers the demos built on Blitz.Net.VisualScripting.</summary>
public static partial class ModuleDemos
{
    static partial void RegisterVisualScripting()
    {
        DemoCatalog.Register(new DemoInfo("vscript", "Visual Scripting", "Visual Scripting: Turret & Doors", "Visual Scripting: Turret & Pintu",
            "Every rule of this little game is a blueprint-style graph run by the interpreter: the turret tracks you and fires a bullet prefab on a timer, " +
            "a pressure plate signals a door that opens for a few seconds (a coroutine delay), and a second door cycles on a timer. " +
            "The panel draws the selected graph and lights up nodes and links as they execute, using the debugger's counters.",
            "Setiap aturan game kecil ini adalah graph ala blueprint yang dijalankan interpreter: turret mengikutimu dan menembakkan prefab peluru dengan timer, " +
            "pelat tekan mengirim sinyal ke pintu yang terbuka beberapa detik (delay coroutine), dan pintu kedua membuka-tutup dengan timer. " +
            "Panel menggambar graph yang dipilih dan menyalakan node serta link saat dieksekusi, memakai penghitung dari debugger.",
            "WASD/arrows: move (idle = auto-pilot) · Tab or 1-4: show turret / switch / door / player graph",
            "WASD/panah: bergerak (diam = auto-pilot) · Tab atau 1-4: tampilkan graph turret / switch / pintu / pemain",
            "VisualScriptingDemo.cs", ["Event graphs", "Signals", "Coroutines", "Prefab spawning", "Functions", "Live node highlighting"],
            () => new VisualScriptingDemo()));
    }
}
