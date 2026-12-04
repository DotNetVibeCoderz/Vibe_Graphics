using System.Numerics;
using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;

namespace Blitz.Net.Scene;

/// <summary>Draws a texture region centred (by default) on the node.</summary>
public class Sprite2D : Node2D
{
    public Sprite2D(string? name = null) : base(name) { }
    public Sprite2D(TextureRegion region, string? name = null) : base(name) { Region = region; }

    public TextureRegion? Region { get; set; }
    /// <summary>Asset path of the texture, used when the scene is saved and loaded.</summary>
    public string? TexturePath { get; set; }
    public bool Centered { get; set; } = true;
    public Vector2 Offset { get; set; }
    public bool FlipH { get; set; }
    public bool FlipV { get; set; }
    public BlendMode Blend { get; set; } = BlendMode.Alpha;

    public override void Draw(SpriteBatch batch)
    {
        if (Region is not { } r) return;
        Vector2 origin = (Centered ? r.Center : Vector2.Zero) - Offset;
        var local = Matrix3x2.CreateTranslation(-origin);
        if (FlipH || FlipV)
            local = Matrix3x2.CreateScale(FlipH ? -1 : 1, FlipV ? -1 : 1) * Matrix3x2.CreateTranslation(FlipH ? r.Width : 0, FlipV ? r.Height : 0) * local;
        var prev = batch.Blend;
        batch.Blend = Blend;
        batch.DrawTransformed(r, local * GlobalTransform, EffectiveModulate);
        batch.Blend = prev;
    }

    public override Rect? GetBounds()
    {
        if (Region is not { } r) return null;
        Vector2 origin = (Centered ? r.Center : Vector2.Zero) - Offset;
        var m = Matrix3x2.CreateTranslation(-origin) * GlobalTransform;
        Vector2 a = Vector2.Transform(Vector2.Zero, m), b = Vector2.Transform(new Vector2(r.Width, 0), m),
            c = Vector2.Transform(new Vector2(0, r.Height), m), d = Vector2.Transform(r.Size, m);
        return Rect.FromMinMax(Vector2.Min(Vector2.Min(a, b), Vector2.Min(c, d)), Vector2.Max(Vector2.Max(a, b), Vector2.Max(c, d)));
    }

    public override void Save(NodeWriter w)
    {
        base.Save(w);
        if (TexturePath != null) w.Write("texture", TexturePath);
        if (Region is { } r && TexturePath != null && r.Source != r.Texture.Bounds) w.Write("region", r.Source);
        if (!Centered) w.Write("centered", false);
        if (FlipH) w.Write("flipH", true);
        if (FlipV) w.Write("flipV", true);
        if (Offset != Vector2.Zero) w.Write("offset", Offset);
    }

    public override void Load(NodeReader r)
    {
        base.Load(r);
        TexturePath = r.ReadString("texture", TexturePath);
        if (TexturePath != null && r.Assets != null)
        {
            var tex = r.Assets.Load<Texture2D>(TexturePath);
            Region = new TextureRegion(tex, r.ReadRectI("region", tex.Bounds));
        }
        Centered = r.ReadBool("centered", Centered);
        FlipH = r.ReadBool("flipH", FlipH);
        FlipV = r.ReadBool("flipV", FlipV);
        Offset = r.ReadVector2("offset", Offset);
    }
}

/// <summary>Solid rectangle; useful for prototypes, UI and debug.</summary>
public class ColorRect : Node2D
{
    public ColorRect(string? name = null) : base(name) { }
    public Vector2 Size { get; set; } = new(32, 32);
    public Color Color { get; set; } = Color.White;

    public override void Draw(SpriteBatch batch)
    {
        var m = GlobalTransform;
        var c = Color * EffectiveModulate;
        batch.FillQuad(Vector2.Transform(Vector2.Zero, m), Vector2.Transform(new Vector2(Size.X, 0), m),
            Vector2.Transform(Size, m), Vector2.Transform(new Vector2(0, Size.Y), m), c);
    }

    public override Rect? GetBounds() => new Rect(GlobalPosition, Size * MathF.Max(Scale.X, Scale.Y)).Inflate(Size.Length());

    public override void Save(NodeWriter w) { base.Save(w); w.Write("size", Size); w.Write("color", Color); }
    public override void Load(NodeReader r) { base.Load(r); Size = r.ReadVector2("size", Size); Color = r.ReadColor("color", Color); }
}

