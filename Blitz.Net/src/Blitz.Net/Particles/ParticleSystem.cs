using System.Numerics;
using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;
using Blitz.Net.Scene;

namespace Blitz.Net.Particles;

/// <summary>Shape particles are spawned from.</summary>
public enum EmitterShape : byte { Point, Circle, Ring, Rectangle, Line }

/// <summary>Describes how particles are spawned and look. Ranges are (min, max) chosen uniformly.</summary>
public sealed class ParticleEmitterSettings
{
    /// <summary>Particles per second while emitting.</summary>
    public float Rate { get; set; } = 60f;
    public EmitterShape Shape { get; set; } = EmitterShape.Point;
    /// <summary>Circle/ring radius, or half-size for rectangles and lines (X used for lines).</summary>
    public Vector2 ShapeSize { get; set; } = new(8, 8);
    /// <summary>Emission direction in radians, and the cone spread around it.</summary>
    public float Direction { get; set; } = -MathF.PI / 2;
    public float Spread { get; set; } = MathF.PI / 6;
    public Vector2 Speed { get; set; } = new(40, 90);
    public Vector2 Lifetime { get; set; } = new(0.6f, 1.2f);
    public Vector2 StartSize { get; set; } = new(6, 10);
    public Vector2 EndSize { get; set; } = new(0, 2);
    public Vector2 AngularVelocity { get; set; }
    public Color StartColor { get; set; } = Color.Yellow;
    /// <summary>When set, each particle's start color is picked between StartColor and this.</summary>
    public Color? StartColorAlt { get; set; }
    public Color EndColor { get; set; } = Color.Red.WithAlpha((byte)0);
    public ParticleForces Forces;
    public BlendMode Blend { get; set; } = BlendMode.Additive;
    /// <summary>Particles stay where they spawned when the emitter moves (true) or move with it (false).</summary>
    public bool WorldSpace { get; set; } = true;

    // Presets ---------------------------------------------------------------

    public static ParticleEmitterSettings Fire() => new()
    {
        Rate = 140, Shape = EmitterShape.Circle, ShapeSize = new(6, 6), Direction = -MathF.PI / 2, Spread = 0.35f,
        Speed = new(30, 70), Lifetime = new(0.5f, 1.0f), StartSize = new(10, 16), EndSize = new(1, 3),
        StartColor = new Color(255, 210, 90), StartColorAlt = new Color(255, 140, 40), EndColor = new Color(200, 30, 10, 0),
        Forces = new ParticleForces { GravityY = -40, Drag = 0.6f },
    };

    public static ParticleEmitterSettings Smoke() => new()
    {
        Rate = 30, Shape = EmitterShape.Circle, ShapeSize = new(8, 8), Spread = 0.4f, Speed = new(15, 35),
        Lifetime = new(1.5f, 3f), StartSize = new(10, 14), EndSize = new(28, 40),
        StartColor = new Color(90, 90, 100, 150), EndColor = new Color(60, 60, 70, 0), Blend = BlendMode.Alpha,
        Forces = new ParticleForces { GravityY = -12, Drag = 0.3f }, AngularVelocity = new(-1, 1),
    };

    public static ParticleEmitterSettings Sparks() => new()
    {
        Rate = 0, Spread = MathF.PI, Speed = new(80, 260), Lifetime = new(0.3f, 0.8f), StartSize = new(3, 5), EndSize = new(0, 1),
        StartColor = new Color(255, 240, 160), StartColorAlt = Color.Orange, EndColor = new Color(255, 80, 0, 0),
        Forces = new ParticleForces { GravityY = 400, Drag = 1.5f },
    };

    public static ParticleEmitterSettings Rain(float width) => new()
    {
        Rate = 400, Shape = EmitterShape.Line, ShapeSize = new(width / 2, 0), Direction = MathF.PI / 2 + 0.15f, Spread = 0.02f,
        Speed = new(380, 460), Lifetime = new(0.8f, 1.0f), StartSize = new(2, 2), EndSize = new(2, 2),
        StartColor = new Color(150, 180, 255, 180), EndColor = new Color(150, 180, 255, 120), Blend = BlendMode.Alpha,
    };

    public static ParticleEmitterSettings Magic() => new()
    {
        Rate = 120, Shape = EmitterShape.Ring, ShapeSize = new(24, 24), Spread = MathF.PI, Speed = new(5, 25),
        Lifetime = new(0.6f, 1.4f), StartSize = new(4, 7), EndSize = new(0, 1), AngularVelocity = new(-3, 3),
        StartColor = Color.Cyan, StartColorAlt = Color.Purple, EndColor = new Color(90, 40, 255, 0),
        Forces = new ParticleForces { GravityY = -20, Drag = 0.5f },
    };
}

/// <summary>
/// A particle emitter + simulation. Drop it into the scene tree as a node, or drive it manually with
/// <see cref="Simulate"/> and <see cref="Render"/>. Supports 100k+ particles: storage is SoA, the update
/// kernel is SIMD (or Rust via <see cref="Kernel"/>), and dead particles are compacted in place.
/// </summary>
public class ParticleSystem2D : Node2D
{
    private readonly ParticleBuffers _buffers;
    private float _emitAccumulator;
    private FastRandom _rng;

