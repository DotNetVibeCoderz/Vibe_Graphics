namespace Blitz.Net.Particles;

/// <summary>
/// Structure-of-arrays particle storage. Each attribute is its own contiguous float array, so the update
/// kernel streams through memory linearly and can be vectorised — and the same arrays can be pinned and
/// handed to a native (Rust) kernel without any copying. Live particles occupy indices 0 .. Count-1.
/// </summary>
public sealed class ParticleBuffers
{
    public int Capacity { get; }
    public int Count;

    public readonly float[] PositionX, PositionY, VelocityX, VelocityY;
    /// <summary>Remaining life in seconds; a particle dies when it reaches 0.</summary>
    public readonly float[] Life;
    public readonly float[] MaxLife;
    public readonly float[] Rotation, AngularVelocity;
    public readonly float[] StartSize, EndSize;
    /// <summary>Packed straight-alpha start and end colors (see <see cref="Mathematics.Color"/>).</summary>
    public readonly uint[] StartColor, EndColor;

    public ParticleBuffers(int capacity)
    {
        Capacity = capacity;
        PositionX = new float[capacity]; PositionY = new float[capacity];
        VelocityX = new float[capacity]; VelocityY = new float[capacity];
        Life = new float[capacity]; MaxLife = new float[capacity];
        Rotation = new float[capacity]; AngularVelocity = new float[capacity];
        StartSize = new float[capacity]; EndSize = new float[capacity];
        StartColor = new uint[capacity]; EndColor = new uint[capacity];
    }

    /// <summary>Removes dead particles by swapping the last live one into each hole. O(n), order not preserved.</summary>
    public void Compact()
    {
        int i = 0;
        while (i < Count)
        {
            if (Life[i] > 0) { i++; continue; }
            int last = --Count;
            if (i != last) Move(last, i);
        }
    }

    private void Move(int from, int to)
    {
        PositionX[to] = PositionX[from]; PositionY[to] = PositionY[from];
        VelocityX[to] = VelocityX[from]; VelocityY[to] = VelocityY[from];
        Life[to] = Life[from]; MaxLife[to] = MaxLife[from];
        Rotation[to] = Rotation[from]; AngularVelocity[to] = AngularVelocity[from];
        StartSize[to] = StartSize[from]; EndSize[to] = EndSize[from];
        StartColor[to] = StartColor[from]; EndColor[to] = EndColor[from];
    }
}

/// <summary>Global forces applied by a kernel each step.</summary>
public struct ParticleForces
{
    public float GravityX, GravityY;
    /// <summary>Linear drag coefficient per second (velocity *= 1 - drag*dt).</summary>
    public float Drag;
    /// <summary>Optional point attractor (positive) or repulsor (negative).</summary>
    public float AttractorX, AttractorY, AttractorStrength;
}

/// <summary>
/// Integrates particle motion. The engine ships a managed SIMD kernel (<see cref="ManagedParticleKernel"/>);
/// <c>Blitz.Net.Native</c> provides a Rust implementation operating on the same pinned arrays.
/// Implementations must: integrate velocity (gravity, drag, attractor), integrate position and rotation,
/// and decrement <see cref="ParticleBuffers.Life"/> by dt. They must not compact.
/// </summary>
public interface IParticleKernel
{
    string Name { get; }
    void Update(ParticleBuffers buffers, in ParticleForces forces, float dt);
}
