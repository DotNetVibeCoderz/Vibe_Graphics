using Blitz.Net.Samples.Shared;

namespace Blitz.Net.Samples.Demos;

/// <summary>Registers the demos built on Blitz.Net.Physics (and, optionally, the Rust Rapier backend).</summary>
public static partial class ModuleDemos
{
    static partial void RegisterPhysics()
    {
        DemoCatalog.Register(new DemoInfo("platformer", "Physics", "Side-Scrolling Platformer", "Platformer Side-Scrolling",
            "A short level on an auto-tiled tilemap with parallax hills. The hero is a CharacterBody2D with coyote time, jump buffering and an animation state machine; collect coins (Area2D), push crates (RigidBody2D) and stomp patrolling slimes.",
            "Level singkat di atas tilemap auto-tile dengan bukit parallax. Sang hero adalah CharacterBody2D dengan coyote time, jump buffering, dan state machine animasi; kumpulkan koin (Area2D), dorong peti (RigidBody2D), dan injak slime yang berpatroli.",
            "Arrows/WASD: run · Space/Up: jump · R: restart", "Panah/WASD: lari · Spasi/Atas: lompat · R: ulang",
            "PlatformerDemo.cs", ["CharacterBody2D", "Coyote time", "Auto-tiling", "Area2D pickups", "Parallax", "SFX"],
            () => new PlatformerDemo()));

        DemoCatalog.Register(new DemoInfo("physics", "Physics", "Physics Playground", "Taman Bermain Fisika",
            "Rigid bodies on the raw IPhysicsWorld API: a crate pyramid, a pendulum and a jointed chain. Spawn boxes and balls, blast them apart, and hot-swap the running simulation between the managed solver and Rust Rapier.",
            "Benda tegar dengan API IPhysicsWorld langsung: piramida peti, bandul, dan rantai bersambung joint. Munculkan kotak dan bola, ledakkan, lalu tukar simulasi yang sedang berjalan antara solver managed dan Rust Rapier.",
            "Click: spawn · 1/2: box/ball · Right-click: blast · D: debug · N: backend · R: reset",
            "Klik: munculkan · 1/2: kotak/bola · Klik kanan: ledakan · D: debug · N: backend · R: ulang",
            "PhysicsPlaygroundDemo.cs", ["Rigid bodies", "Joints", "Raw IPhysicsWorld", "Managed / Rapier", "Debug draw"],
            () => new PhysicsPlaygroundDemo()));
    }
}
