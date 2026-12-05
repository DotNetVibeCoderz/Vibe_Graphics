using Blitz.Net.Samples.Shared;

namespace Blitz.Net.Samples.Demos;

/// <summary>Registers the demos built on Blitz.Net.Gpu (the Rust wgpu backend).</summary>
public static partial class ModuleDemos
{
    static partial void RegisterGpu()
    {
        DemoCatalog.Register(new DemoInfo("gpu", "Rendering", "GPU Backend (wgpu)", "Backend GPU (wgpu)",
            "50,000+ HDR additive glow sprites, GPU 2D lighting with pillar shadows, GPU bloom and a custom WGSL plasma material, all through the Rust wgpu backend. Press G to switch to the CPU rasterizer live and compare frame times; without a GPU it runs on the CPU and says so.",
            "50.000+ sprite glow aditif HDR, pencahayaan 2D di GPU dengan bayangan pilar, bloom GPU, dan material plasma WGSL kustom, semuanya lewat backend Rust wgpu. Tekan G untuk beralih ke rasterizer CPU secara langsung dan membandingkan waktu frame; tanpa GPU demo berjalan di CPU dan memberi tahu.",
            "G: CPU/GPU · Up/Down: ±10k sprites · B: bloom · L: lights · Mouse: lantern",
            "G: CPU/GPU · Atas/Bawah: ±10rb sprite · B: bloom · L: lampu · Mouse: lentera",
            "GpuDemo.cs", ["wgpu", "Instancing", "HDR + bloom", "GPU lighting", "WGSL material", "CPU fallback"],
            () => new GpuDemo(), RunsInBrowser: false));

        DemoCatalog.Register(new DemoInfo("shadergraph", "Rendering", "Shader Graph Materials", "Material Shader Graph",
            "Five materials built as node graphs with Blitz.Net.ShaderGraph (dissolve with an HDR edge, hologram, water, lava, toon outline), compiled to readable WGSL and drawn on a sprite by the GPU backend. The generated fn material is shown beside it; G switches to the CPU evaluator, which uses the same math.",
            "Lima material yang dibuat sebagai graf node dengan Blitz.Net.ShaderGraph (dissolve dengan tepi HDR, hologram, air, lava, toon outline), dikompilasi menjadi WGSL yang mudah dibaca dan digambar pada sprite oleh backend GPU. Fungsi material hasilnya ditampilkan di sampingnya; G beralih ke evaluator CPU yang memakai matematika yang sama.",
            "Left/Right or 1-5: material · G: GPU/CPU evaluator",
            "Kiri/Kanan atau 1-5: material · G: evaluator GPU/CPU",
            "ShaderGraphDemo.cs", ["Shader graph", "WGSL codegen", "Noise", "Dissolve", "CPU preview"],
            () => new ShaderGraphDemo(), RunsInBrowser: false));
        DemoCatalog.Register(new DemoInfo("gi", "Rendering", "Global Illumination", "Global Illumination",
            "Neon tubes in a dark maze lit by 2D radiance cascades on the GPU: colored light bleeds around corners, shadows soften with distance and walls bounce light. Press T to compare with classic point lights and shadow maps.",
            "Tabung neon di labirin gelap yang diterangi radiance cascades 2D di GPU: cahaya berwarna merembes ke balik tikungan, bayangan melembut seiring jarak, dan dinding memantulkan cahaya. Tekan T untuk membandingkan dengan lampu titik dan shadow map klasik.",
            "T: GI/classic · B: bounce · Mouse: light orb",
            "T: GI/klasik · B: pantulan · Mouse: bola cahaya",
            "GlobalIlluminationDemo.cs", ["Radiance cascades", "Emissive", "Soft shadows", "Bounce light", "HDR + bloom"],
            () => new GlobalIlluminationDemo(), RunsInBrowser: false));
    }
}
