using System.Numerics;
using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;

namespace Blitz.Net.AI.Content;

/// <summary>What the offline generator draws for a subject.</summary>
public enum ProceduralArchetype : byte
{
    Creature, Slime, Humanoid, Knight, Wizard, Robot, Ghost, Coin, Gem, Potion, Tree, Chest, Sword, Mushroom,
}

/// <summary>
/// A deterministic, offline <see cref="IImageGenerator"/>. It reads the subject and colour words of a request
/// ("a red slime", "blue knight", "stone floor tile") and paints a matching placeholder with a small vector painter:
/// characters and props for sprites and sheets, material textures for tiles, layered hills for backgrounds.
/// <para>
/// By default it imitates what an image model actually returns (<see cref="SimulateRawOutput"/>): a large render with
/// soft anti-aliased edges on a plain studio backdrop, and tiles with uneven lighting that do not quite wrap. That is
/// deliberate: everything downstream (background removal, pixel-art conversion, palettes, seamless fixes, slicing)
/// is exercised offline, in tests and in the browser, exactly as it would be on a real generation.
/// </para>
/// The same request and seed always produce the same pixels.
/// </summary>
public sealed class ProceduralImageGenerator : IImageGenerator
{
    public string Provider => "procedural";
    public string Model => "blitz-procedural-1";
    public bool IsOffline => true;

    /// <summary>Paint like an image model: big, soft-edged, on a backdrop (sprites) or unevenly lit (tiles). Default true.</summary>
    public bool SimulateRawOutput { get; init; } = true;
    /// <summary>Raw render resolution relative to the requested size (clamped to 256 px per sprite or cell). Default 4.</summary>
    public int RawScale { get; init; } = 4;

