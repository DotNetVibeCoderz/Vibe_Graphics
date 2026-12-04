using System.Numerics;
using Blitz.Net.Animation;
using Blitz.Net.Graphics;
using Blitz.Net.Input;
using Blitz.Net.Mathematics;
using Blitz.Net.Samples.Shared;
using Blitz.Net.Scene;

namespace Blitz.Net.Samples.Demos;

/// <summary>
/// Three animation systems side by side: a sprite character driven by an animation state machine with a
/// speed blend tree, a gallery of tween easing curves, and a cut-out skeleton animated with keyframes.
/// </summary>
public sealed class AnimationDemo : DemoGame
{
    private AnimatedSprite2D _hero = null!;
    private AnimationStateMachine _fsm = null!;
    private float _speed, _x = 120, _y, _vy;
    private bool _grounded = true;
    private int _dir = 1;
    private readonly List<(Ease Ease, ColorRect Box)> _easeBoxes = [];
    private TweenRunner _tweens = null!;

    public AnimationDemo() : base("Animation") { }

    protected override void Initialize()
    {
        Scene = new SceneTree();
        Camera.Position = new Vector2(Width / 2f, Height / 2f);
        Scene.Root.AddChild(new ColorRect { Size = new(Width, 110), Position = new(0, 250), Color = new Color(36, 40, 58), ZIndex = -5 });

        // --- 1. Sprite character + state machine -------------------------------------------
        var frames = SampleArt.Hero();
        _hero = Scene.Root.AddChild(new AnimatedSprite2D("Hero") { Position = new(120, 234), Scale = new(2) });
        _hero.Animator
            .Add(new SpriteAnimation("idle", frames["idle"], fps: 3))
            .Add(new SpriteAnimation("walk", frames["run"], fps: 8))
            .Add(new SpriteAnimation("run", frames["run"], fps: 14))
            .Add(new SpriteAnimation("jump", frames["jump"], 1, LoopMode.Once))
            .Add(new SpriteAnimation("fall", frames["fall"], 1, LoopMode.Once));
        _fsm = new AnimationStateMachine()
            .AddState("idle", "idle")
            .AddState(new AnimationState { Name = "move", BlendTree = new BlendTree1D("speed").Add(1, "walk").Add(140, "run") })
            .AddState("jump", "jump")
            .AddState("fall", "fall");
        _fsm.AddTransition("idle", "move").When("speed", CompareOp.Greater, 1);
        _fsm.AddTransition("move", "idle").When("speed", CompareOp.Less, 1);
        _fsm.AddTransition(null, "jump").When("vy", CompareOp.Less, -1).When("grounded", CompareOp.IsFalse);
        _fsm.AddTransition("jump", "fall").When("vy", CompareOp.Greater, 0);
        _fsm.AddTransition("fall", "idle").When("grounded", CompareOp.IsTrue);
        _hero.StateMachine = _fsm;

        // --- 2. Tween easing gallery ----------------------------------------------------------
        _tweens = Scene.Root.AddChild(new TweenRunner());
        Ease[] eases = [Ease.Linear, Ease.OutQuad, Ease.InOutCubic, Ease.OutBack, Ease.OutElastic, Ease.OutBounce, Ease.InOutSine, Ease.InExpo];
        var ui = Scene.Root.AddChild(new CanvasLayer());
        for (int i = 0; i < eases.Length; i++)
        {
            float y = 92 + i * 20;
            var box = Scene.Root.AddChild(new ColorRect { Size = new(14, 14), Position = new(300, y), Color = Color.FromHsv(i * 40, 0.7f, 1f) });
            ui.AddChild(new Label(eases[i].ToString()) { Position = new(206, y - 1), Color = new Color(200, 205, 225) });
            _easeBoxes.Add((eases[i], box));
            _tweens.Create().MoveTo(box, new Vector2(440, y), 1.4f, eases[i]).Delay(0.4f).SetLoops(0, yoyo: true);
        }

        // --- 3. Cut-out skeleton ----------------------------------------------------------------
        var robot = Scene.Root.AddChild(new Skeleton2D("Robot") { Position = new(540, 200), Scale = new(1.6f) });
        var bodyTex = TextureFactory.RoundedRect(28, 36, 6, new Color(150, 160, 190), SampleArt.Outline, 2);
        var headTex = TextureFactory.RoundedRect(24, 20, 6, new Color(190, 200, 225), SampleArt.Outline, 2);
        var limbTex = TextureFactory.RoundedRect(20, 8, 4, Color.Blitz, SampleArt.Outline, 1);
        var body = robot.AddBone("body", null, new(0, 0)); body.Attachment = bodyTex; body.AttachmentPivot = new(14, 30);
        var head = robot.AddBone("head", "body", new(0, -32)); head.Attachment = headTex; head.AttachmentPivot = new(12, 18);
        var armL = robot.AddBone("armL", "body", new(-12, -24), MathF.PI * 0.6f); armL.Attachment = limbTex; armL.AttachmentPivot = new(3, 4);
        var foreL = robot.AddBone("foreL", "armL", new(16, 0), 0.3f); foreL.Attachment = limbTex; foreL.AttachmentPivot = new(3, 4);
        var armR = robot.AddBone("armR", "body", new(12, -24), MathF.PI * 0.4f); armR.Attachment = limbTex; armR.AttachmentPivot = new(3, 4);
        var foreR = robot.AddBone("foreR", "armR", new(16, 0), -0.3f); foreR.Attachment = limbTex; foreR.AttachmentPivot = new(3, 4);
        var legL = robot.AddBone("legL", "body", new(-7, 4), MathF.PI / 2); legL.Attachment = limbTex; legL.AttachmentPivot = new(3, 4);
        var legR = robot.AddBone("legR", "body", new(7, 4), MathF.PI / 2); legR.Attachment = limbTex; legR.AttachmentPivot = new(3, 4);
        head.DrawOrder = 2; foreR.DrawOrder = 3; armR.DrawOrder = 3; robot.RefreshDrawOrder();

        var player = Scene.Root.AddChild(new AnimationPlayer());
        var wave = player.Add(new AnimationClip("wave") { Loop = LoopMode.Loop });
        wave.Add(BoneTracks.Rotation(armR)).Key(0, -1.2f, Ease.InOutSine).Key(0.5f, -2.4f, Ease.InOutSine).Key(1f, -1.2f);
        wave.Add(BoneTracks.Rotation(foreR)).Key(0, -0.8f, Ease.InOutSine).Key(0.25f, 0.2f, Ease.InOutSine).Key(0.5f, -0.8f, Ease.InOutSine).Key(0.75f, 0.2f, Ease.InOutSine).Key(1f, -0.8f);
        wave.Add(BoneTracks.Rotation(head)).Key(0, -0.1f, Ease.InOutSine).Key(0.5f, 0.12f, Ease.InOutSine).Key(1f, -0.1f);
        wave.Add(BoneTracks.Position(body)).Key(0, new Vector2(0, 0), Ease.InOutSine).Key(0.5f, new Vector2(0, 3), Ease.InOutSine).Key(1f, Vector2.Zero);
        wave.Add(BoneTracks.Rotation(armL)).Key(0, MathF.PI * 0.6f, Ease.InOutSine).Key(0.5f, MathF.PI * 0.7f, Ease.InOutSine).Key(1f, MathF.PI * 0.6f);
        player.Play("wave");

        ui.AddChild(new Label("STATE MACHINE + BLEND TREE") { Position = new(20, 330), Color = Color.Blitz });
        ui.AddChild(new Label("TWEENS") { Position = new(206, 72), Color = Color.Blitz });
        ui.AddChild(new Label("SKELETON 2D") { Position = new(490, 300), Color = Color.Blitz });
    }

