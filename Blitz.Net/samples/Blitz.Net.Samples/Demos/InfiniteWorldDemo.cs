using System.Numerics;
using Blitz.Net.Graphics;
using Blitz.Net.Input;
using Blitz.Net.Mathematics;
using Blitz.Net.Samples.Shared;
using Blitz.Net.Scene;
using Blitz.Net.Tilemaps;

namespace Blitz.Net.Samples.Demos;

/// <summary>
/// An endless procedurally generated world. Chunks are generated as the camera moves and unloaded behind
/// it; each chunk's static tiles are baked into a single texture so drawing stays cheap at any zoom.
/// Water and lava are animated tiles. Painting with the mouse edits chunks, which are then kept.
/// </summary>
public sealed class InfiniteWorldDemo : DemoGame
{
    private TileMap _map = null!;
    private Vector2 _velocity;

    public InfiniteWorldDemo() : base("Infinite World") { }

    /// <summary>Terrain from layered value noise: height decides water, sand, grass, stone and snow.</summary>
    private sealed class TerrainGenerator(ulong seed) : IChunkGenerator
    {
        private static float Hash(int x, int y, ulong seed)
        {
            ulong h = (ulong)(uint)x * 0x9E3779B97F4A7C15UL ^ (ulong)(uint)y * 0xC2B2AE3D27D4EB4FUL ^ seed;
            h ^= h >> 31; h *= 0xBF58476D1CE4E5B9UL; h ^= h >> 29;
            return (h & 0xFFFFFF) / 16777215f;
        }

        private static float Smooth(float t) => t * t * (3 - 2 * t);

        private float Noise(float x, float y)
        {
            int ix = (int)MathF.Floor(x), iy = (int)MathF.Floor(y);
            float fx = Smooth(x - ix), fy = Smooth(y - iy);
            float a = Hash(ix, iy, seed), b = Hash(ix + 1, iy, seed), c = Hash(ix, iy + 1, seed), d = Hash(ix + 1, iy + 1, seed);
            return MathB.Lerp(MathB.Lerp(a, b, fx), MathB.Lerp(c, d, fx), fy);
        }

        private float Fbm(float x, float y)
        {
            float sum = 0, amp = 0.5f, freq = 1;
            for (int o = 0; o < 5; o++) { sum += Noise(x * freq, y * freq) * amp; amp *= 0.5f; freq *= 2; }
            return sum;
        }

        public void Generate(int cx, int cy, int size, Span<ushort> tiles)
        {
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float wx = (cx * size + x) / 40f, wy = (cy * size + y) / 40f;
                float h = Fbm(wx, wy);
                float lavaMask = Noise(wx * 0.5f + 100, wy * 0.5f);
                ushort id = h switch
                {
                    < 0.36f => SampleArt.Tiles.Water,
                    < 0.40f => SampleArt.Tiles.Sand,
                    < 0.58f => Hash(cx * size + x, cy * size + y, seed ^ 77) > 0.93f ? SampleArt.Tiles.MeadowFlower : SampleArt.Tiles.Meadow,
                    < 0.66f => SampleArt.Tiles.Stone,
                    < 0.70f when lavaMask > 0.7f => SampleArt.Tiles.Lava,
                    < 0.70f => SampleArt.Tiles.DarkStone,
                    _ => SampleArt.Tiles.Snow,
                };
                tiles[y * size + x] = id;
            }
        }
    }

    protected override void Initialize()
    {
        Scene = new SceneTree();
        var tiles = SampleArt.CreateTileSet();
        _map = new TileMap(tiles, 32) { Generator = new TerrainGenerator(2026) };
        Scene.Root.AddChild(new TileMapNode(_map) { StreamAroundCamera = true, LoadRadius = 2, UnloadRadius = 3 });
        Camera.Zoom = 0.5f;
        Camera.Position = new Vector2(-900, 1400);
        Camera.PixelSnap = true;
    }

    protected override void Update(in GameTime time)
    {
        var move = Input.MoveVector();
        float speed = Input.IsDown(Keys.LeftShift) ? 900 : 300;
        _velocity = MathB.Damp(_velocity, move * speed, 6, time.Delta);
        Camera.Position += _velocity * time.Delta / Camera.Zoom;
        if (Input.WheelDelta != 0) Camera.Zoom = Math.Clamp(Camera.Zoom * (Input.WheelDelta > 0 ? 1.25f : 0.8f), 0.25f, 3f);
        if (Input.IsPressed(Keys.Q)) Camera.Zoom = Math.Max(0.25f, Camera.Zoom * 0.8f);
        if (Input.IsPressed(Keys.E)) Camera.Zoom = Math.Min(3f, Camera.Zoom * 1.25f);
        if (Input.IsDown(MouseButton.Left))
        {
            var cell = _map.WorldToCell(Camera.ScreenToWorld(Input.MousePosition));
            for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++) _map.SetTile(cell.X + dx, cell.Y + dy, SampleArt.Tiles.Brick);
        }
        HudLines.Clear();
        HudLines.Add($"Chunks loaded: {_map.ChunkCount}  camera: ({Camera.Position.X:0}, {Camera.Position.Y:0})  zoom {Camera.Zoom:0.00}x");
        HudLines.Add("WASD/arrows: fly  Shift: fast  wheel/Q/E: zoom  click: paint bricks");
    }

    protected override void Draw(in GameTime time)
    {
        base.Draw(time);
        DrawHud();
    }
}
