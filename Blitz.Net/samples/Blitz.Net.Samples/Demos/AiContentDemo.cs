using System.Numerics;
using Blitz.Net.AI.Content;
using Blitz.Net.AI.Llm;
using Blitz.Net.Graphics;
using Blitz.Net.Input;
using Blitz.Net.Mathematics;
using Blitz.Net.Samples.Shared;
using Blitz.Net.Tilemaps;

namespace Blitz.Net.Samples.Demos;

/// <summary>
/// The AI asset pipeline, stage by stage. The offline <see cref="ProceduralImageGenerator"/> stands in for an image
/// model (it paints big, soft-edged renders on a plain backdrop, like a real model), and the same post-processing a
/// real generation goes through turns them into game assets: background removal, majority downscaling, a palette
/// and an outline, a sprite sheet sliced by its alpha gaps into animations, and a Blob47 terrain set auto-tiled
/// into an island. Set BLITZ_IMAGE_* to point <see cref="AiAssetGenerator"/> at OpenAI or Azure instead.
/// </summary>
public sealed class AiContentDemo : DemoGame
{
    private static readonly string[] Subjects = ["green slime", "blue knight", "purple wizard", "orange creature", "robot", "red potion"];
    private static readonly string[] Animations = ["idle", "walk", "attack"];
    private static readonly string[] StageNames = ["1 RAW", "2 KEYED", "3 PIXELATED", "4 PALETTE", "5 ANIMATED"];
    private static readonly (string Name, Palette? Palette)[] Palettes = [("auto 16", null), ("PICO-8", Palette.Pico8), ("Sweetie 16", Palette.Sweetie16), ("Game Boy", Palette.GameBoy)];

    private static readonly Color Ink = Color.FromHex("#16132E"), Panel = Color.FromHex("#221E44"), PanelHi = Color.FromHex("#2C2757"),
        Line = Color.FromHex("#3A3468"), Amber = Color.FromHex("#FFC400"), Cyan = Color.FromHex("#5EE6D0"),
        Text = Color.FromHex("#ECEAF7"), Muted = Color.FromHex("#9C97C4");

    private const int CardW = 118, CardH = 122, CardY = 50, Art = 96, Tile = 16;

    private readonly ProceduralImageGenerator _generator = new();
    private readonly AiAssetPrompts _prompts = new(AssetStyle.PixelArt16);
    private int _subject, _seed, _focus, _paletteIndex;

    private AssetPrompt _prompt = null!;
    private ProcessedImage _sprite = null!;
    private GeneratedSpriteSheet _sheet = null!;
    private GeneratedTileset _tiles = null!;
    private Texture2D _water = null!;
    private AutoTiler _tiler = null!;
    private readonly bool[] _land = new bool[14 * 9];
    private const int IslandW = 14, IslandH = 9;
    private double _generateMs;

    public AiContentDemo() : base("AI Asset Pipeline") { }

    protected override void Initialize()
    {
        // Terrain: one material image per theme, composed into a 47-variant auto-tile set.
        var grassRaw = _generator.Render(ImageRequest.From(_prompts.Tile("grassy meadow ground", Tile), ImageKind.Tile, "grassy meadow"));
        _tiles = AiAssetGenerator.ComposeTileset(grassRaw, new TilesetOptions { TileSize = Tile, PaletteSize = 10 });
        _tiler = _tiles.CreateAutoTiler(1);
        var waterRaw = _generator.Render(ImageRequest.From(_prompts.Tile("ocean water", Tile), ImageKind.Tile, "ocean water"));
        _water = AssetPostProcessor.Process(waterRaw, PostProcessOptions.Tile(Tile, 6)).Result;
        BuildIsland(7);
        Generate();
    }

    private void BuildIsland(int seed)
    {
        var rng = new FastRandom((ulong)seed);
        float ox = rng.NextFloat() * 10, oy = rng.NextFloat() * 10;
        for (int y = 0; y < IslandH; y++)
        for (int x = 0; x < IslandW; x++)
        {
            float dx = (x - IslandW / 2f + 0.5f) / (IslandW / 2f), dy = (y - IslandH / 2f + 0.5f) / (IslandH / 2f);
            float n = MathF.Sin(x * 0.9f + ox) * 0.18f + MathF.Cos(y * 1.1f + oy) * 0.18f;
            _land[y * IslandW + x] = dx * dx + dy * dy < 0.62f + n;
        }
    }

