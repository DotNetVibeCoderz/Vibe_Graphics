namespace Blitz.Net.Gpu;

/// <summary>Which graphics APIs wgpu may use. <see cref="Default"/> means DX12 on Windows, Vulkan/Metal/GL elsewhere.</summary>
[Flags]
public enum GpuBackends
{
    Default = 0,
    Vulkan = 1,
    Metal = 2,
    Dx12 = 4,
    Gl = 8,
}

/// <summary>How an HDR target is mapped to displayable 0..1 values on readback and present.</summary>
public enum GpuToneMapping
{
    /// <summary>Clamp to 1 (identical to the CPU path's saturation).</summary>
    Clamp,
    /// <summary>Reinhard <c>c / (1 + c)</c>.</summary>
    Reinhard,
    /// <summary>ACES filmic curve (Narkowicz fit).</summary>
    Aces,
}

/// <summary>When rendered pixels are copied back into the CPU <see cref="Graphics.Texture2D"/>.</summary>
public enum GpuReadbackMode
{
    /// <summary>After every GPU operation the target's pixels are read back (waits for the GPU). Drop-in correct.</summary>
    Synchronous,
    /// <summary>
    /// No readback per operation; call <see cref="GpuRenderBackend.EndFrame"/> once per frame. It writes the
    /// PREVIOUS frame into the target (one frame of latency) through two staging buffers, so the CPU never
    /// waits for the frame it just submitted. Frames must start with a full clear or full redraw.
    /// </summary>
    Deferred,
    /// <summary>Never read back: the frame is shown with <see cref="GpuPresenter"/> or <see cref="BlitzGpuWindow"/>.</summary>
    None,
}

/// <summary>Adapter preference.</summary>
public enum GpuPowerPreference
{
    HighPerformance,
    LowPower,
}

/// <summary>Settings for <see cref="GpuRenderBackend.CreateOrNull"/>.</summary>
public sealed record GpuOptions
{
    public GpuPowerPreference PowerPreference { get; init; } = GpuPowerPreference.HighPerformance;

    /// <summary>Use the software adapter (WARP on Windows, llvmpipe/lavapipe on Linux). Env var BLITZ_GPU_FALLBACK=1 does the same.</summary>
    public bool ForceFallbackAdapter { get; init; }

    public GpuBackends Backends { get; init; } = GpuBackends.Default;

    /// <summary>
    /// Render into Rgba16Float targets: additive light and glow can exceed 1 and feed bloom, and are tone mapped
    /// on readback/present. Off by default so the output matches the CPU rasterizer exactly (8-bit targets
    /// saturate per draw like the CPU does).
    /// </summary>
    public bool Hdr { get; init; }

    public GpuToneMapping ToneMapping { get; init; } = GpuToneMapping.Clamp;

    /// <summary>Multiplier applied before tone mapping (HDR only).</summary>
    public float Exposure { get; init; } = 1f;

    public GpuReadbackMode Readback { get; init; } = GpuReadbackMode.Synchronous;
}

/// <summary>The graphics API behind the adapter.</summary>
public enum GpuApi
{
    Unknown,
    Vulkan,
    Metal,
    Dx12,
    Gl,
    WebGpu,
}

/// <summary>Kind of adapter.</summary>
public enum GpuDeviceType
{
    Other,
    IntegratedGpu,
    DiscreteGpu,
    VirtualGpu,
    /// <summary>Software rasterizer (WARP, llvmpipe).</summary>
    Cpu,
}

/// <summary>Describes the adapter a <see cref="GpuRenderBackend"/> runs on.</summary>
public sealed record GpuInfo(string AdapterName, GpuApi Api, GpuDeviceType DeviceType, uint VendorId, uint DeviceId, bool Hdr)
{
    /// <summary>True for software adapters (WARP, llvmpipe): correct but slow.</summary>
    public bool IsSoftware => DeviceType == GpuDeviceType.Cpu;

    /// <summary>Short API name for HUDs: "DX12", "Vulkan", "Metal", "GL".</summary>
    public string ApiName => Api switch
    {
        GpuApi.Dx12 => "DX12",
        GpuApi.Vulkan => "Vulkan",
        GpuApi.Metal => "Metal",
        GpuApi.Gl => "GL",
        GpuApi.WebGpu => "WebGPU",
        _ => "?",
    };

    public override string ToString() => $"{AdapterName} ({ApiName})";
}
