using System.Numerics;
using System.Runtime.InteropServices;
using Blitz.Net.Gpu.Interop;
using Blitz.Net.Graphics;
using Blitz.Net.Graphics.Lighting;
using Blitz.Net.Graphics.PostProcessing;

namespace Blitz.Net.Gpu;

/// <summary>
/// GPU light map for <see cref="LightingSystem"/>: same lights (via <see cref="LightingSystem.GatherLights"/>), same
/// falloff, cone and 1D angular shadow-map math as the CPU path, rendered into a low-resolution Rgba16Float map and
/// composited with the same bilinear upsampling.
/// </summary>
internal sealed unsafe class GpuLighting(GpuRenderBackend backend) : ILightingBackend
{
    private ResolvedLight[] _resolved = new ResolvedLight[16];
    private GpuLightDesc[] _descs = new GpuLightDesc[16];

    public bool Apply(LightingSystem lighting, Texture2D target, Camera2D camera)
    {
        if (backend.LightingMode == GpuLightingMode.RadianceCascades && backend.ApplyRadianceCascades(lighting, target, camera)) return true;
        if (!backend.EnsureTarget(target, out uint id)) return false;
        int n = lighting.GatherLights(camera, _resolved);
        if (n > _resolved.Length)
        {
            _resolved = new ResolvedLight[n * 2];
            n = lighting.GatherLights(camera, _resolved);
        }
        if (_descs.Length < n) _descs = new GpuLightDesc[_resolved.Length];
        for (int i = 0; i < n; i++)
        {
            ref readonly var l = ref _resolved[i];
            _descs[i] = new GpuLightDesc
            {
                Screen = new Vector4(l.ScreenPosition, l.ScreenRadius, l.IsSpot ? 1 : 0),
                Color = new Vector4(l.Color, l.Falloff),
                Spot = new Vector4(l.Direction, l.HalfCone, l.EdgeSoftness, l.CastsShadows ? 1 : 0),
                World = new Vector4(l.WorldPosition, l.WorldRadius, 0),
            };
        }
        var parms = new GpuLightParams
        {
            Ambient = new Vector4(lighting.ResolveAmbient(), 0),
            Downscale = Math.Max(1, lighting.Downscale),
            Bins = Math.Max(8, lighting.ShadowBins),
            Softness = Math.Max(0, lighting.ShadowSoftness),
            CameraRotation = camera.Rotation,
            Zoom = camera.Zoom,
        };
        var occ = MemoryMarshal.Cast<Occluder, Vector4>(CollectionsMarshal.AsSpan(lighting.Occluders));
        int rc;
        fixed (GpuLightDesc* lp = _descs)
        fixed (Vector4* op = occ)
            rc = GpuNative.bg_lighting_apply(backend.Handle, id, &parms, lp, (uint)n, op, (uint)occ.Length);
        if (rc != 0) return backend.FailOperation(target, "lighting");
        return backend.Finish(target, id);
    }
}

/// <summary>
/// GPU versions of <see cref="BloomEffect"/> (dual-filter blur), <see cref="VignetteEffect"/>,
/// <see cref="ColorGradeEffect"/> and <see cref="ScanlineEffect"/>. Effects it does not know run on the CPU in
/// their place in the chain (the frame is read back first and uploaded again afterwards).
/// </summary>
internal sealed unsafe class GpuPostProcessing(GpuRenderBackend backend) : IPostProcessBackend
{
    private GpuPostEffect[] _effects = new GpuPostEffect[8];
    private int _count;

    public bool Apply(PostProcessor processor, Texture2D frame)
    {
        if (!backend.EnsureTarget(frame, out uint id)) return false;
        _count = 0;
        foreach (var e in processor.Effects)
        {
            if (!e.Enabled) continue;
            if (TryEncode(e, out var g))
            {
                if (_count == _effects.Length) Array.Resize(ref _effects, _count * 2);
                _effects[_count++] = g;
                continue;
            }
            // Unknown effect: flush what we have, run it on the CPU, continue on the GPU afterwards.
            if (!Flush(frame, id)) return false;
            if (!backend.ForceReadBack(frame, id)) return false;
            e.Apply(frame);
            frame.MarkDirty();
            if (!backend.EnsureTarget(frame, out id)) return false;
        }
        if (!Flush(frame, id)) return false;
        return backend.Finish(frame, id);
    }

    private bool Flush(Texture2D frame, uint id)
    {
        if (_count == 0) return true;
        int rc;
        fixed (GpuPostEffect* p = _effects) rc = GpuNative.bg_post_apply(backend.Handle, id, p, (uint)_count);
        _count = 0;
        return rc == 0 || backend.FailOperation(frame, "post effects");
    }

    private static bool TryEncode(IPostEffect e, out GpuPostEffect g)
    {
        g = default;
        switch (e)
        {
            case BloomEffect b:
                g.Kind = 1; g.P[0] = b.Threshold; g.P[1] = b.Intensity; g.P[2] = b.Radius; g.P[3] = b.Passes;
                return true;
            case VignetteEffect v:
                g.Kind = 2; g.P[0] = v.Strength; g.P[1] = v.Radius;
                return true;
            case ColorGradeEffect c:
                g.Kind = 3; g.P[0] = c.Brightness; g.P[1] = c.Contrast; g.P[2] = c.Saturation;
                g.P[3] = c.Tint.R / 255f; g.P[4] = c.Tint.G / 255f; g.P[5] = c.Tint.B / 255f;
                return true;
            case ScanlineEffect s:
                g.Kind = 4; g.P[0] = s.Strength;
                return true;
            default:
                return false;
        }
    }
}

public sealed unsafe partial class GpuRenderBackend
{
    internal bool FailOperation(Texture2D target, string what)
    {
        if (_states.TryGetValue(target, out var s)) s.HasTarget = false;
        return Fail(what);
    }

    /// <summary>Synchronous readback used when a CPU-only step needs the pixels mid-chain.</summary>
    internal bool ForceReadBack(Texture2D target, uint id)
    {
        int rc;
        fixed (uint* p = target.Pixels) rc = GpuNative.bg_target_read(_gpu, id, p, (uint)target.Pixels.Length);
        return rc == 0 || FailOperation(target, "readback");
    }
}
