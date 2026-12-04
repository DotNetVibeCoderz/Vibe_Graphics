using System.Numerics;
using Blitz.Net.Graphics;
using Blitz.Net.Input;
using Blitz.Net.Mathematics;
using Blitz.Net.Samples.Shared;

namespace Blitz.Net.Samples.Demos;

/// <summary>
/// "BunnyMark": thousands of bouncing sprites. Shows SpriteBatch throughput and the multithreaded band
/// rasterizer. Sprites are stored as plain struct arrays — no per-sprite objects.
/// </summary>
public sealed class SpriteStressDemo : DemoGame
{
    private struct Bunny { public Vector2 Position, Velocity; public float Rotation, Spin; public Color Tint; }

    private Bunny[] _bunnies = new Bunny[1024];
    private int _count;
    private Texture2D _bunny = null!;
    private FastRandom _rng = new(1);

    public SpriteStressDemo() : base("Sprite Stress") { }

    protected override void Initialize()
    {
        _bunny = SampleArt.Bunny();
        Add(2000);
    }

    private void Add(int n)
    {
        if (_count + n > _bunnies.Length) Array.Resize(ref _bunnies, Math.Max(_bunnies.Length * 2, _count + n));
        for (int i = 0; i < n; i++)
            _bunnies[_count++] = new Bunny
            {
                Position = new Vector2(_rng.NextFloat(0, Width), _rng.NextFloat(0, Height / 2f)),
                Velocity = new Vector2(_rng.NextFloat(-200, 200), _rng.NextFloat(-100, 100)),
                Spin = _rng.NextFloat(-3, 3),
                Tint = Color.FromHsv(_rng.NextFloat(0, 360), 0.35f, 1f),
            };
    }

    protected override void Update(in GameTime time)
    {
        if (Input.IsDown(MouseButton.Left) || Input.IsDown(Keys.Space)) Add(500);
        if (Input.IsPressed(MouseButton.Right) || Input.IsPressed(Keys.C)) _count = Math.Min(_count, 500);

        float dt = time.Delta, w = Width, h = Height;
        var span = _bunnies.AsSpan(0, _count);
        for (int i = 0; i < span.Length; i++)
        {
            ref var b = ref span[i];
            b.Velocity.Y += 600 * dt;
            b.Position += b.Velocity * dt;
            b.Rotation += b.Spin * dt;
            if (b.Position.X < 0) { b.Position.X = 0; b.Velocity.X = -b.Velocity.X; }
            else if (b.Position.X > w) { b.Position.X = w; b.Velocity.X = -b.Velocity.X; }
            if (b.Position.Y > h) { b.Position.Y = h; b.Velocity.Y *= -0.85f; if (_rng.NextBool()) b.Velocity.Y -= _rng.NextFloat(100, 400); }
            else if (b.Position.Y < 0) { b.Position.Y = 0; b.Velocity.Y = 0; }
        }
        HudLines.Clear();
        HudLines.Add($"Sprites: {_count:N0}   rasterizer threads: {Environment.ProcessorCount}");
        HudLines.Add("Hold click/Space: +500   Right-click/C: reset");
    }

    protected override void Draw(in GameTime time)
    {
        Framebuffer.Clear(new Color(30, 32, 48));
        Batch.Begin(Framebuffer);
        var region = new TextureRegion(_bunny);
        var origin = region.Center;
        foreach (ref readonly var b in _bunnies.AsSpan(0, _count))
            Batch.Draw(region, b.Position, b.Tint, b.Rotation, origin, 1f);
        Batch.End();
        DrawHud();
    }
}
