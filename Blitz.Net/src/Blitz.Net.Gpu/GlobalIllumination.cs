using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Blitz.Net.Gpu.Interop;
using Blitz.Net.Graphics;
using Blitz.Net.Graphics.Lighting;

namespace Blitz.Net.Gpu;

/// <summary>How <see cref="GpuRenderBackend.Lighting"/> lights a <see cref="LightingSystem"/>.</summary>
public enum GpuLightingMode
{
    /// <summary>The classic light map: the same falloff, cones and 1D shadow maps as the CPU path.</summary>
    Classic,
    /// <summary>
    /// 2D global illumination with radiance cascades: lights and emissive sprites emit, walls block, light bleeds
    /// color and shadows soften with distance. Falls back to <see cref="Classic"/> (and then the CPU) when it fails.
    /// </summary>
    RadianceCascades,
}

/// <summary>Settings of <see cref="GpuLightingMode.RadianceCascades"/>.</summary>
public sealed class RadianceCascadesSettings
{
    /// <summary>Number of cascades; 0 (default) picks enough to cross the screen diagonal.</summary>
    public int Cascades { get; set; }

    /// <summary>Rays per probe in cascade 0: 4 (default, fast) or 16 (smoother, ~4× the memory).</summary>
    public int BaseRayCount { get; set; } = 4;

    /// <summary>Length of cascade 0's ray interval in GI pixels; each cascade above is 4× longer.</summary>
    public float IntervalLength { get; set; } = 1f;

    /// <summary>GI resolution divisor (1..4). 2 = half resolution.</summary>
    public int Downscale { get; set; } = 2;

    /// <summary>Multiplier for the computed light.</summary>
    public float Intensity { get; set; } = 1f;

    /// <summary>
    /// One-bounce strength (0 = off): walls re-emit last frame's light tinted by their own color in the target.
    /// Costs nothing extra but lags one frame.
    /// </summary>
    public float Bounce { get; set; }

    /// <summary>Radius of a light's emitter disc, in target pixels.</summary>
    public float SourceRadius { get; set; } = 5f;

    /// <summary>Width of occluder segments, in target pixels.</summary>
    public float OccluderWidth { get; set; } = 3f;

    /// <summary>
    /// Optional screen-sized texture of emitters (draw neon sprites into it): premultiplied RGB is radiance,
    /// alpha &gt; 0.1 marks the pixel as an emitter (it also blocks light).
    /// </summary>
    public Texture2D? EmissiveMap { get; set; }

    /// <summary>Multiplier for <see cref="EmissiveMap"/> radiance (HDR: values above 1 light the room more).</summary>
    public float EmissiveScale { get; set; } = 4f;

    /// <summary>Optional screen-sized occlusion mask drawn from sprites: alpha &gt; 0.5 blocks light.</summary>
    public Texture2D? OcclusionMask { get; set; }
}

public sealed unsafe partial class GpuRenderBackend
{
    private GpuGiLight[] _giLights = new GpuGiLight[16];
    private ResolvedLight[] _giResolved = new ResolvedLight[16];
    private Vector4[] _giOccluders = new Vector4[64];

    /// <summary>Lighting mode used by <see cref="Lighting"/>. Classic by default.</summary>
    public GpuLightingMode LightingMode { get; set; }

    /// <summary>Settings for <see cref="GpuLightingMode.RadianceCascades"/>.</summary>
    public RadianceCascadesSettings GlobalIllumination { get; } = new();

    /// <summary>Lights <paramref name="target"/> with radiance cascades. Returns false (and sets <see cref="LastError"/>) on failure.</summary>
    internal bool ApplyRadianceCascades(LightingSystem lighting, Texture2D target, Camera2D camera)
    {
        if (!EnsureTarget(target, out uint id)) return false;
        var s = GlobalIllumination;
        uint emissive = 0, mask = 0;
        if (s.EmissiveMap is { } em && (ReferenceEquals(em, target) || !EnsureTarget(em, out emissive))) return false;
        if (s.OcclusionMask is { } om && (ReferenceEquals(om, target) || !EnsureTarget(om, out mask))) return false;
        // EnsureTarget on the masks may have drained releases; the target id is stable.

        int n = lighting.GatherLights(camera, _giResolved);
        if (n > _giResolved.Length) { _giResolved = new ResolvedLight[n * 2]; n = lighting.GatherLights(camera, _giResolved); }
        if (_giLights.Length < n) _giLights = new GpuGiLight[_giResolved.Length];
        for (int i = 0; i < n; i++)
        {
            ref readonly var l = ref _giResolved[i];
            _giLights[i] = new GpuGiLight { Pos = new Vector4(l.ScreenPosition, l.ScreenRadius, 0), Color = new Vector4(l.Color, 0) };
        }

        var occ = CollectionsMarshal.AsSpan(lighting.Occluders);
        if (_giOccluders.Length < occ.Length) _giOccluders = new Vector4[occ.Length * 2];
        var view = camera.GetViewMatrix();
        for (int i = 0; i < occ.Length; i++)
        {
            var a = Vector2.Transform(occ[i].A, view);
            var b = Vector2.Transform(occ[i].B, view);
            _giOccluders[i] = new Vector4(a, b.X, b.Y);
        }

        var p = new GpuGiParams
        {
            Ambient = new Vector4(lighting.ResolveAmbient(), s.Intensity),
            Cascades = (uint)Math.Clamp(s.Cascades, 0, 8),
            BaseRays = s.BaseRayCount >= 16 ? 16u : 4u,
            Downscale = (uint)Math.Clamp(s.Downscale, 1, 4),
            Emissive = emissive,
            Mask = mask,
            Interval = Math.Max(0.25f, s.IntervalLength),
            Bounce = Math.Max(0, s.Bounce),
            SourceRadius = Math.Max(1, s.SourceRadius),
            OccluderWidth = Math.Max(1, s.OccluderWidth),
            EmissiveScale = s.EmissiveScale,
        };
        int rc;
        fixed (GpuGiLight* lp = _giLights)
        fixed (Vector4* op = _giOccluders)
            rc = GpuNative.bg_gi_apply(_gpu, id, &p, lp, (uint)n, op, (uint)occ.Length);
        if (rc != 0) return FailOperation(target, "global illumination");
        return Finish(target, id);
    }

    /// <summary>
    /// Copies the last GI fluence map computed for <paramref name="target"/> (GI resolution, linear RGBA floats) —
    /// for tests and tools. Returns null when GI has not run on it.
    /// </summary>
    public float[]? ReadGlobalIllumination(Texture2D target, out int width, out int height)
    {
        width = height = 0;
        if (_gpu == 0 || !_states.TryGetValue(target, out var st)) return null;
        uint w = 0, h = 0;
        if (GpuNative.bg_gi_read_fluence(_gpu, st.Id, null, 0, &w, &h) != 0) { Fail("GI readback"); return null; }
        var data = new float[w * h * 4];
        fixed (float* d = data)
            if (GpuNative.bg_gi_read_fluence(_gpu, st.Id, d, (uint)data.Length, &w, &h) != 0) { Fail("GI readback"); return null; }
        width = (int)w; height = (int)h;
        return data;
    }
}