    private void Generate()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        string subject = Subjects[_subject];
        var palette = Palettes[_paletteIndex].Palette;

        // 1. "Generate": the offline generator answers the same request an image model would get.
        _prompt = _prompts.Sprite(subject, 32);
        var raw = _generator.Generate(ImageRequest.From(_prompt, ImageKind.Sprite, subject) with { Seed = _seed == 0 ? null : _seed })[0].Image;

        // 2-4. Post-process: flood the backdrop away, majority-downscale to 32 px, palette, outline.
        _sprite = AssetPostProcessor.Process(raw, PostProcessOptions.PixelArtSprite(32) with { FixedPalette = palette });

        // 5. A sheet with one row per animation, sliced by alpha gaps and packed into an atlas.
        var sheetPrompt = _prompts.SpriteSheet(subject, Animations, framesPerRow: 6, frameSize: 32);
        var sheetRaw = _generator.Generate(ImageRequest.From(sheetPrompt, ImageKind.SpriteSheet, subject) with
        {
            Seed = _seed == 0 ? null : _seed, Layout = new SheetLayout(Animations, 6, 32),
        })[0].Image;
        _sheet = AiAssetGenerator.ProcessSpriteSheet(sheetRaw, Animations, new SpriteSheetOptions { FramesPerAnimation = 6, FrameSize = 32, FixedPalette = palette }, sheetPrompt, _generator.Provider);
        _generateMs = sw.Elapsed.TotalMilliseconds;