    public ParticleSystem2D(ParticleEmitterSettings? settings = null, int capacity = 4096, ulong seed = 1) : base(nameof(ParticleSystem2D))
    {
        Settings = settings ?? new ParticleEmitterSettings();
        _buffers = new ParticleBuffers(capacity);
        _rng = new FastRandom(seed);
    }

    public ParticleEmitterSettings Settings { get; set; }
    public ParticleBuffers Buffers => _buffers;
    public int ActiveCount => _buffers.Count;
    public bool Emitting { get; set; } = true;
    /// <summary>Sprite drawn per particle; defaults to a soft circle.</summary>
    public Texture2D? Texture { get; set; }
    public IParticleKernel Kernel { get; set; } = ManagedParticleKernel.Instance;
    /// <summary>When true (default) the node simulates itself every update.</summary>
    public bool AutoSimulate { get; set; } = true;

    private static Texture2D? _defaultTexture;
    private static Texture2D DefaultTexture => _defaultTexture ??= TextureFactory.SoftCircle(32, 0.15f);

    /// <summary>Spawns <paramref name="count"/> particles immediately (explosions, impacts).</summary>
    public void Burst(int count, Vector2? at = null)
    {
        Vector2 origin = at ?? (Settings.WorldSpace ? GlobalPosition : Vector2.Zero);
        for (int i = 0; i < count; i++) Spawn(origin);
    }

    public void Clear() => _buffers.Count = 0;

    protected override void OnUpdate(in GameTime time)
    {
        if (AutoSimulate) Simulate(time.Delta);
    }

    /// <summary>Emits for <paramref name="dt"/> seconds and advances all particles.</summary>
    public void Simulate(float dt)
    {
        if (dt <= 0) return;
        if (Emitting && Settings.Rate > 0)
        {
            _emitAccumulator += Settings.Rate * dt;
            Vector2 origin = Settings.WorldSpace ? GlobalPosition : Vector2.Zero;
            while (_emitAccumulator >= 1f) { Spawn(origin); _emitAccumulator -= 1f; }
        }
        Kernel.Update(_buffers, Settings.Forces, dt);
        _buffers.Compact();
    }

    private void Spawn(Vector2 origin)
    {
        var b = _buffers;
        if (b.Count >= b.Capacity) return;
        int i = b.Count++;
        var s = Settings;
        Vector2 offset = s.Shape switch
        {
            EmitterShape.Circle => _rng.NextInCircle(s.ShapeSize.X),
            EmitterShape.Ring => _rng.NextUnitVector() * s.ShapeSize.X,
            EmitterShape.Rectangle => new Vector2(_rng.NextFloat(-s.ShapeSize.X, s.ShapeSize.X), _rng.NextFloat(-s.ShapeSize.Y, s.ShapeSize.Y)),
            EmitterShape.Line => new Vector2(_rng.NextFloat(-s.ShapeSize.X, s.ShapeSize.X), 0),
            _ => Vector2.Zero,
        };
        float angle = s.Direction + _rng.NextFloat(-s.Spread, s.Spread);
        float speed = _rng.NextFloat(s.Speed.X, s.Speed.Y);
        b.PositionX[i] = origin.X + offset.X; b.PositionY[i] = origin.Y + offset.Y;
        b.VelocityX[i] = MathF.Cos(angle) * speed; b.VelocityY[i] = MathF.Sin(angle) * speed;
        b.Life[i] = b.MaxLife[i] = _rng.NextFloat(s.Lifetime.X, s.Lifetime.Y);
        b.Rotation[i] = _rng.NextFloat() * MathB.Tau;
        b.AngularVelocity[i] = _rng.NextFloat(s.AngularVelocity.X, s.AngularVelocity.Y);
        b.StartSize[i] = _rng.NextFloat(s.StartSize.X, s.StartSize.Y);
        b.EndSize[i] = _rng.NextFloat(s.EndSize.X, s.EndSize.Y);
        b.StartColor[i] = (s.StartColorAlt is { } alt ? Color.Lerp(s.StartColor, alt, _rng.NextFloat()) : s.StartColor).Packed;
        b.EndColor[i] = s.EndColor.Packed;
    }

    public override void Draw(SpriteBatch batch) => Render(batch, Settings.WorldSpace ? Matrix3x2.Identity : GlobalTransform);

    /// <summary>Draws all particles; <paramref name="transform"/> maps particle space to the batch's space.</summary>
    public void Render(SpriteBatch batch, Matrix3x2 transform)
    {
        var tex = Texture ?? DefaultTexture;
        var region = new TextureRegion(tex);
        Vector2 center = region.Center;
        float invSize = 1f / tex.Width;
        var prev = batch.Blend;
        batch.Blend = Settings.Blend;
        var b = _buffers;
        var mod = EffectiveModulate;
        for (int i = 0; i < b.Count; i++)
        {
            float t = 1f - b.Life[i] / b.MaxLife[i];
            float size = MathB.Lerp(b.StartSize[i], b.EndSize[i], t);
            if (size <= 0.25f) continue;
            var color = Color.Lerp(new Color(b.StartColor[i]), new Color(b.EndColor[i]), t);
            if (mod != Color.White) color *= mod;
            var pos = Vector2.Transform(new Vector2(b.PositionX[i], b.PositionY[i]), transform);
            batch.Draw(region, pos, color, b.Rotation[i], center, size * invSize);
        }
        batch.Blend = prev;
    }

    public override Rect? GetBounds() => null;
}
