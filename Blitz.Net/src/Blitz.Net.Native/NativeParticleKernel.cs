using Blitz.Net.Native.Interop;
using Blitz.Net.Particles;

namespace Blitz.Net.Native;

/// <summary>How the native particle kernel uses threads.</summary>
public enum NativeParallelism
{
    /// <summary>Always single-threaded (deterministic scheduling, lowest overhead for small emitters).</summary>
    Never = 0,
    /// <summary>Rayon above ~32k particles.</summary>
    Auto = 1,
    /// <summary>Always split across the rayon pool.</summary>
    Always = 2,
}

/// <summary>
/// Particle integration in Rust, operating in place on the pinned <see cref="ParticleBuffers"/> arrays —
/// the "shared memory pool" path: no copies, one FFI call per update regardless of particle count.
/// The math matches <see cref="ManagedParticleKernel"/> operation for operation, so results agree within
/// float rounding (in practice bit-for-bit, since neither side fuses multiply-adds).
/// </summary>
public sealed class NativeParticleKernel : IParticleKernel
{
    public static readonly NativeParticleKernel Instance = new();

    public NativeParallelism Parallelism { get; set; } = NativeParallelism.Auto;

    public string Name => Parallelism == NativeParallelism.Never ? "Rust native" : "Rust native (rayon)";

    public unsafe void Update(ParticleBuffers buffers, in ParticleForces forces, float dt)
    {
        ArgumentNullException.ThrowIfNull(buffers);
        int n = buffers.Count;
        if (n <= 0) return;
        if (n > buffers.Capacity) throw new InvalidOperationException("ParticleBuffers.Count exceeds capacity.");
        var f = forces;
        int rc;
        fixed (float* px = buffers.PositionX, py = buffers.PositionY, vx = buffers.VelocityX, vy = buffers.VelocityY)
        fixed (float* life = buffers.Life, rot = buffers.Rotation, av = buffers.AngularVelocity)
        {
            rc = NativeMethods.blitz_particles_update(px, py, vx, vy, life, rot, av, n, &f, dt, (int)Parallelism);
        }
        if (rc != 0) throw new InvalidOperationException($"blitz_particles_update failed with code {rc}.");
    }

    /// <summary>The native kernel when available, otherwise the managed SIMD kernel.</summary>
    public static IParticleKernel CreateOrManaged() => BlitzNative.IsAvailable ? Instance : ManagedParticleKernel.Instance;
}