    public Task<IReadOnlyList<GeneratedImage>> GenerateAsync(ImageRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Generate(request));
    }

    /// <summary>Synchronous form of <see cref="GenerateAsync"/> (the generator never waits on anything).</summary>
    public IReadOnlyList<GeneratedImage> Generate(ImageRequest request)
    {
        int n = Math.Clamp(request.Count, 1, 10);
        var list = new GeneratedImage[n];
        for (int i = 0; i < n; i++) list[i] = new GeneratedImage(Render(request, i), Provider, request.Prompt);
        return list;
    }

    /// <summary>Stable seed for a request: its explicit seed, or an FNV-1a hash of the subject text.</summary>
    public static int SeedFor(ImageRequest request) => request.Seed ?? Fnv(request.Subject ?? request.Prompt);

    /// <summary>Renders variation <paramref name="variation"/> of a request.</summary>
    public Texture2D Render(ImageRequest request, int variation = 0)
    {
        int seed = SeedFor(request) + variation * 7919;
        string text = (request.Subject ?? request.Prompt).ToLowerInvariant();
        return request.Kind switch
        {
            ImageKind.Tile => RenderTile(text, Math.Max(request.Width, request.Height), seed),
            ImageKind.Background => RenderBackground(text, request.Width, request.Height, seed),
            ImageKind.SpriteSheet => RenderSheet(text, request, seed),
            _ => RenderSprite(text, Math.Max(request.Width, request.Height), request.TransparentBackground, seed),
        };
    }

    // ------------------------------------------------------------------ subject parsing

    private static readonly (string[] Words, ProceduralArchetype Kind)[] ArchetypeWords =
    [
        (["slime", "blob", "jelly", "ooze"], ProceduralArchetype.Slime),
        (["knight", "paladin", "soldier", "guard", "warrior"], ProceduralArchetype.Knight),
        (["wizard", "mage", "witch", "sorcer", "necromancer", "priest"], ProceduralArchetype.Wizard),
        (["robot", "android", "mech", "droid", "cyborg"], ProceduralArchetype.Robot),
        (["ghost", "spirit", "phantom", "spectre", "specter"], ProceduralArchetype.Ghost),
        (["coin", "token", "medal"], ProceduralArchetype.Coin),
        (["gem", "crystal", "diamond", "jewel", "ruby", "emerald", "sapphire"], ProceduralArchetype.Gem),
        (["potion", "flask", "bottle", "elixir", "vial"], ProceduralArchetype.Potion),
        (["tree", "bush", "oak", "pine", "plant"], ProceduralArchetype.Tree),
        (["chest", "crate", "treasure", "box", "barrel"], ProceduralArchetype.Chest),
        (["sword", "blade", "dagger", "axe", "weapon"], ProceduralArchetype.Sword),
        (["mushroom", "toadstool", "fungus"], ProceduralArchetype.Mushroom),
        (["hero", "player", "adventurer", "character", "man", "woman", "boy", "girl", "ninja", "thief", "rogue", "archer", "farmer", "villager", "person"], ProceduralArchetype.Humanoid),
    ];

    private static readonly (string Word, Color Color)[] ColorWords =
    [
        ("crimson", new(200, 40, 60)), ("red", new(222, 62, 70)), ("orange", new(245, 140, 50)), ("gold", new(250, 196, 40)),
        ("yellow", new(250, 214, 60)), ("lime", new(150, 220, 60)), ("green", new(70, 190, 90)), ("teal", new(40, 170, 160)),
        ("cyan", new(70, 210, 230)), ("blue", new(60, 120, 235)), ("navy", new(40, 60, 140)), ("purple", new(150, 80, 220)),
        ("violet", new(160, 100, 230)), ("pink", new(245, 120, 180)), ("magenta", new(220, 60, 200)), ("brown", new(140, 90, 50)),
        ("black", new(50, 48, 60)), ("white", new(235, 235, 240)), ("silver", new(190, 196, 210)), ("gray", new(140, 140, 150)),
        ("grey", new(140, 140, 150)), ("ice", new(160, 220, 250)), ("fire", new(245, 110, 40)), ("shadow", new(70, 60, 100)),
    ];

    /// <summary>The archetype the offline generator picks for a subject (first keyword match, else a creature).</summary>
    public static ProceduralArchetype ArchetypeFor(string subject)
    {
        string s = subject.ToLowerInvariant();
        foreach (var (words, kind) in ArchetypeWords)
            foreach (var w in words)
                if (s.Contains(w, StringComparison.Ordinal)) return kind;
        return ProceduralArchetype.Creature;
    }

    private static Color? ColorFor(string s)
    {
        foreach (var (w, c) in ColorWords)
            if (s.Contains(w, StringComparison.Ordinal)) return c;
        return null;
    }

    private static Color MainColor(string text, ref FastRandom rng, Color fallback)
    {
        if (ColorFor(text) is { } c) return Jitter(c, ref rng, 10);
        return fallback;
    }

    private static Color Jitter(Color c, ref FastRandom rng, int amount) =>
        new(Math.Clamp(c.R + rng.Next(-amount, amount + 1), 0, 255), Math.Clamp(c.G + rng.Next(-amount, amount + 1), 0, 255), Math.Clamp(c.B + rng.Next(-amount, amount + 1), 0, 255));

    private static Color Hue(ref FastRandom rng, float s = 0.62f, float v = 0.88f) => Color.FromHsv(rng.NextFloat() * 360f, s, v);

    // ------------------------------------------------------------------ sprites

    private Texture2D RenderSprite(string text, int size, bool transparent, int seed)
    {
        int raw = SimulateRawOutput ? Math.Clamp(size * RawScale, 32, 256) : size;
        var p = new Painter(raw, raw);
        if (SimulateRawOutput || !transparent) p.Backdrop(new Color(240, 238, 234), new Color(218, 214, 210), seed);
        var figure = new Figure(text, seed);
        float margin = raw * 0.08f;
        p.SetFrame(margin, margin, raw - margin * 2);
        figure.Draw(p, Pose.Rest);
        return p.ToTexture();
    }

    private Texture2D RenderSheet(string text, ImageRequest r, int seed)
    {
        var layout = r.Layout ?? new SheetLayout(["idle", "walk"], 6, Math.Max(16, Math.Min(r.Width, r.Height)));
        int cell = SimulateRawOutput ? Math.Clamp(layout.FrameSize * RawScale, 32, 160) : layout.FrameSize;
        var p = new Painter(layout.Columns * cell, layout.Rows * cell);
        if (SimulateRawOutput || !r.TransparentBackground) p.Backdrop(new Color(240, 238, 234), new Color(218, 214, 210), seed);
        var figure = new Figure(text, seed);
        float margin = cell * 0.14f; // generous gaps so frames separate cleanly on alpha
        for (int row = 0; row < layout.Rows; row++)
        {
            string anim = row < layout.Animations.Count ? layout.Animations[row].ToLowerInvariant() : "idle";
            for (int col = 0; col < layout.Columns; col++)
            {
                float t = (float)col / layout.Columns;
                var pose = Pose.For(anim, t);
                p.Clip = new RectI(col * cell, row * cell, cell, cell);
                p.SetFrame(col * cell + margin, row * cell + margin, cell - margin * 2, pose.OffsetX, pose.OffsetY, pose.SquashX, pose.SquashY, pose.Rotation);
                figure.Draw(p, pose);
            }
        }
        return p.ToTexture();
    }

    /// <summary>Per-frame pose parameters (design units / radians).</summary>
    internal readonly record struct Pose(float OffsetX, float OffsetY, float SquashX, float SquashY, float Rotation, float LegSwing, float ArmSwing, float Attack, float Blink)
    {
        public static Pose Rest => new(0, 0, 1, 1, 0, 0, 0, 0, 0);

        public static Pose For(string animation, float t)
        {
            float s = MathF.Sin(t * MathF.Tau), c = MathF.Cos(t * MathF.Tau);
            if (animation.Contains("walk")) return new(0, -MathF.Abs(s) * 1.6f, 1, 1, 0, s * 0.55f, -s * 0.5f, 0, 0);
            if (animation.Contains("run")) return new(0, -MathF.Abs(s) * 3f, 1, 1, 0.12f, s * 0.9f, -s * 0.9f, 0, 0);
            if (animation.Contains("jump"))
            {
                float h = MathF.Sin(t * MathF.PI);
                return new(0, -h * 12f, 1 - h * 0.08f, 1 + h * 0.1f, 0, 0.35f * h, -0.9f * h, 0, 0);
            }
            if (animation.Contains("attack") || animation.Contains("slash") || animation.Contains("hit"))
            {
                float a = t < 0.5f ? t * 2 : 2 - t * 2;
                return new(a * 2.5f, 0, 1, 1, a * 0.1f, 0.2f * a, 0, a, 0);
            }
            if (animation.Contains("hurt") || animation.Contains("damage")) return new(-MathF.Abs(s) * 3, 0, 1, 1, -0.18f * MathF.Abs(s), 0, 0.6f, 0, 1);
            if (animation.Contains("die") || animation.Contains("death")) return new(0, t * 4, 1 + t * 0.15f, 1 - t * 0.45f, -t * 1.2f, 0, 0.4f, 0, 1);
            if (animation.Contains("cast") || animation.Contains("spell")) return new(0, -MathF.Abs(s) * 1.5f, 1, 1, 0, 0, -1.2f * MathF.Abs(s) - 0.4f, 0, 0);
            // idle (and anything unknown): a breathing squash and stretch
            return new(0, s * 0.8f, 1 + c * 0.035f, 1 - c * 0.035f, 0, 0, s * 0.08f, 0, t > 0.8f ? 1 : 0);
        }
    }

    /// <summary>A seeded figure: archetype, palette and proportions decided once, then drawn in any pose.</summary>
    private sealed class Figure
    {
        private readonly ProceduralArchetype _kind;
        private readonly Color _main, _accent, _skin, _metal, _dark;
        private readonly float _width, _height, _headSize;
        private readonly int _variant;
        private readonly float[] _dots = new float[12];

        public Figure(string text, int seed)
        {
            var rng = new FastRandom((ulong)(uint)seed * 2654435761UL + 1);
            _kind = ArchetypeFor(text);
            _variant = rng.Next(3);
            _main = MainColor(text, ref rng, _kind switch
            {
                ProceduralArchetype.Slime => Jitter(new Color(90, 200, 110), ref rng, 40),
                ProceduralArchetype.Coin => new Color(250, 196, 40),
                ProceduralArchetype.Tree => Jitter(new Color(70, 170, 80), ref rng, 25),
                ProceduralArchetype.Chest => new Color(150, 96, 52),
                ProceduralArchetype.Sword => new Color(200, 206, 220),
                ProceduralArchetype.Mushroom => new Color(220, 60, 60),
                ProceduralArchetype.Ghost => new Color(206, 220, 250),
                ProceduralArchetype.Robot => new Color(170, 180, 196),
                _ => Hue(ref rng),
            });
            _accent = Hue(ref rng, 0.7f, 0.95f);
            _skin = rng.Pick<Color>([new(255, 205, 160), new(222, 164, 120), new(160, 104, 72), new(250, 220, 190)]);
            _metal = new Color(176, 184, 200);
            _dark = new Color(36, 30, 48);
            _width = 0.9f + rng.NextFloat() * 0.2f;
            _height = 0.9f + rng.NextFloat() * 0.2f;
            _headSize = 0.9f + rng.NextFloat() * 0.25f;
            for (int i = 0; i < _dots.Length; i++) _dots[i] = rng.NextFloat();
        }

        public void Draw(Painter p, Pose pose)
        {
            switch (_kind)
            {
                case ProceduralArchetype.Slime: Slime(p, pose); break;
                case ProceduralArchetype.Humanoid or ProceduralArchetype.Knight or ProceduralArchetype.Wizard or ProceduralArchetype.Robot: Humanoid(p, pose); break;
                case ProceduralArchetype.Ghost: Ghost(p, pose); break;
                case ProceduralArchetype.Coin: Coin(p); break;
                case ProceduralArchetype.Gem: Gem(p); break;
                case ProceduralArchetype.Potion: Potion(p); break;
                case ProceduralArchetype.Tree: Tree(p); break;
                case ProceduralArchetype.Chest: Chest(p); break;
                case ProceduralArchetype.Sword: Sword(p); break;
                case ProceduralArchetype.Mushroom: Mushroom(p); break;
                default: Creature(p, pose); break;
            }
        }

        private static Color Shade(Color c, float k) => new((int)Math.Clamp(c.R * k, 0, 255), (int)Math.Clamp(c.G * k, 0, 255), (int)Math.Clamp(c.B * k, 0, 255), c.A);
        private static readonly Color White = new(250, 250, 252);

        private void Eyes(Painter p, Vector2 a, Vector2 b, float r, Pose pose, bool big = true)
        {
            foreach (var e in new[] { a, b })
            {
                if (pose.Blink > 0) { p.RoundRect(e, new Vector2(r, 0.7f), 0.5f, _dark, outline: false); continue; }
                if (big) p.Ellipse(e, new Vector2(r, r * 1.15f), White, outline: true, shade: 0.3f);
                p.Circle(e + new Vector2(r * 0.3f, r * 0.1f), r * (big ? 0.55f : 0.9f), _dark, outline: false);
                p.Circle(e + new Vector2(r * 0.05f, -r * 0.3f), r * 0.22f, White, outline: false);
            }
        }

        private void Slime(Painter p, Pose pose)
        {
            float w = 21 * _width, h = 17 * _height;
            p.Ellipse(new Vector2(32, 58 - h), new Vector2(w, h), _main);
            p.RoundRect(new Vector2(32, 54), new Vector2(w * 0.96f, 4), 4, _main, outline: false);
            p.Ellipse(new Vector2(24, 58 - h * 1.55f), new Vector2(5, 3), Shade(_main, 1.45f), outline: false, shade: 0);
            Eyes(p, new Vector2(26, 56 - h), new Vector2(39, 56 - h), 3.6f, pose);
            if (_variant == 1) p.Capsule(new Vector2(29, 61 - h * 0.6f), new Vector2(35, 61 - h * 0.6f), 1.1f, _dark, outline: false);
        }

        private void Creature(Painter p, Pose pose)
        {
            float w = 16 * _width, h = 15 * _height;
            var body = new Vector2(32, 54 - h);
            p.Capsule(new Vector2(24, 52), new Vector2(23, 58), 3.2f, Shade(_main, 0.75f));
            p.Capsule(new Vector2(40, 52), new Vector2(41, 58), 3.2f, Shade(_main, 0.75f));
            if (_variant != 2)
            {
                p.Polygon([body + new Vector2(-10, -h * 0.6f), body + new Vector2(-14, -h - 9), body + new Vector2(-3, -h * 0.85f)], _accent);
                p.Polygon([body + new Vector2(10, -h * 0.6f), body + new Vector2(14, -h - 9), body + new Vector2(3, -h * 0.85f)], _accent);
            }
            p.Ellipse(body, new Vector2(w, h), _main);
            p.Ellipse(body + new Vector2(0, h * 0.35f), new Vector2(w * 0.6f, h * 0.45f), Shade(_main, 1.25f), outline: false, shade: 0.4f);
            Eyes(p, body + new Vector2(-6, -h * 0.25f), body + new Vector2(6, -h * 0.25f), 3.3f, pose);
            p.Polygon([body + new Vector2(-4, h * 0.2f), body + new Vector2(4, h * 0.2f), body + new Vector2(0, h * 0.42f)], _dark, outline: false);
        }

        private void Ghost(Painter p, Pose pose)
        {
            var c = new Vector2(32, 30);
            // Two passes give one outline around the union of the parts: a dark, slightly larger silhouette first,
            // then the fills on top. A white ghost on a white backdrop needs that closed outline to survive keying.
            float o = p.Outline;
            for (int pass = 0; pass < 2; pass++)
            {
                var col = pass == 0 ? new Color(40, 40, 70) : _main;
                float g = pass == 0 ? o : 0;
                p.Ellipse(c, new Vector2(16 + g, 18 + g), col, outline: false);
                p.RoundRect(c + new Vector2(0, 12), new Vector2(16 + g, 10), 2, col, outline: false);
                for (int i = 0; i < 4; i++) p.Circle(new Vector2(20 + i * 8, 52 + (i % 2) * 2), 4.2f + g, col, outline: false);
            }
            Eyes(p, c + new Vector2(-6, -2), c + new Vector2(6, -2), 3.2f, pose, big: false);
            p.Ellipse(c + new Vector2(0, 8), new Vector2(3, 4), _dark, outline: false);
        }

        private void Humanoid(Painter p, Pose pose)
        {
            Color body = _main, legs = Shade(_main, 0.55f), boots = new(86, 56, 40);
            bool robot = _kind == ProceduralArchetype.Robot, knight = _kind == ProceduralArchetype.Knight, wizard = _kind == ProceduralArchetype.Wizard;
            if (robot) { legs = Shade(_metal, 0.7f); boots = Shade(_metal, 0.5f); }
            if (knight) legs = Shade(_metal, 0.75f);
            float legLen = 13;
            var hipB = new Vector2(29, 42); var hipF = new Vector2(34, 42);
            Vector2 Foot(Vector2 hip, float a) => hip + new Vector2(MathF.Sin(a) * legLen, MathF.Cos(a) * legLen);
            // back leg, back arm, body, front leg, head, front arm
            var footB = Foot(hipB, -pose.LegSwing); var footF = Foot(hipF, pose.LegSwing);
            p.Capsule(hipB, footB, 3.4f, Shade(legs, 0.8f));
            p.RoundRect(footB + new Vector2(1.5f, 0.5f), new Vector2(4, 2.2f), 1.5f, Shade(boots, 0.85f));
            var shoulderB = new Vector2(28, 30); var shoulderF = new Vector2(35, 30);
            float armA = pose.ArmSwing;
            p.Capsule(shoulderB, shoulderB + new Vector2(MathF.Sin(armA) * 11, MathF.Cos(armA) * 11), 2.8f, Shade(robot ? _metal : body, 0.8f));
            if (wizard) p.Polygon([new(23, 30), new(41, 30), new(44, 50), new(20, 50)], body);
            else p.RoundRect(new Vector2(31.5f, 36), new Vector2(8.5f, 9), 3, robot ? _metal : body);
            if (knight) p.RoundRect(new Vector2(31.5f, 41), new Vector2(8.5f, 1.6f), 0.8f, new Color(120, 80, 40), outline: false);
            if (robot) p.Circle(new Vector2(31.5f, 35), 2.6f, _accent, outline: false);
            if (!wizard)
            {
                p.Capsule(hipF, footF, 3.4f, legs);
                p.RoundRect(footF + new Vector2(1.5f, 0.5f), new Vector2(4, 2.2f), 1.5f, boots);
            }
            // head
            var head = new Vector2(33, 19);
            float hs = 9.5f * _headSize;
            if (robot)
            {
                p.RoundRect(head, new Vector2(hs, hs * 0.85f), 2.5f, _metal);
                p.RoundRect(head + new Vector2(2, -1), new Vector2(hs * 0.7f, 2.4f), 1.2f, _dark, outline: false);
                p.RoundRect(head + new Vector2(4, -1), new Vector2(2.5f, 1.4f), 0.7f, _accent, outline: false);
                p.Capsule(head + new Vector2(0, -hs * 0.85f), head + new Vector2(0, -hs * 0.85f - 5), 0.9f, _metal);
                p.Circle(head + new Vector2(0, -hs * 0.85f - 6), 1.8f, _accent);
            }
            else
            {
                p.Circle(head, hs, _skin);
                if (knight)
                {
                    p.Polygon([head + new Vector2(-hs - 1, 1), head + new Vector2(-hs * 0.6f, -hs - 1), head + new Vector2(hs * 0.7f, -hs - 1), head + new Vector2(hs + 1, 1), head + new Vector2(hs + 1, hs * 0.5f), head + new Vector2(-hs - 1, hs * 0.5f)], _metal);
                    p.RoundRect(head + new Vector2(3, 1), new Vector2(hs * 0.65f, 1.3f), 0.6f, _dark, outline: false);
                    p.Polygon([head + new Vector2(-2, -hs - 1), head + new Vector2(2, -hs - 1), head + new Vector2(-4, -hs - 8)], _accent);
                }
                else if (wizard)
                {
                    p.Polygon([head + new Vector2(-hs - 4, -hs * 0.35f), head + new Vector2(hs + 4, -hs * 0.35f), head + new Vector2(-2, -hs - 16)], body);
                    p.RoundRect(head + new Vector2(0, -hs * 0.4f), new Vector2(hs + 4, 1.8f), 1, Shade(body, 0.7f));
                    p.Capsule(head + new Vector2(-3, hs * 0.3f), head + new Vector2(1, hs + 7), 3.5f, new Color(236, 236, 240));
                    p.Circle(head + new Vector2(3.5f, -1), 1.3f, _dark, outline: false);
                }
                else
                {
                    var hair = _variant == 0 ? new Color(120, 64, 40) : _variant == 1 ? new Color(40, 34, 44) : new Color(236, 196, 90);
                    p.Ellipse(head + new Vector2(-1.5f, -hs * 0.45f), new Vector2(hs * 1.02f, hs * 0.62f), hair);
                    p.Circle(head + new Vector2(4, 0), 1.4f, _dark, outline: false);
                }
            }
            // front arm (+ weapon)
            float frontA = -armA + pose.Attack * 2.0f; // 0 = hanging down, pi/2 = pointing forward
            var hand = shoulderF + new Vector2(MathF.Sin(frontA), MathF.Cos(frontA)) * 11;
            if (knight || pose.Attack > 0)
            {
                var dir = Vector2.Normalize(hand - shoulderF + new Vector2(0.001f, 0));
                var tip = hand + Vector2.Transform(dir, Matrix3x2.CreateRotation(-2.2f + pose.Attack * 1.9f)) * 17;
                var side = new Vector2(-(tip - hand).Y, (tip - hand).X) * 0.09f;
                p.Polygon([hand + side, tip, hand - side], new Color(214, 222, 236));
                p.Capsule(hand - side * 2.4f, hand + side * 2.4f, 1.1f, new Color(200, 150, 50));
            }
            if (wizard)
            {
                p.Capsule(hand + new Vector2(0, 8), hand + new Vector2(0, -14), 1.3f, new Color(120, 80, 46));
                p.Circle(hand + new Vector2(0, -16), 3.2f, _accent);
            }
            p.Capsule(shoulderF, hand, 2.8f, robot ? _metal : (wizard ? body : _skin));
        }

        private void Coin(Painter p)
        {
            var c = new Vector2(32, 34);
            p.Circle(c, 20, _main);
            p.Circle(c, 14.5f, Shade(_main, 1.15f), outline: true, shade: -0.6f);
            p.RoundRect(c, new Vector2(3, 9), 1.5f, Shade(_main, 0.8f), outline: false);
            p.Ellipse(c + new Vector2(-9, -11), new Vector2(3, 2), White, outline: false, shade: 0);
        }

        private void Gem(Painter p)
        {
            Vector2[] outline = [new(18, 24), new(26, 14), new(38, 14), new(46, 24), new(32, 52)];
            p.Polygon(outline, _main);
            p.Polygon([new(18, 24), new(46, 24), new(32, 52)], Shade(_main, 0.78f), outline: false, shade: 0.4f);
            p.Polygon([new(26, 14), new(38, 14), new(34, 24), new(30, 24)], Shade(_main, 1.35f), outline: false, shade: 0);
            p.Polygon([new(22, 25), new(29, 25), new(31, 40)], Shade(_main, 1.25f), outline: false, shade: 0);
        }

        private void Potion(Painter p)
        {
            var glass = new Color(200, 220, 236, 255);
            p.Circle(new Vector2(32, 42), 15, glass);
            p.Ellipse(new Vector2(32, 45), new Vector2(12.5f, 10.5f), _main, outline: false);
            p.RoundRect(new Vector2(32, 22), new Vector2(5, 8), 2, glass);
            p.RoundRect(new Vector2(32, 13), new Vector2(6, 3.5f), 1.5f, new Color(150, 100, 60));
            p.Ellipse(new Vector2(25, 37), new Vector2(2.5f, 5), White, outline: false, shade: 0);
            p.Circle(new Vector2(36, 46), 1.6f, Shade(_main, 1.5f), outline: false);
        }

        private void Tree(Painter p)
        {
            p.RoundRect(new Vector2(32, 48), new Vector2(5, 11), 2, new Color(120, 78, 44));
            p.Circle(new Vector2(22, 30), 12 * _width, Shade(_main, 0.85f));
            p.Circle(new Vector2(42, 30), 12 * _width, Shade(_main, 0.9f));
            p.Circle(new Vector2(32, 20), 14 * _height, _main);
            for (int i = 0; i < 4; i++) p.Circle(new Vector2(20 + _dots[i] * 24, 16 + _dots[i + 4] * 18), 1.6f, _variant == 0 ? new Color(230, 60, 60) : Shade(_main, 1.35f), outline: false);
        }

        private void Chest(Painter p)
        {
            p.RoundRect(new Vector2(32, 42), new Vector2(20, 12), 2, _main);
            p.RoundRect(new Vector2(32, 25), new Vector2(20, 7), 5, Shade(_main, 1.1f));
            p.RoundRect(new Vector2(32, 32), new Vector2(20, 1.8f), 0.8f, new Color(220, 176, 60));
            p.RoundRect(new Vector2(17, 38), new Vector2(1.8f, 15), 0.8f, new Color(220, 176, 60), outline: false);
            p.RoundRect(new Vector2(47, 38), new Vector2(1.8f, 15), 0.8f, new Color(220, 176, 60), outline: false);
            p.RoundRect(new Vector2(32, 35), new Vector2(3.5f, 4.5f), 1, new Color(240, 200, 70));
        }

        private void Sword(Painter p)
        {
            p.Polygon([new(29, 46), new(29, 12), new(32, 6), new(35, 12), new(35, 46)], _main);
            p.RoundRect(new Vector2(32, 47), new Vector2(11, 2.2f), 1, new Color(210, 160, 60));
            p.RoundRect(new Vector2(32, 53), new Vector2(2.2f, 5), 1, new Color(110, 70, 40));
            p.Circle(new Vector2(32, 59), 2.6f, _accent);
            p.Polygon([new(31, 44), new(31, 13), new(32, 10)], Shade(_main, 1.3f), outline: false, shade: 0);
        }

        private void Mushroom(Painter p)
        {
            p.RoundRect(new Vector2(32, 46), new Vector2(7, 11), 3, new Color(240, 228, 210));
            p.Ellipse(new Vector2(32, 32), new Vector2(21, 14), _main);
            p.RoundRect(new Vector2(32, 39), new Vector2(20, 3), 2, _main, outline: false);
            for (int i = 0; i < 5; i++) p.Circle(new Vector2(16 + _dots[i] * 32, 23 + _dots[i + 5] * 12), 2 + _dots[i + 2] * 1.5f, White, outline: false);
        }
    }

    // ------------------------------------------------------------------ tiles

    private enum Material { Grass, Dirt, Stone, Brick, Wood, Water, Sand, Snow, Lava, Metal, Moss }

    private static Material MaterialFor(string s)
    {
        if (s.Contains("grass") || s.Contains("meadow") || s.Contains("forest") || s.Contains("jungle")) return Material.Grass;
        if (s.Contains("brick") || s.Contains("castle") || s.Contains("wall")) return Material.Brick;
        if (s.Contains("cobble") || s.Contains("stone") || s.Contains("rock") || s.Contains("cave") || s.Contains("dungeon")) return Material.Stone;
        if (s.Contains("wood") || s.Contains("plank") || s.Contains("deck") || s.Contains("floor")) return Material.Wood;
        if (s.Contains("water") || s.Contains("ocean") || s.Contains("sea") || s.Contains("lake") || s.Contains("river")) return Material.Water;
        if (s.Contains("sand") || s.Contains("desert") || s.Contains("beach")) return Material.Sand;
        if (s.Contains("snow") || s.Contains("ice") || s.Contains("winter") || s.Contains("frost")) return Material.Snow;
        if (s.Contains("lava") || s.Contains("magma") || s.Contains("volcan") || s.Contains("hell")) return Material.Lava;
        if (s.Contains("metal") || s.Contains("steel") || s.Contains("sci-fi") || s.Contains("scifi") || s.Contains("space") || s.Contains("factory")) return Material.Metal;
        if (s.Contains("moss") || s.Contains("swamp") || s.Contains("bog")) return Material.Moss;
        if (s.Contains("dirt") || s.Contains("mud") || s.Contains("soil") || s.Contains("earth")) return Material.Dirt;
        return Material.Grass;
    }

    private Texture2D RenderTile(string text, int size, int seed)
    {
        bool raw = SimulateRawOutput;
        int n = raw ? Math.Clamp(size * RawScale, 16, 256) : size;
        var p = new Painter(n, n);
        var mat = MaterialFor(text);
        var tint = ColorFor(text);
        bool tile = !raw; // the "raw" output is deliberately not seamless; fixing that is a pipeline step
        var (baseC, darkC, lightC) = mat switch
        {
            Material.Grass => (new Color(84, 168, 72), new Color(48, 118, 56), new Color(150, 210, 96)),
            Material.Dirt => (new Color(140, 98, 64), new Color(96, 64, 44), new Color(176, 132, 90)),
            Material.Stone => (new Color(132, 136, 148), new Color(70, 72, 88), new Color(176, 180, 190)),
            Material.Brick => (new Color(170, 84, 64), new Color(96, 70, 70), new Color(206, 120, 90)),
            Material.Wood => (new Color(168, 116, 70), new Color(110, 70, 42), new Color(200, 150, 96)),
            Material.Water => (new Color(52, 120, 200), new Color(32, 80, 160), new Color(130, 200, 240)),
            Material.Sand => (new Color(226, 196, 130), new Color(196, 160, 100), new Color(244, 224, 170)),
            Material.Snow => (new Color(228, 236, 248), new Color(170, 190, 222), new Color(255, 255, 255)),
            Material.Lava => (new Color(120, 30, 24), new Color(60, 16, 20), new Color(255, 170, 40)),
            Material.Metal => (new Color(120, 130, 146), new Color(70, 78, 96), new Color(180, 190, 206)),
            _ => (new Color(80, 120, 70), new Color(44, 76, 50), new Color(130, 160, 90)),
        };
        if (tint is { } tc) { baseC = Color.Lerp(baseC, tc, 0.55f); darkC = Color.Lerp(darkC, Shade(tc, 0.55f), 0.5f); lightC = Color.Lerp(lightC, tc, 0.3f); }

        for (int y = 0; y < n; y++)
        for (int x = 0; x < n; x++)
        {
            float u = (x + 0.5f) / n, v = (y + 0.5f) / n;
            float f = Noise.Fbm(u, v, 4, tile, seed, 3);
            float k; // 0 = dark, 0.5 = base, 1 = light
            switch (mat)
            {
                case Material.Stone:
                {
                    var (f1, f2, id) = Noise.Cells(u, v, 4, tile, seed);
                    float edge = f2 - f1;
                    k = edge < 0.08f ? 0.05f : 0.35f + Noise.Hash(id, 3, seed) * 0.3f + (f - 0.5f) * 0.4f + (0.25f - f1) * 0.5f;
                    break;
                }
                case Material.Lava:
                {
                    var (f1, f2, _) = Noise.Cells(u, v, 3, tile, seed);
                    float edge = f2 - f1;
                    k = edge < 0.1f ? 1f - edge * 4 : 0.15f + f * 0.4f;
                    break;
                }
                case Material.Brick:
                {
                    int rows = 4; float by = v * rows; int row = (int)by;
                    float bx = u * 2 + (row % 2) * 0.5f; int col = (int)MathF.Floor(bx);
                    float fx = bx - col, fy = by - row;
                    bool mortar = fx < 0.04f || fx > 0.96f || fy < 0.07f || fy > 0.93f;
                    k = mortar ? 0.08f : 0.38f + Noise.Hash(((col % 2) + 2) % 2, row, seed) * 0.25f + (f - 0.5f) * 0.5f;
                    break;
                }
                case Material.Wood:
                {
                    int planks = 4; float py = v * planks; int plank = (int)py;
                    float grain = Noise.Value(u * 2, py * 10, tile ? 2 : 0, seed + plank * 13);
                    bool gap = py - plank < 0.06f;
                    k = gap ? 0.05f : 0.3f + grain * 0.45f + Noise.Hash(plank, 1, seed) * 0.15f;
                    break;
                }
                case Material.Water:
                {
                    float w = MathF.Sin((u * 2 + f * 0.6f) * MathF.Tau * 2) * MathF.Sin((v + f * 0.3f) * MathF.Tau * 3);
                    k = 0.35f + f * 0.3f + (w > 0.75f ? 0.45f : 0);
                    break;
                }
                case Material.Metal:
                {
                    float px = u * 2 % 1, py = v * 2 % 1;
                    bool seam = px < 0.03f || py < 0.03f;
                    float rivet = MathF.Min(MathF.Min(Dist(px, py, 0.12f, 0.12f), Dist(px, py, 0.88f, 0.12f)), MathF.Min(Dist(px, py, 0.12f, 0.88f), Dist(px, py, 0.88f, 0.88f)));
                    k = seam ? 0.05f : rivet < 0.05f ? 0.95f : 0.42f + (f - 0.5f) * 0.25f + (0.5f - py) * 0.2f;
                    break;
                }
                default:
                    k = 0.2f + f * 0.6f;
                    break;
            }
            // Speckles and grass blades give the tile texture at pixel-art scale.
            float speck = Noise.Hash(x * 7 / Math.Max(1, n / 32), y * 7 / Math.Max(1, n / 32), seed + 5);
            if (mat is Material.Grass or Material.Moss)
            {
                float blade = Noise.Value(u * 16, v * 5, tile ? 16 : 0, seed + 9);
                k += blade > 0.72f ? 0.32f : blade < 0.2f ? -0.25f : 0;
            }
            else if (mat is Material.Sand or Material.Dirt or Material.Snow) k += speck > 0.94f ? 0.25f : speck < 0.04f ? -0.25f : 0;
            if (raw)
            {
                // What image models do to a "tile": a light gradient and low-frequency blotches that ignore the wrap.
                k += (0.5f - u) * 0.22f + (Noise.Value(u * 1.7f + 3, v * 1.7f + 5, 0, seed + 3) - 0.5f) * 0.2f;
            }
            k = Math.Clamp(k, 0, 1);
            Color c = k < 0.5f ? Color.Lerp(darkC, baseC, k * 2) : Color.Lerp(baseC, lightC, (k - 0.5f) * 2);
            p.Set(x, y, c.R / 255f, c.G / 255f, c.B / 255f);
        }
        return p.ToTexture();
    }

    private static float Dist(float x, float y, float cx, float cy) => MathF.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
    private static Color Shade(Color c, float k) => new((int)Math.Clamp(c.R * k, 0, 255), (int)Math.Clamp(c.G * k, 0, 255), (int)Math.Clamp(c.B * k, 0, 255), c.A);

    // ------------------------------------------------------------------ backgrounds

    private static Texture2D RenderBackground(string text, int width, int height, int seed)
    {
        var p = new Painter(width, height);
        bool night = text.Contains("night") || text.Contains("dark") || text.Contains("space");
        var top = night ? new Color(14, 16, 44) : new Color(96, 160, 236);
        var bottom = night ? new Color(60, 40, 90) : new Color(210, 232, 250);
        p.Backdrop(top, bottom, seed, 0.004f);
        var hill = ColorFor(text) ?? (night ? new Color(40, 50, 90) : new Color(80, 150, 90));
        for (int layer = 0; layer < 3; layer++)
        {
            float baseY = height * (0.55f + layer * 0.14f);
            var c = Color.Lerp(Color.Lerp(hill, bottom, 0.55f - layer * 0.25f), Shade(hill, 0.6f), layer * 0.25f);
            for (int x = 0; x < width; x++)
            {
                float u = (float)x / width;
                float h = baseY - Noise.Fbm(u, layer * 0.37f, 3 + layer, true, seed + layer * 17, 3) * height * 0.28f;
                for (int y = Math.Max(0, (int)h); y < height; y++) p.Set(x, y, c.R / 255f, c.G / 255f, c.B / 255f);
            }
        }
        return p.ToTexture();
    }

    internal static int Fnv(string s)
    {
        unchecked
        {
            uint h = 2166136261;
            foreach (char ch in s) { h ^= ch; h *= 16777619; }
            return (int)(h & 0x7FFFFFFF);
        }
    }
}
