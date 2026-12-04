using System.Numerics;
using Blitz.Net.Jobs;
using Blitz.Net.Mathematics;

namespace Blitz.Net.AI.Behavior;

/// <summary>Tunable weights and radii for <see cref="FlockSimulation"/>.</summary>
public sealed class FlockSettings
{
    public float NeighbourRadius { get; set; } = 32f;
    public float SeparationRadius { get; set; } = 14f;
    public float SeparationWeight { get; set; } = 1.8f;
    public float AlignmentWeight { get; set; } = 1.0f;
    public float CohesionWeight { get; set; } = 0.8f;
    public float SeekWeight { get; set; } = 0.6f;
    public float AvoidWeight { get; set; } = 3f;
    public float MaxSpeed { get; set; } = 90f;
    public float MinSpeed { get; set; } = 20f;
    public float MaxForce { get; set; } = 240f;
    /// <summary>Neighbours considered per boid; bounds the cost in dense clumps.</summary>
    public int MaxNeighbours { get; set; } = 24;
    /// <summary>World bounds; boids wrap around (or are pushed back when <see cref="Wrap"/> is false).</summary>
    public Rect Bounds { get; set; } = new(0, 0, 1280, 720);
    public bool Wrap { get; set; } = true;
    /// <summary>Optional point every boid is attracted to (e.g. the mouse).</summary>
    public Vector2? Target { get; set; }
}

/// <summary>
/// A struct-of-arrays boid flock (separation, alignment, cohesion, optional seek target and circle obstacles)
/// using a <see cref="SpatialHash"/> for neighbour queries. Velocities are double-buffered, so the update is
/// order-independent: it runs in parallel through <see cref="JobScheduler"/> and stays deterministic.
/// 10k boids update in a few milliseconds on a desktop CPU.
/// </summary>
public sealed class FlockSimulation
{
    private Vector2[] _pos, _vel, _nextVel;
    private readonly SpatialHash _hash;
    private CircleObstacle[] _obstacles = [];

    public FlockSimulation(int count, FlockSettings? settings = null, ulong seed = 1)
    {
        Settings = settings ?? new FlockSettings();
        _pos = new Vector2[count]; _vel = new Vector2[count]; _nextVel = new Vector2[count];
        Count = count;
        _hash = new SpatialHash(Settings.NeighbourRadius, count * 2);
        var rng = new FastRandom(seed);
        var b = Settings.Bounds;
        for (int i = 0; i < count; i++)
        {
            _pos[i] = new Vector2(b.X + rng.NextFloat() * b.Width, b.Y + rng.NextFloat() * b.Height);
            _vel[i] = rng.NextUnitVector() * (Settings.MinSpeed + rng.NextFloat() * (Settings.MaxSpeed - Settings.MinSpeed));
        }
    }

    public FlockSettings Settings { get; }
    public int Count { get; }
    public Span<Vector2> Positions => _pos.AsSpan(0, Count);
    public Span<Vector2> Velocities => _vel.AsSpan(0, Count);
    public SpatialHash Hash => _hash;
    public CircleObstacle[] Obstacles { get => _obstacles; set => _obstacles = value ?? []; }

    /// <summary>Advances the flock by <paramref name="dt"/> seconds.</summary>
    public void Step(float dt)
    {
        _hash.Build(_pos.AsSpan(0, Count));
        var job = new BoidJob { Sim = this, Dt = dt };
        if (JobScheduler.Enabled && Count >= 512) JobScheduler.ParallelFor(Count, ref job, 256);
        else for (int i = 0; i < Count; i++) job.Execute(i);

        (_vel, _nextVel) = (_nextVel, _vel);
        var s = Settings; var b = s.Bounds;
        for (int i = 0; i < Count; i++)
        {
            var p = _pos[i] + _vel[i] * dt;
            if (s.Wrap)
            {
                if (p.X < b.Left) p.X += b.Width; else if (p.X >= b.Right) p.X -= b.Width;
                if (p.Y < b.Top) p.Y += b.Height; else if (p.Y >= b.Bottom) p.Y -= b.Height;
            }
            else
            {
                p = Vector2.Clamp(p, b.Position, b.Position + b.Size);
            }
            _pos[i] = p;
        }
    }

    private struct BoidJob : IJobParallelFor
    {
        public FlockSimulation Sim;
        public float Dt;

        public void Execute(int i)
        {
            var s = Sim.Settings;
            var pos = Sim._pos; var vel = Sim._vel;
            Vector2 p = pos[i], v = vel[i];
            Span<int> nb = stackalloc int[Math.Clamp(s.MaxNeighbours, 1, 128)];
            int n = Sim._hash.Query(p, s.NeighbourRadius, nb, i);

            Vector2 sep = Vector2.Zero, ali = Vector2.Zero, coh = Vector2.Zero;
            float sepR2 = s.SeparationRadius * s.SeparationRadius;
            for (int k = 0; k < n; k++)
            {
                int j = nb[k];
                var d = p - pos[j];
                float d2 = d.LengthSquared();
                if (d2 < sepR2 && d2 > 1e-8f) sep += d / d2;
                ali += vel[j];
                coh += pos[j];
            }

            Vector2 force = Vector2.Zero;
            if (n > 0)
            {
                force += Norm(sep) * s.MaxSpeed * s.SeparationWeight;
                force += (Norm(ali) * s.MaxSpeed - v) * s.AlignmentWeight;
                force += (Norm(coh / n - p) * s.MaxSpeed - v) * s.CohesionWeight;
            }
            if (s.Target is { } t) force += Steering.Seek(p, v, t, s.MaxSpeed) * s.SeekWeight;
            if (Sim._obstacles.Length > 0)
                force += Steering.ObstacleAvoidance(p, v, Sim._obstacles, s.NeighbourRadius * 2f, 2f, s.MaxForce) * s.AvoidWeight;
            if (!s.Wrap) force += BoundsForce(p, s);

            force = MathB.ClampLength(force, s.MaxForce);
            v += force * Dt;
            float speed = v.Length();
            if (speed > s.MaxSpeed) v *= s.MaxSpeed / speed;
            else if (speed < s.MinSpeed) v = speed > 1e-5f ? v * (s.MinSpeed / speed) : new Vector2(s.MinSpeed, 0);
            Sim._nextVel[i] = v;
        }

        private static Vector2 Norm(Vector2 v) { float l = v.LengthSquared(); return l > 1e-12f ? v / MathF.Sqrt(l) : Vector2.Zero; }

        private static Vector2 BoundsForce(Vector2 p, FlockSettings s)
        {
            var b = s.Bounds; float margin = s.NeighbourRadius;
            Vector2 f = Vector2.Zero;
            if (p.X < b.Left + margin) f.X += s.MaxForce; else if (p.X > b.Right - margin) f.X -= s.MaxForce;
            if (p.Y < b.Top + margin) f.Y += s.MaxForce; else if (p.Y > b.Bottom - margin) f.Y -= s.MaxForce;
            return f;
        }
    }
}
