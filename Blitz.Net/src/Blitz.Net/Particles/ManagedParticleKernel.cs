using System.Numerics;
using System.Runtime.InteropServices;

namespace Blitz.Net.Particles;

/// <summary>Managed kernel using <see cref="Vector{T}"/> SIMD for the hot loops.</summary>
public sealed class ManagedParticleKernel : IParticleKernel
{
    public static readonly ManagedParticleKernel Instance = new();
    public string Name => Vector.IsHardwareAccelerated ? $"Managed SIMD ({Vector<float>.Count}-wide)" : "Managed scalar";

    public void Update(ParticleBuffers b, in ParticleForces f, float dt)
    {
        int n = b.Count;
        float damp = MathF.Max(0f, 1f - f.Drag * dt);
        float gx = f.GravityX * dt, gy = f.GravityY * dt;
        var px = b.PositionX.AsSpan(0, n); var py = b.PositionY.AsSpan(0, n);
        var vx = b.VelocityX.AsSpan(0, n); var vy = b.VelocityY.AsSpan(0, n);
        var life = b.Life.AsSpan(0, n);
        var rot = b.Rotation.AsSpan(0, n); var av = b.AngularVelocity.AsSpan(0, n);

        if (f.AttractorStrength != 0)
        {
            for (int i = 0; i < n; i++)
            {
                float dx = f.AttractorX - px[i], dy = f.AttractorY - py[i];
                float inv = f.AttractorStrength * dt / MathF.Max(16f, MathF.Sqrt(dx * dx + dy * dy));
                vx[i] += dx * inv; vy[i] += dy * inv;
            }
        }

        int i0 = 0;
        if (Vector.IsHardwareAccelerated && n >= Vector<float>.Count)
        {
            var vDamp = new Vector<float>(damp); var vGx = new Vector<float>(gx); var vGy = new Vector<float>(gy); var vDt = new Vector<float>(dt);
            var pxv = MemoryMarshal.Cast<float, Vector<float>>(px); var pyv = MemoryMarshal.Cast<float, Vector<float>>(py);
            var vxv = MemoryMarshal.Cast<float, Vector<float>>(vx); var vyv = MemoryMarshal.Cast<float, Vector<float>>(vy);
            var lv = MemoryMarshal.Cast<float, Vector<float>>(life);
            var rv = MemoryMarshal.Cast<float, Vector<float>>(rot); var avv = MemoryMarshal.Cast<float, Vector<float>>(av);
            for (int i = 0; i < pxv.Length; i++)
            {
                vxv[i] = (vxv[i] + vGx) * vDamp;
                vyv[i] = (vyv[i] + vGy) * vDamp;
                pxv[i] += vxv[i] * vDt;
                pyv[i] += vyv[i] * vDt;
                rv[i] += avv[i] * vDt;
                lv[i] -= vDt;
            }
            i0 = pxv.Length * Vector<float>.Count;
        }
        for (int i = i0; i < n; i++)
        {
            vx[i] = (vx[i] + gx) * damp; vy[i] = (vy[i] + gy) * damp;
            px[i] += vx[i] * dt; py[i] += vy[i] * dt;
            rot[i] += av[i] * dt;
            life[i] -= dt;
        }
    }
}
