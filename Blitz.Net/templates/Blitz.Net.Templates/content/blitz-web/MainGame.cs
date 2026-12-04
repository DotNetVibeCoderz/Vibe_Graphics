using System.Numerics;
using Blitz.Net;
using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;
using Blitz.Net.Particles;
using Blitz.Net.Scene;

namespace BlitzGame;

/// <summary>
/// Starter game: steer the comet with the arrow keys or WASD and collect the stars.
/// The scene tree draws the particles; this class draws the player, stars and score itself,
/// so you can see both styles side by side. Grow it from here.
/// </summary>
public sealed class MainGame : Game
{
    private const float Speed = 180f;
    private const float PickupRadius = 14f;

    private readonly Vector2[] _stars = new Vector2[8];
    private FastRandom _rng = new(42);
    private Vector2 _player;
    private Texture2D _glow = null!;
    private ParticleSystem2D _trail = null!, _burst = null!;
    private int _score;

    public MainGame() : base(new GameSettings { Title = "BlitzGame", Width = 640, Height = 360, ClearColor = new Color(18, 16, 40) }) { }

    protected override void Initialize()
    {
        _glow = TextureFactory.SoftCircle(32);
        _player = new Vector2(Width / 2f, Height / 2f);
        for (int i = 0; i < _stars.Length; i++) _stars[i] = RandomSpot();

        Scene = new SceneTree();
        _trail = Scene.Root.AddChild(new ParticleSystem2D(ParticleEmitterSettings.Magic(), 1024));
        _trail.Settings.Rate = 90;
        _burst = Scene.Root.AddChild(new ParticleSystem2D(ParticleEmitterSettings.Sparks(), 2048));
    }

    protected override void Update(in GameTime time)
    {
        // MoveVector reads the default "left/right/up/down" actions: arrows, WASD and the gamepad stick.
        _player += Input.MoveVector() * Speed * time.Delta;
        _player = Vector2.Clamp(_player, new Vector2(8), new Vector2(Width - 8, Height - 8));
        _trail.Position = _player;

        for (int i = 0; i < _stars.Length; i++)
        {
            if (Vector2.DistanceSquared(_player, _stars[i]) > PickupRadius * PickupRadius) continue;
            _burst.Burst(60, _stars[i]);
            Camera.Shake(3, 0.15f);
            _stars[i] = RandomSpot();
            _score++;
        }
    }

    protected override void Draw(in GameTime time)
    {
        base.Draw(time); // clears and draws the scene tree (the particles)

        Batch.Begin(Framebuffer, Camera.GetViewMatrix());
        float pulse = 1f + 0.15f * MathF.Sin((float)time.Total * 6f);
        var glow = new TextureRegion(_glow);
        foreach (var star in _stars)
        {
            Batch.Draw(glow, star, Color.Blitz, 0, glow.Center, 0.9f * pulse);
            Batch.FillCircle(star, 4, new Color(255, 236, 160));
        }
        Batch.Draw(glow, _player, Color.Cyan, 0, glow.Center, 1f);
        Batch.FillCircle(_player, 6, Color.White);
        Batch.End();

        Batch.Begin(Framebuffer);
        Batch.DrawStringShadowed(BitmapFont.Default, $"STARS {_score}", new Vector2(12, 10), Color.Blitz, 2f);
        Batch.DrawString("Arrows / WASD to move", new Vector2(12, Height - 22), new Color(156, 151, 196));
        Batch.End();
    }

    private Vector2 RandomSpot() => new(_rng.NextFloat(24, Width - 24), _rng.NextFloat(48, Height - 32));
}