        HudLines.Clear();
        HudLines.Add($"{subject}  seed {(_seed == 0 ? "auto" : _seed.ToString())}  {Palettes[_paletteIndex].Name}  {_generateMs:0} ms");
    }

    protected override void Update(in GameTime time)
    {
        for (int i = 0; i < 5; i++)
            if (Input.IsPressed((Keys)((int)Keys.D1 + i)) || Input.IsPressed((Keys)((int)Keys.NumPad1 + i))) _focus = i;
        bool regen = false;
        if (Input.IsPressed(Keys.Tab) || Input.IsPressed(MouseButton.Left)) { _subject = (_subject + 1) % Subjects.Length; regen = true; }
        if (Input.IsPressed(Keys.Space)) { _seed++; regen = true; BuildIsland(7 + _seed); }
        if (Input.IsPressed(Keys.F)) { _paletteIndex = (_paletteIndex + 1) % Palettes.Length; regen = true; }
        if (regen) Generate();
    }

    // ------------------------------------------------------------------ draw

    protected override void Draw(in GameTime time)
    {
        Framebuffer.Clear(Ink);
        var b = Batch;
        var font = BitmapFont.Default;
        float t = (float)time.Total;
        b.Begin(Framebuffer);

        var stages = new Texture2D?[]
        {
            _sprite.Stage(AssetPostProcessor.Raw), _sprite.Stage(AssetPostProcessor.Background),
            _sprite.Stage(AssetPostProcessor.Pixelated), _sprite.Result, null,
        };
        string[] notes = ["128px soft", "flood fill", "majority 32", "pal+outline", "sliced 10fps"];
        for (int i = 0; i < 5; i++)
        {
            float x = 8 + i * (CardW + 8);
            bool focus = i == _focus;
            b.FillRect(new Rect(x - 1, CardY - 1, CardW + 2, CardH + 2), focus ? Amber : Line);
            b.FillRect(new Rect(x, CardY, CardW, CardH), Panel);
            b.DrawString(font, StageNames[i], new Vector2(x + 6, CardY + 5), focus ? Amber : Text);
            var area = new Rect(x + (CardW - Art) / 2f, CardY + 18, Art, Art);
            Checker(b, area);
            var img = i == 4 ? FrameAt("walk", t) : stages[i];
            if (img != null) DrawFit(b, img, area);
            b.DrawString(font, notes[i], new Vector2(x + 6, CardY + CardH - 2), Muted);
            if (i < 4) b.FillTriangle(new Vector2(x + CardW + 2, CardY + 62), new Vector2(x + CardW + 6, CardY + 66), new Vector2(x + CardW + 2, CardY + 70), Cyan);
        }

        DrawDetail(b, font, new Rect(8, 184, 396, 168), t);
        DrawIsland(b, font, new Rect(412, 184, IslandW * Tile, 168), t);
        b.End();
        DrawHud();
    }

    private Texture2D FrameAt(string animation, float t)
    {
        var frames = _sheet.Frames[animation];
        return frames[(int)(t * 10) % frames.Length];
    }

    private static void Checker(SpriteBatch b, Rect r)
    {
        b.FillRect(r, new Color(28, 25, 64));
        for (float y = r.Y; y < r.Bottom; y += 8)
        for (float x = r.X; x < r.Right; x += 8)
            if (((int)((x - r.X) / 8) + (int)((y - r.Y) / 8)) % 2 == 0) b.FillRect(new Rect(x, y, MathF.Min(8, r.Right - x), MathF.Min(8, r.Bottom - y)), new Color(35, 32, 80));
    }

    /// <summary>Draws an image centred in a box: integer scale-up for pixel art, plain scale-down for big renders.</summary>
    private static void DrawFit(SpriteBatch b, Texture2D img, Rect area)
    {
        float k = MathF.Min(area.Width / img.Width, area.Height / img.Height);
        if (k >= 1) k = MathF.Floor(k);
        var size = new Vector2(img.Width, img.Height) * k;
        b.Draw(img, area.Center - size / 2, Color.White, 0, Vector2.Zero, new Vector2(k), SpriteEffects.None);
    }

    private void DrawDetail(SpriteBatch b, BitmapFont font, Rect r, float t)
    {
        b.FillRect(r, Panel);
        b.FillRect(new Rect(r.X, r.Y, 3, r.Height), Amber);
        float x = r.X + 10, y = r.Y + 6;
        b.DrawString(font, "STAGE " + StageNames[_focus], new Vector2(x, y), Amber);
        y += 14;
        switch (_focus)
        {
            case 0:
                b.DrawString(font, $"{_generator.Provider} generator, prompt:", new Vector2(x, y), Muted);
                y += 12;
                foreach (var line in Wrap(_prompt.Prompt, 46).Take(10)) { b.DrawString(font, line, new Vector2(x, y), Cyan); y += 11; }
                break;
            case 1:
            {
                var raw = _sprite.Stage(AssetPostProcessor.Raw)!;
                var bg = _sprite.Stage(AssetPostProcessor.Background)!;
                int kept = bg.Pixels.Count(p => p >> 24 != 0);
                Detail(b, font, ref y, x, "backdrop", BackgroundRemoval.EstimateBackground(raw).ToString());
                Detail(b, font, ref y, x, "kept", $"{kept * 100 / bg.Pixels.Length}% of {bg.Pixels.Length:N0} px");
                Detail(b, font, ref y, x, "edges", "unblended, binary");
                Checker(b, new Rect(x, y + 4, 64, 64));
                DrawFit(b, bg, new Rect(x, y + 4, 64, 64));
                break;
            }
            case 2:
            {
                var px = _sprite.Stage(AssetPostProcessor.Pixelated)!;
                Detail(b, font, ref y, x, "filter", "Majority");
                Detail(b, font, ref y, x, "size", $"{px.Width}x{px.Height}, {Palette.CountColors(px)} colours");
                Checker(b, new Rect(x, y + 4, 96, 96));
                DrawFit(b, px, new Rect(x, y + 4, 96, 96));
                break;
            }
            case 3:
            {
                var pal = _sprite.Palette;
                Detail(b, font, ref y, x, "palette", Palettes[_paletteIndex].Name + (pal != null ? $" ({pal.Count})" : ""));
                if (pal != null)
                {
                    int i = 0;
                    foreach (var c in pal.ByLuminance())
                    {
                        b.FillRect(new Rect(x + i % 8 * 26, y + 4 + i / 8 * 26, 24, 24), c);
                        i++;
                    }
                    y += 8 + ((i + 7) / 8) * 26;
                }
                Detail(b, font, ref y, x, "outline", "1 px, 4-way");
                Checker(b, new Rect(x + 270, r.Y + 40, 96, 96));
                DrawFit(b, _sprite.Result, new Rect(x + 270, r.Y + 40, 96, 96));
                break;
            }
            default:
            {
                // The cleaned sheet with the detected frame rectangles, then every animation playing.
                var sheet = _sheet.Cleaned;
                float k = MathF.Min(240f / sheet.Width, 120f / sheet.Height);
                var area = new Rect(x, y + 2, sheet.Width * k, sheet.Height * k);
                Checker(b, area);
                b.Draw(sheet, area.Position, Color.White, 0, Vector2.Zero, new Vector2(k), SpriteEffects.None);
                foreach (var row in _sheet.FrameRects)
                    foreach (var f in row)
                        b.DrawRect(new Rect(area.X + f.X * k, area.Y + f.Y * k, f.Width * k, f.Height * k), Cyan, 1);
                b.DrawString(font, _sheet.FramesDetected ? "found by alpha gaps" : "grid fallback", new Vector2(x, area.Bottom + 4), Muted);
                for (int i = 0; i < Animations.Length; i++)
                {
                    var frame = FrameAt(Animations[i], t);
                    float ax = x + 262, ay = y + 2 + i * 46;
                    b.Draw(frame, new Vector2(ax, ay), Color.White, 0, Vector2.Zero, new Vector2(1.25f), SpriteEffects.None);
                    b.DrawString(font, Animations[i], new Vector2(ax + 46, ay + 14), Text);
                    b.DrawString(font, $"x{_sheet.Animations[Animations[i]].Frames.Length}", new Vector2(ax + 46, ay + 26), Muted);
                }
                break;
            }
        }
    }

    private static void Detail(SpriteBatch b, BitmapFont font, ref float y, float x, string label, string value)
    {
        b.DrawString(font, label, new Vector2(x, y), Muted);
        b.DrawString(font, value, new Vector2(x + 80, y), Text);
        y += 13;
    }

    private void DrawIsland(SpriteBatch b, BitmapFont font, Rect r, float t)
    {
        // Water: the seamless water tile repeated (with a slow scroll), land: Blob47 variants picked by the AutoTiler.
        int off = (int)(t * 4) % Tile;
        for (int y = -1; y < IslandH + 1; y++)
        for (int x = -1; x < IslandW + 1; x++)
        {
            var p = new Vector2(r.X + x * Tile + off, r.Y + 14 + y * Tile);
            if (p.X < r.X - Tile + 1 || p.X > r.Right - 1 || p.Y < r.Y + 14 - Tile + 1 || p.Y > r.Bottom - 1) continue;
            // clip against the panel so the scroll does not spill out
            int cx0 = (int)MathF.Max(0, r.X - p.X), cy0 = (int)MathF.Max(0, r.Y + 14 - p.Y);
            int cx1 = (int)MathF.Min(Tile, r.Right - p.X), cy1 = (int)MathF.Min(Tile, r.Bottom - p.Y);
            if (cx1 <= cx0 || cy1 <= cy0) continue;
            b.Draw(new TextureRegion(_water, new RectI(cx0, cy0, cx1 - cx0, cy1 - cy0)), p + new Vector2(cx0, cy0), Color.White);
        }
        bool IsLand(int x, int y) => x >= 0 && y >= 0 && x < IslandW && y < IslandH && _land[y * IslandW + x];
        for (int y = 0; y < IslandH; y++)
        for (int x = 0; x < IslandW; x++)
        {
            if (!IsLand(x, y)) continue;
            ushort id = _tiler.TileForMask(_tiler.ComputeMask(x, y, IsLand));
            b.Draw(_tiles.TileSet[id].Region, new Vector2(r.X + x * Tile, r.Y + 14 + y * Tile), Color.White);
        }
        b.FillRect(new Rect(r.X, r.Y, r.Width, 13), Panel);
        b.DrawString(font, "BLOB47 AUTO-TILED", new Vector2(r.X + 4, r.Y + 2), Amber);
        b.DrawRect(new Rect(r.X - 1, r.Y - 1, r.Width + 2, r.Height + 2), Line, 1);
    }

    private static IEnumerable<string> Wrap(string text, int width)
    {
        var line = new System.Text.StringBuilder();
        foreach (var word in text.Split(' '))
        {
            if (line.Length + word.Length + 1 > width && line.Length > 0) { yield return line.ToString(); line.Clear(); }
            if (line.Length > 0) line.Append(' ');
            line.Append(word);
        }
        if (line.Length > 0) yield return line.ToString();
    }
}
