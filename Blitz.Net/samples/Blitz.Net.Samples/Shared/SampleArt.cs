using System.Numerics;
using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;
using Blitz.Net.Tilemaps;

namespace Blitz.Net.Samples.Shared;

/// <summary>
/// All sample art is generated in code with the engine's own rasterizer, so the samples (and the browser
/// gallery) ship with zero image files. It also shows that a <see cref="Texture2D"/> is just a canvas.
/// </summary>
public static class SampleArt
{
    private static readonly Dictionary<string, object> Cache = [];

    private static T Cached<T>(string key, Func<T> make) where T : notnull
    {
        lock (Cache)
        {
            if (Cache.TryGetValue(key, out var v)) return (T)v;
            var made = make();
            Cache[key] = made;
            return made;
        }
    }

    public static readonly Color Outline = new(26, 20, 36);
    public static readonly Color Skin = new(255, 205, 160);
    public static readonly Color Hair = new(120, 64, 40);
    public static readonly Color Shirt = new(52, 140, 246);
    public static readonly Color Pants = new(46, 52, 96);
    public static readonly Color Boots = new(90, 56, 40);

    private static void Draw(Texture2D t, Action<SpriteBatch> draw)
    {
        var b = new SpriteBatch { ParallelThreshold = int.MaxValue };
        b.Begin(t);
        draw(b);
        b.End();
    }

    private static void Limb(SpriteBatch b, Vector2 from, float angle, float length, float width, Color c)
    {
        var to = from + MathB.FromAngle(angle + MathF.PI / 2, length);
        b.DrawLine(from, to, Outline, width + 2);
        b.FillCircle(to, (width + 2) / 2, Outline);
        b.DrawLine(from, to, c, width);
        b.FillCircle(to, width / 2, c);
    }

    /// <summary>Draws the hero (32×32) with given limb angles and body bob.</summary>
    private static Texture2D HeroFrame(float legL, float legR, float armL, float armR, float bob, bool jump = false)
    {
        var t = new Texture2D(32, 32);
        Draw(t, b =>
        {
            var hip = new Vector2(16, 20 + bob);
            var shoulder = new Vector2(16, 13 + bob);
            Limb(b, shoulder + new Vector2(-1, 0), armL, 7, 3, new Color(40, 110, 210));
            Limb(b, hip + new Vector2(-2, 0), legL, 8, 4, Pants);
            Limb(b, hip + new Vector2(2, 0), legR, 8, 4, Pants);
            // body
            b.FillRect(new Rect(10, 11 + bob, 12, 11), Outline);
            b.FillRect(new Rect(11, 12 + bob, 10, 9), Shirt);
            b.FillRect(new Rect(11, 19 + bob, 10, 2), new Color(255, 196, 0));
            // head
            b.FillCircle(new Vector2(17, 7 + bob), 7, Outline);
            b.FillCircle(new Vector2(17, 7 + bob), 6, Skin);
            b.FillRect(new Rect(11, 1 + bob, 12, 4), Hair);
            b.FillRect(new Rect(11, 4 + bob, 3, 3), Hair);
            b.FillRect(new Rect(19, 6 + bob, 2, jump ? 2 : 3), Outline);
            Limb(b, shoulder + new Vector2(2, 0), armR, 7, 3, Shirt);
        });
        return t;
    }

    /// <summary>Hero animation frames: idle (2), run (6), jump (1), fall (1).</summary>
    public static Dictionary<string, TextureRegion[]> Hero() => Cached("hero", () =>
    {
        var d = new Dictionary<string, TextureRegion[]>
        {
            ["idle"] = [HeroFrame(0.05f, -0.05f, 0.1f, -0.1f, 0), HeroFrame(0.05f, -0.05f, 0.15f, -0.15f, 1)],
            ["jump"] = [HeroFrame(-0.7f, 0.5f, 2.4f, -2.2f, -1, jump: true)],
            ["fall"] = [HeroFrame(0.4f, -0.3f, 1.4f, -1.2f, 0, jump: true)],
        };
        var run = new TextureRegion[6];
        for (int i = 0; i < 6; i++)
        {
            float p = i / 6f * MathB.Tau;
            run[i] = HeroFrame(MathF.Sin(p) * 0.8f, -MathF.Sin(p) * 0.8f, -MathF.Sin(p) * 0.9f, MathF.Sin(p) * 0.9f, MathF.Abs(MathF.Cos(p)) * -1.5f);
        }
        d["run"] = run;
        return d;
    });