    protected override void Update(in GameTime time)
    {
        float dt = time.Delta;
        float input = Input.Axis("left", "right");
        bool manual = input != 0;
        if (!manual)
        {
            // Auto-pilot: walk, sprint and stop to show every state.
            float phase = (float)(time.Total % 8.0);
            float target = phase < 2 ? 0 : phase < 4 ? 60 : phase < 6 ? 170 : 0;
            _speed = MathB.Approach(_speed, target, 200 * dt);
            if (_x > 230) _dir = -1; else if (_x < 40) _dir = 1;
            if (phase is > 6.5f and < 6.52f && _grounded) Jump();
        }
        else
        {
            _speed = MathB.Approach(_speed, (Input.IsDown(Keys.LeftShift) ? 170 : 70), 300 * dt);
            _dir = input > 0 ? 1 : -1;
            if (_x > 230 && _dir > 0 || _x < 40 && _dir < 0) _speed = 0;
        }
        if (Input.IsActionPressed("jump") && _grounded) Jump();
        _x += _speed * _dir * dt;
        _vy += 900 * dt; _y += _vy * dt;
        if (_y >= 0) { _y = 0; _vy = 0; _grounded = true; }
        _hero.Position = new Vector2(_x, 234 + _y);
        _hero.FlipH = _dir < 0;
        _fsm.SetFloat("speed", _speed);
        _fsm.SetFloat("vy", _vy);
        _fsm.SetBool("grounded", _grounded);

        HudLines.Clear();
        HudLines.Add($"State: {_fsm.CurrentState}  clip: {_hero.Animator.Current?.Name}  speed: {_speed:0}");
        HudLines.Add("A/D: walk  Shift: run  Space: jump");
    }

    private void Jump() { _vy = -380; _grounded = false; }

    protected override void Draw(in GameTime time)
    {
        Framebuffer.Clear(new Color(22, 24, 38));
        base.Draw(time);
        DrawHud();
    }
}
