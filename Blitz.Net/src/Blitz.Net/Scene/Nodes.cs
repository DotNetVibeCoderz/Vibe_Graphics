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

/// <summary>
/// Places a light into the tree's <see cref="SceneTree.Lighting"/> and keeps it at the node's position.
/// Saves with the scene: <c>"light"</c> is <c>"point"</c> (default), <c>"spot"</c> or <c>"directional"</c>, followed by
/// that light's settings.
/// </summary>
public class LightNode2D : Node2D
{
    /// <summary>A point light that creates the tree's lighting system when needed (what scene files get).</summary>
    public LightNode2D() : this(new Graphics.Lighting.PointLight2D()) => CreateLightingIfMissing = true;

    public LightNode2D(Graphics.Lighting.Light2D light, string? name = null) : base(name) => Light = light;

    /// <summary>The light. Loading a scene with a different <c>"light"</c> kind replaces it.</summary>
    public Graphics.Lighting.Light2D Light { get; private set; }

    /// <summary>
    /// When true, entering a tree without <see cref="SceneTree.Lighting"/> creates one, so a lit scene loaded from a
    /// file works without setup code. Code-built nodes default to false (the game owns its lighting system).
    /// </summary>
    public bool CreateLightingIfMissing { get; set; }

    protected override void OnEnterTree()
    {
        base.OnEnterTree();
        if (CreateLightingIfMissing && Tree != null) Tree.Lighting ??= new Graphics.Lighting.LightingSystem();
        Light.Position = GlobalPosition;
        Tree?.Lighting?.Lights.Add(Light);
    }

    protected override void OnExitTree() { Tree?.Lighting?.Lights.Remove(Light); }
    protected override void OnUpdate(in GameTime time) => Light.Position = GlobalPosition;

    /// <summary>Keeps the light at the node while a scene is drawn without being updated (editors, previews).</summary>
    public override void Draw(SpriteBatch batch) => Light.Position = GlobalPosition;

    /// <summary>"point", "spot" or "directional".</summary>
    public static string KindOf(Graphics.Lighting.Light2D light) => light switch
    {
        Graphics.Lighting.SpotLight2D => "spot",
        Graphics.Lighting.DirectionalLight2D => "directional",
        _ => "point",
    };

    public override void Save(NodeWriter w)
    {
        base.Save(w);
        var l = Light;
        string kind = KindOf(l);
        if (kind != "point") w.Write("light", kind);
        w.Write("color", l.Color);
        w.Write("intensity", l.Intensity);
        if (!l.CastShadows) w.Write("shadows", false);
        if (!l.Enabled) w.Write("enabled", false);
        switch (l)
        {
            case Graphics.Lighting.PointLight2D p:
                w.Write("radius", p.Radius);
                if (p.Falloff != 2f) w.Write("falloff", p.Falloff);
                if (p.Flicker != 0) w.Write("flicker", p.Flicker);
                break;
            case Graphics.Lighting.SpotLight2D s:
                w.Write("radius", s.Radius);
                w.Write("direction", s.Direction);
                w.Write("cone", s.ConeAngle);
                if (s.EdgeSoftness != 0.35f) w.Write("softness", s.EdgeSoftness);
                if (s.Falloff != 1.5f) w.Write("falloff", s.Falloff);
                break;
            case Graphics.Lighting.DirectionalLight2D d:
                w.Write("direction", d.Direction);
                break;
        }
    }

    public override void Load(NodeReader r)
    {
        base.Load(r);
        string kind = r.ReadString("light", "point") ?? "point";
        if (kind != KindOf(Light))
        {
            Graphics.Lighting.Light2D fresh = kind switch
            {
                "spot" => new Graphics.Lighting.SpotLight2D(),
                "directional" => new Graphics.Lighting.DirectionalLight2D(),
                _ => new Graphics.Lighting.PointLight2D(),
            };
            Tree?.Lighting?.Lights.Remove(Light);
            Light = fresh;
            Light.Position = GlobalPosition;
            Tree?.Lighting?.Lights.Add(Light);
        }
        var l = Light;
        l.Color = r.ReadColor("color", l.Color);
        l.Intensity = r.ReadFloat("intensity", l.Intensity);
        l.CastShadows = r.ReadBool("shadows", l.CastShadows);
        l.Enabled = r.ReadBool("enabled", l.Enabled);
        switch (l)
        {
            case Graphics.Lighting.PointLight2D p:
                p.Radius = r.ReadFloat("radius", p.Radius);
                p.Falloff = r.ReadFloat("falloff", p.Falloff);
                p.Flicker = r.ReadFloat("flicker", p.Flicker);
                break;
            case Graphics.Lighting.SpotLight2D s:
                s.Radius = r.ReadFloat("radius", s.Radius);
                s.Direction = r.ReadFloat("direction", s.Direction);
                s.ConeAngle = r.ReadFloat("cone", s.ConeAngle);
                s.EdgeSoftness = r.ReadFloat("softness", s.EdgeSoftness);
                s.Falloff = r.ReadFloat("falloff", s.Falloff);
                break;
            case Graphics.Lighting.DirectionalLight2D d:
                d.Direction = r.ReadFloat("direction", d.Direction);
                break;
        }
    }
}

/// <summary>
/// Scene-wide lighting settings (ambient colour and intensity). Creates the tree's <see cref="SceneTree.Lighting"/>
/// if needed, so a lit scene file works without setup code. Put one near the top of a lit scene.
/// </summary>
public class LightingEnvironment2D : Node
{
    public LightingEnvironment2D(string? name = null) : base(name) { }

    public Color Ambient { get; set; } = new(40, 40, 60);
    public float AmbientIntensity { get; set; } = 1f;
    public bool Enabled { get; set; } = true;

    protected override void OnEnterTree() => Apply();

    /// <summary>Pushes the settings to the tree's lighting system (called on enter and after loading).</summary>
    public void Apply()
    {
        if (Tree == null) return;
        var l = Tree.Lighting ??= new Graphics.Lighting.LightingSystem();
        l.Ambient = Ambient;
        l.AmbientIntensity = AmbientIntensity;
        l.Enabled = Enabled;
    }

    public override void Save(NodeWriter w)
    {
        base.Save(w);
        w.Write("ambient", Ambient);
        if (AmbientIntensity != 1f) w.Write("ambientIntensity", AmbientIntensity);
        if (!Enabled) w.Write("enabled", false);
    }

    public override void Load(NodeReader r)
    {
        base.Load(r);
        Ambient = r.ReadColor("ambient", Ambient);
        AmbientIntensity = r.ReadFloat("ambientIntensity", AmbientIntensity);
        Enabled = r.ReadBool("enabled", Enabled);
        Apply();
    }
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