    /// <summary>Squishy slime enemy, 4 frames, 24×18.</summary>
    public static TextureRegion[] Slime(Color body) => Cached("slime" + body, () =>
        Enumerable.Range(0, 4).Select(i =>
        {
            float squash = MathF.Sin(i / 4f * MathB.Tau) * 2f;
            var t = new Texture2D(24, 18);
            Draw(t, b =>
            {
                float h = 12 - squash, w = 10 + squash * 0.6f;
                var c = new Vector2(12, 17 - h / 2);
                b.FillCircle(c, w + 1, Outline);
                b.FillRect(new Rect(12 - w - 1, c.Y, w * 2 + 2, h / 2 + 1), Outline);
                b.FillCircle(c, w, body);
                b.FillRect(new Rect(12 - w, c.Y, w * 2, h / 2), body);
                b.FillCircle(c + new Vector2(-4, -3), 2.5f, Color.White);
                b.FillCircle(c + new Vector2(4, -3), 2.5f, Color.White);
                b.FillCircle(c + new Vector2(-3.5f, -2.5f), 1.2f, Outline);
                b.FillCircle(c + new Vector2(4.5f, -2.5f), 1.2f, Outline);
                b.FillCircle(c + new Vector2(-6, -6), 2f, Color.White.WithAlpha(0.5f));
            });
            return new TextureRegion(t);
        }).ToArray());

    /// <summary>Spinning coin, 8 frames, 16×16.</summary>
    public static TextureRegion[] Coin() => Cached("coin", () =>
        Enumerable.Range(0, 8).Select(i =>
        {
            float w = MathF.Abs(MathF.Cos(i / 8f * MathF.PI)) * 6 + 1;
            var t = new Texture2D(16, 16);
            Draw(t, b =>
            {
                b.FillQuad(new(8 - w - 1, 1), new(8 + w + 1, 1), new(8 + w + 1, 15), new(8 - w - 1, 15), new Color(150, 90, 0));
                b.FillQuad(new(8 - w, 2), new(8 + w, 2), new(8 + w, 14), new(8 - w, 14), Color.Yellow);
                if (w > 3) b.FillRect(new Rect(8 - w / 3, 4, MathF.Max(1, w / 3), 8), new Color(255, 245, 180));
            });
            return new TextureRegion(t);
        }).ToArray());

    /// <summary>A small bunny for the sprite stress test, 16×20.</summary>
    public static Texture2D Bunny() => Cached("bunny", () =>
    {
        var t = new Texture2D(16, 20);
        Draw(t, b =>
        {
            b.FillRect(new Rect(3, 0, 3, 8), Outline); b.FillRect(new Rect(10, 0, 3, 8), Outline);
            b.FillRect(new Rect(4, 1, 1, 6), new Color(255, 170, 190)); b.FillRect(new Rect(11, 1, 1, 6), new Color(255, 170, 190));
            b.FillCircle(new Vector2(8, 13), 7, Outline);
            b.FillCircle(new Vector2(8, 13), 6, Color.White);
            b.FillCircle(new Vector2(6, 12), 1, Outline); b.FillCircle(new Vector2(10, 12), 1, Outline);
            b.FillCircle(new Vector2(8, 15), 1, new Color(255, 120, 150));
        });
        return t;
    });

    public static Texture2D Crate(int size = 24) => Cached("crate" + size, () =>
    {
        var t = new Texture2D(size, size);
        Draw(t, b =>
        {
            b.FillRect(new Rect(0, 0, size, size), new Color(90, 55, 25));
            b.FillRect(new Rect(2, 2, size - 4, size - 4), new Color(170, 110, 50));
            b.DrawLine(new Vector2(3, 3), new Vector2(size - 3, size - 3), new Color(110, 70, 30), 3);
            b.DrawLine(new Vector2(size - 3, 3), new Vector2(3, size - 3), new Color(110, 70, 30), 3);
            b.DrawRect(new Rect(2, 2, size - 4, size - 4), new Color(120, 75, 35), 2);
        });
        return t;
    });

    public static Texture2D Ball(int size, Color color) => Cached($"ball{size}{color}", () =>
    {
        var t = new Texture2D(size, size);
        Draw(t, b =>
        {
            var c = new Vector2(size / 2f);
            b.FillCircle(c, size / 2f - 0.5f, Outline);
            b.FillCircle(c, size / 2f - 2f, color);
            b.FillCircle(c - new Vector2(size / 6f), size / 6f, Color.White.WithAlpha(0.6f));
        });
        return t;
    });