/// <summary>Text drawn with a bitmap font.</summary>
public class Label : Node2D
{
    /// <summary>Creates a label showing <paramref name="text"/>. Set <see cref="Node.Name"/> separately.</summary>
    public Label(string text = "") : base(nameof(Label)) { Text = text; }

    public string Text { get; set; } = "";
    public BitmapFont? Font { get; set; }
    public Color Color { get; set; } = Color.White;
    public float FontScale { get; set; } = 1f;
    public bool Shadow { get; set; } = true;
    /// <summary>0 = left, 0.5 = centre, 1 = right.</summary>
    public float AlignX { get; set; }

    public override void Draw(SpriteBatch batch)
    {
        var font = Font ?? BitmapFont.Default;
        var size = font.MeasureString(Text, FontScale);
        var pos = GlobalPosition - new Vector2(size.X * AlignX, 0);
        var c = Color * EffectiveModulate;
        if (Shadow) batch.DrawStringShadowed(font, Text, pos, c, FontScale);
        else batch.DrawString(font, Text, pos, c, FontScale);
    }

    public override void Save(NodeWriter w)
    {
        base.Save(w); w.Write("text", Text); w.Write("color", Color);
        if (FontScale != 1) w.Write("fontScale", FontScale);
        if (AlignX != 0) w.Write("alignX", AlignX);
    }

    public override void Load(NodeReader r)
    {
        base.Load(r); Text = r.ReadString("text", Text) ?? ""; Color = r.ReadColor("color", Color);
        FontScale = r.ReadFloat("fontScale", FontScale); AlignX = r.ReadFloat("alignX", AlignX);
    }
}

/// <summary>When <see cref="Current"/>, drives the game's camera to follow this node smoothly.</summary>
public class CameraFollow2D : Node2D
{
    public CameraFollow2D(string? name = null) : base(name) { }
    public bool Current { get; set; } = true;
    public float Smoothing { get; set; } = 8f;
    public float Zoom { get; set; } = 1f;
    public Vector2 DeadZone { get; set; }
    public Rect? Limits { get; set; }
    private bool _snapped;

    protected override void OnUpdate(in GameTime time)
    {
        if (!Current || Tree?.Game is not { } game) return;
        var cam = game.Camera;
        cam.Zoom = Zoom;
        cam.Limits = Limits;
        if (!_snapped) { cam.Position = GlobalPosition; cam.ClampToLimits(); _snapped = true; }
        else cam.Follow(GlobalPosition, time.Delta, Smoothing, DeadZone);
    }

    public override void Save(NodeWriter w) { base.Save(w); w.Write("zoom", Zoom); w.Write("smoothing", Smoothing); }
    public override void Load(NodeReader r) { base.Load(r); Zoom = r.ReadFloat("zoom", Zoom); Smoothing = r.ReadFloat("smoothing", Smoothing); }
}

/// <summary>Places a light into the tree's <see cref="SceneTree.Lighting"/> and keeps it at the node's position.</summary>
public class LightNode2D : Node2D
{
    public LightNode2D(Graphics.Lighting.Light2D light, string? name = null) : base(name) => Light = light;
    public Graphics.Lighting.Light2D Light { get; }

    protected override void OnEnterTree() { base.OnEnterTree(); Tree?.Lighting?.Lights.Add(Light); }
    protected override void OnExitTree() { Tree?.Lighting?.Lights.Remove(Light); }
    protected override void OnUpdate(in GameTime time) => Light.Position = GlobalPosition;
}

/// <summary>Calls <see cref="Timeout"/> after <see cref="WaitTime"/> seconds, once or repeatedly.</summary>
public class Timer : Node
{
    public Timer(float waitTime = 1f, bool oneShot = false, string? name = null) : base(name) { WaitTime = waitTime; OneShot = oneShot; }
    public float WaitTime { get; set; }
    public bool OneShot { get; set; }
    public bool Autostart { get; set; } = true;
    public float TimeLeft { get; private set; }
    public bool Running { get; private set; }
    public event Action? Timeout;

    public void Start(float? time = null) { TimeLeft = time ?? WaitTime; Running = true; }
    public void Stop() => Running = false;

    protected override void OnReady() { if (Autostart) Start(); }

    protected override void OnUpdate(in GameTime time)
    {
        if (!Running) return;
        TimeLeft -= time.Delta;
        if (TimeLeft > 0) return;
        Timeout?.Invoke();
        if (OneShot) Running = false; else TimeLeft += WaitTime;
    }
}
