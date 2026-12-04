using Blitz.Net.Samples.Shared;

namespace Blitz.Net.Samples.Demos;

/// <summary>Registers the demos that only need the core engine.</summary>
public static class CoreDemos
{
    public static void Register()
    {
        DemoCatalog.Register(new DemoInfo("sprites", "Rendering", "Sprite Stress Test", "Uji Beban Sprite",
            "Thousands of rotating, tinted sprites rendered by the multithreaded software rasterizer.",
            "Ribuan sprite berputar dan berwarna, digambar oleh rasterizer software multithread.",
            "Hold click/Space: add 500 · Right-click/C: reset", "Tahan klik/Spasi: tambah 500 · Klik kanan/C: reset",
            "SpriteStressDemo.cs", ["SpriteBatch", "Parallel raster", "Struct arrays"], () => new SpriteStressDemo()));

        DemoCatalog.Register(new DemoInfo("lighting", "Rendering", "2D Lighting & Shadows", "Pencahayaan & Bayangan 2D",
            "Flickering torches, a spotlight and a mouse lantern with real-time soft shadows from tilemap occluders, plus bloom and vignette.",
            "Obor berkedip, lampu sorot, dan lentera mouse dengan bayangan lembut real-time dari tilemap, plus bloom dan vignette.",
            "Mouse: lantern · B: bloom · S: soft shadows · L: lighting", "Mouse: lentera · B: bloom · S: bayangan lembut · L: pencahayaan",
            "LightingDemo.cs", ["Point/Spot lights", "Shadow maps", "Bloom", "Vignette"], () => new LightingDemo()));

        DemoCatalog.Register(new DemoInfo("particles", "Effects", "Particle Systems", "Sistem Partikel",
            "Fire, smoke, rain, a magic ring and click-triggered fireworks — SIMD structure-of-arrays particles with additive glow.",
            "Api, asap, hujan, cincin sihir dan kembang api saat diklik — partikel SoA dengan SIMD dan cahaya aditif.",
            "Click: firework", "Klik: kembang api",
            "ParticlesDemo.cs", ["Emitters", "SIMD kernel", "Presets", "Bloom"], () => new ParticlesDemo()));

        DemoCatalog.Register(new DemoInfo("world", "World", "Infinite Tilemap World", "Dunia Tilemap Tak Terbatas",
            "Procedural terrain streamed chunk by chunk around the camera, with baked chunks, animated water/lava and live editing.",
            "Medan prosedural yang dimuat per chunk di sekitar kamera, dengan chunk ter-bake, air/lava animasi, dan editing langsung.",
            "WASD: fly · Shift: fast · Wheel/Q/E: zoom · Click: paint", "WASD: terbang · Shift: cepat · Roda/Q/E: zoom · Klik: lukis",
            "InfiniteWorldDemo.cs", ["Chunk streaming", "Chunk baking", "Animated tiles", "Procedural"], () => new InfiniteWorldDemo()));

        DemoCatalog.Register(new DemoInfo("animation", "Animation", "Animation Showcase", "Etalase Animasi",
            "A sprite character on an animation state machine with a speed blend tree, tween easing curves, and a keyframed cut-out skeleton.",
            "Karakter sprite dengan state machine animasi dan blend tree kecepatan, kurva easing tween, serta skeleton cut-out berbasis keyframe.",
            "A/D: walk · Shift: run · Space: jump", "A/D: jalan · Shift: lari · Spasi: lompat",
            "AnimationDemo.cs", ["State machine", "Blend tree", "Tweens", "Skeleton 2D", "Keyframes"], () => new AnimationDemo()));

        DemoCatalog.Register(new DemoInfo("ecs", "ECS", "ECS Boid Swarm", "Kawanan Boid ECS",
            "4,000+ flocking entities. Systems declare reads/writes; the scheduler parallelises them and each system runs over entities in parallel.",
            "4.000+ entitas berkawan. Sistem mendeklarasikan baca/tulis; scheduler menjalankannya paralel dan setiap sistem paralel per entitas.",
            "Hold left: attract · Right: scatter · Space: spawn 1000", "Tahan kiri: tarik · Kanan: sebar · Spasi: tambah 1000",
            "EcsSwarmDemo.cs", ["ECS", "Parallel systems", "Spatial grid", "Flocking"], () => new EcsSwarmDemo()));
    }
}