    // ------------------------------------------------------------------ tiles (16×16)

    public const int Tile = 16;

    /// <summary>Tile ids in <see cref="TileSet"/> from <see cref="CreateTileSet"/>.</summary>
    public static class Tiles
    {
        /// <summary>First of 16 autotile ground variants (mask order N=1,E=2,S=4,W=8).</summary>
        public const ushort GroundFirst = 1;
        public const ushort Stone = 17, Brick = 18, Water = 19, Lava = 20, Plank = 21, Spikes = 22, Grass = 23, Flower = 24, Sand = 25, Snow = 26, DarkStone = 27, Ladder = 28, Meadow = 29, MeadowFlower = 30;
    }

    /// <summary>The sample tile set: 16 autotiled ground variants plus assorted blocks, water and lava (animated).</summary>
    public static TileSet CreateTileSet() => Cached("tileset", () =>
    {
        var sheet = new Texture2D(Tile * 16, Tile * 4);
        var set = new TileSet(Tile, Tile);
        var rng = new FastRandom(11);
        int slot = 0;
        TextureRegion Paint(Action<SpriteBatch, FastRandom> paint)
        {
            int sx = slot % 16 * Tile, sy = slot / 16 * Tile;
            slot++;
            var t = new Texture2D(Tile, Tile);
            var r = rng;
            Draw(t, b => paint(b, r));
            rng = r;
            rng.NextUInt();
            sheet.Blit(t, sx, sy);
            return new TextureRegion(sheet, new RectI(sx, sy, Tile, Tile));
        }

        void Speckle(SpriteBatch b, FastRandom r, Color c, int n)
        {
            for (int i = 0; i < n; i++) b.FillRect(new Rect(r.Next(1, Tile - 2), r.Next(1, Tile - 2), 1, 1), c);
        }

        // 16 ground variants
        for (int m = 0; m < 16; m++)
        {
            bool n = (m & 1) != 0, e = (m & 2) != 0, s = (m & 4) != 0, w = (m & 8) != 0;
            var region = Paint((b, r) =>
            {
                b.FillRect(new Rect(0, 0, Tile, Tile), new Color(140, 92, 56));
                Speckle(b, r, new Color(110, 70, 42), 9);
                Speckle(b, r, new Color(170, 120, 80), 5);
                if (!n) { b.FillRect(new Rect(0, 0, Tile, 5), new Color(70, 170, 70)); b.FillRect(new Rect(0, 5, Tile, 1), new Color(40, 120, 50)); b.FillRect(new Rect(0, 0, Tile, 1), new Color(130, 220, 110)); }
                if (!e) b.FillRect(new Rect(Tile - 1, n ? 0 : 5, 1, Tile), new Color(80, 50, 30));
                if (!w) b.FillRect(new Rect(0, n ? 0 : 5, 1, Tile), new Color(80, 50, 30));
                if (!s) b.FillRect(new Rect(0, Tile - 1, Tile, 1), new Color(80, 50, 30));
            });
            set.Add(region, TileFlags.Solid | TileFlags.Opaque);
        }
        set.Add(Paint((b, r) => { b.FillRect(new Rect(0, 0, Tile, Tile), new Color(110, 112, 128)); Speckle(b, r, new Color(90, 92, 106), 12); b.DrawRect(new Rect(0, 0, Tile, Tile), new Color(70, 72, 86)); }), TileFlags.Solid | TileFlags.Opaque);
        set.Add(Paint((b, _) =>
        {
            b.FillRect(new Rect(0, 0, Tile, Tile), new Color(90, 40, 36));
            for (int y = 0; y < 4; y++) for (int x = -1; x < 3; x++)
                b.FillRect(new Rect(x * 8 + (y % 2) * 4 + 1, y * 4 + 1, 6, 2), new Color(170, 72, 60));
        }), TileFlags.Solid | TileFlags.Opaque);
        // water & lava: animated
        TextureRegion[] Liquid(Color a, Color c) => Enumerable.Range(0, 4).Select(f => Paint((b, _) =>
        {
            b.FillRect(new Rect(0, 0, Tile, Tile), a);
            for (int x = 0; x < Tile; x++)
            {
                float y = 3 + MathF.Sin((x + f * 4) / 16f * MathB.Tau) * 1.5f;
                b.FillRect(new Rect(x, y, 1, 2), c);
            }
        })).ToArray();
        var water = Liquid(new Color(40, 110, 220, 200), new Color(140, 200, 255, 220));
        var lava = Liquid(new Color(230, 80, 20), new Color(255, 200, 60));
        ushort wid = set.Add(water[0]); set[wid].AnimationFrames = water; set[wid].NavCost = 4;
        ushort lid = set.Add(lava[0], TileFlags.Hazard); set[lid].AnimationFrames = lava; set[lid].NavCost = 0;
        set.Add(Paint((b, _) => { b.FillRect(new Rect(0, 0, Tile, 5), new Color(150, 100, 50)); b.FillRect(new Rect(0, 4, Tile, 1), new Color(90, 60, 30)); }), TileFlags.OneWay);
        set.Add(Paint((b, _) =>
        {
            for (int i = 0; i < 4; i++) b.FillTriangle(new(i * 4, Tile), new(i * 4 + 4, Tile), new(i * 4 + 2, Tile - 8), new Color(200, 200, 215));
        }), TileFlags.Hazard);
        set.Add(Paint((b, r) => { for (int i = 0; i < 6; i++) { float x = r.Next(1, 15); b.DrawLine(new(x, Tile), new(x + r.NextFloat(-2, 2), Tile - r.Next(4, 9)), new Color(80, 190, 80)); } }));
        set.Add(Paint((b, r) => { b.DrawLine(new(8, Tile), new(8, 7), new Color(60, 150, 60)); b.FillCircle(new(8, 6), 3, Color.FromHsv(r.Next(360), 0.6f, 1f)); b.FillCircle(new(8, 6), 1, Color.Yellow); }));
        set.Add(Paint((b, r) => { b.FillRect(new Rect(0, 0, Tile, Tile), new Color(230, 200, 130)); Speckle(b, r, new Color(200, 170, 100), 10); }), TileFlags.Solid);
        set.Add(Paint((b, r) => { b.FillRect(new Rect(0, 0, Tile, Tile), new Color(235, 240, 250)); Speckle(b, r, new Color(200, 210, 230), 8); }), TileFlags.Solid);
        set.Add(Paint((b, r) => { b.FillRect(new Rect(0, 0, Tile, Tile), new Color(44, 42, 58)); Speckle(b, r, new Color(60, 58, 78), 10); b.DrawRect(new Rect(0, 0, Tile, Tile), new Color(30, 28, 40)); }), TileFlags.Solid | TileFlags.Opaque);
        set.Add(Paint((b, _) => { b.FillRect(new Rect(3, 0, 2, Tile), new Color(150, 100, 50)); b.FillRect(new Rect(11, 0, 2, Tile), new Color(150, 100, 50)); for (int y = 2; y < Tile; y += 5) b.FillRect(new Rect(3, y, 10, 2), new Color(180, 125, 65)); }), TileFlags.Climbable);
        set.Add(Paint((b, r) => { b.FillRect(new Rect(0, 0, Tile, Tile), new Color(86, 168, 78)); Speckle(b, r, new Color(70, 145, 64), 14); Speckle(b, r, new Color(120, 200, 100), 6); }));
        set.Add(Paint((b, r) =>
        {
            b.FillRect(new Rect(0, 0, Tile, Tile), new Color(86, 168, 78)); Speckle(b, r, new Color(70, 145, 64), 10);
            for (int i = 0; i < 3; i++) { var p = new Vector2(r.Next(3, 13), r.Next(3, 13)); b.FillCircle(p, 1.6f, Color.FromHsv(r.Next(360), 0.5f, 1f)); b.FillRect(new Rect(p.X - 0.5f, p.Y - 0.5f, 1, 1), Color.Yellow); }
        }));
        sheet.Name = "sample-tiles";
        return set;
    });

    /// <summary>Parallax sky gradient with soft hills, sized to the viewport.</summary>
    public static Texture2D Sky(int w, int h) => Cached($"sky{w}x{h}", () => TextureFactory.VerticalGradient(w, h, new Color(70, 140, 230), new Color(190, 225, 255)));

    public static Texture2D Hills(int w, int h, Color color, float seed) => Cached($"hills{w}{h}{color}{seed}", () =>
    {
        var t = new Texture2D(w, h);
        uint c = color.Premultiplied();
        for (int x = 0; x < w; x++)
        {
            float y = h * 0.55f + MathF.Sin((x / (float)w * 3 + seed) * MathB.Tau) * h * 0.12f + MathF.Sin((x / (float)w * 7 + seed * 2) * MathB.Tau) * h * 0.06f;
            for (int yy = Math.Max(0, (int)y); yy < h; yy++) t.Pixels[yy * w + x] = c;
        }
        return t;
    });
}
