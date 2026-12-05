using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;
using Blitz.Net.Tilemaps;

namespace Blitz.Net.AI.Content;

/// <summary>
/// Builds an auto-tile terrain set from one seamless material tile. Image models are good at materials ("mossy
/// cobblestone") and bad at the exact topology an auto-tiler needs (47 consistent edge and corner variants), so the
/// split is: the model paints the fill, this class cuts the shapes. Every variant samples the same seamless fill at
/// its own pixel position, so neighbouring tiles join without seams, and the edge wobble is periodic in the tile
/// size, so edges line up across tiles too.
/// <para>
/// Output order matches <see cref="AutoTiler.CreateSequential"/>: Blob47 tiles follow <see cref="AutoTiler.BlobCanonical"/>,
/// Edges16 tiles follow masks 0..15 (N=1, E=2, S=4, W=8).
/// </para>
/// </summary>
public static class TerrainComposer
{
    /// <summary>Visual settings of the terrain edge.</summary>
    public sealed record EdgeStyle
    {
        /// <summary>Transparent margin between the terrain and a missing neighbour (pixels; default size/16).</summary>
        public int? Inset { get; init; }
        /// <summary>Width of the shaded rim (pixels; default size/8).</summary>
        public int? Rim { get; init; }
        /// <summary>Amplitude of the organic edge wobble (pixels; default size/16; 0 = straight).</summary>
        public float? Wobble { get; init; }
        /// <summary>Rim tint for top edges (a grass lip, a snow cap); null lightens the fill.</summary>
        public Color? TopRim { get; init; }
        /// <summary>Outline colour; null derives a dark shade of the fill.</summary>
        public Color? Outline { get; init; }
        public int Seed { get; init; } = 1;
    }

    /// <summary>Number of tiles a mode produces (Blob47: 47, otherwise 16).</summary>
    public static int TileCount(AutoTileMode mode) => mode == AutoTileMode.Blob47 ? 47 : 16;

    /// <summary>
    /// Composes the variants of <paramref name="mode"/> from <paramref name="fill"/> (which should tile seamlessly)
    /// and lays them out <paramref name="columns"/> per row. Only <see cref="AutoTileMode.Blob47"/> and
    /// <see cref="AutoTileMode.Edges16"/> are supported.
    /// </summary>
    public static Texture2D Compose(Texture2D fill, AutoTileMode mode, int columns = 8, EdgeStyle? style = null)
    {
        if (mode == AutoTileMode.WangCorners16) throw new NotSupportedException("WangCorners16 terrain sets are not generated; use Blob47 or Edges16.");
        int size = fill.Width;
        if (fill.Height != size) throw new ArgumentException("The fill tile must be square.", nameof(fill));
        int count = TileCount(mode);
        int rows = (count + columns - 1) / columns;
        var sheet = new Texture2D(columns * size, rows * size) { Name = "terrain-" + mode };
        for (int i = 0; i < count; i++)
        {
            int missing = mode == AutoTileMode.Blob47 ? AutoTiler.BlobCanonical[i] : Edges16ToBlob(i);
            var tile = ComposeTile(fill, missing, style);
            sheet.Blit(tile, i % columns * size, i / columns * size);
        }
        return sheet;
    }

    /// <summary>A <see cref="TileSet"/> over a composed sheet: tile ids 1..N in variant order, ready for <see cref="AutoTiler.CreateSequential"/>(mode, 1).</summary>
    public static TileSet CreateTileSet(Texture2D sheet, int tileSize, AutoTileMode mode, int columns = 8)
    {
        var set = new TileSet(tileSize, tileSize);
        for (int i = 0; i < TileCount(mode); i++)
            set.Add(new TextureRegion(sheet, new RectI(i % columns * tileSize, i / columns * tileSize, tileSize, tileSize)), TileFlags.Solid);
        return set;
    }

    /// <summary>Converts an Edges16 mask (N=1, E=2, S=4, W=8) to the equivalent 8-bit blob mask (corners present when both edges are).</summary>
    public static int Edges16ToBlob(int m)
    {
        bool n = (m & 1) != 0, e = (m & 2) != 0, s = (m & 4) != 0, w = (m & 8) != 0;
        return (n ? 1 : 0) | (n && e ? 2 : 0) | (e ? 4 : 0) | (e && s ? 8 : 0) | (s ? 16 : 0) | (s && w ? 32 : 0) | (w ? 64 : 0) | (w && n ? 128 : 0);
    }

    // Neighbour bits in blob order: N, NE, E, SE, S, SW, W, NW.
    private static readonly (int Dx, int Dy)[] Offsets = [(0, -1), (1, -1), (1, 0), (1, 1), (0, 1), (-1, 1), (-1, 0), (-1, -1)];

    /// <summary>One variant: <paramref name="mask"/> is the blob mask of neighbours that ARE terrain.</summary>
    public static Texture2D ComposeTile(Texture2D fill, int mask, EdgeStyle? style = null)
    {
        var s = style ?? new EdgeStyle();
        int size = fill.Width;
        float inset = s.Inset ?? Math.Max(1, size / 16);
        float rim = s.Rim ?? Math.Max(1, size / 8);
        float wobble = s.Wobble ?? size / 16f;
        float round = inset + rim + 1;
        var tile = new Texture2D(size, size);
        float phase1 = s.Seed * 1.7f, phase2 = s.Seed * 2.9f;

        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            float px = x + 0.5f, py = y + 0.5f;
            // Distance to each missing neighbour cell; remember which side is closest (for the rim shading).
            float best = float.MaxValue; int side = -1;
            for (int b = 0; b < 8; b++)
            {
                if ((mask & (1 << b)) != 0) continue;
                var (dx, dy) = Offsets[b];
                float rx0 = dx * size, ry0 = dy * size;
                float ddx = MathF.Max(MathF.Max(rx0 - px, 0), px - (rx0 + size));
                float ddy = MathF.Max(MathF.Max(ry0 - py, 0), py - (ry0 + size));
                float d = MathF.Sqrt(ddx * ddx + ddy * ddy);
                // Wobble along the edge, periodic in the tile size so it continues into the next tile.
                float along = dx == 0 ? px : dy == 0 ? py : 0;
                if (wobble > 0 && (dx == 0 || dy == 0))
                    d -= wobble * (0.5f + 0.3f * MathF.Sin(along / size * MathF.Tau * 2 + phase1) + 0.2f * MathF.Sin(along / size * MathF.Tau * 3 + phase2));
                if (d < best) { best = d; side = b; }
            }
            // Round outer corners: where two adjacent edges are both missing.
            for (int c = 0; c < 4; c++)
            {
                int e1 = c * 2, e2 = (c * 2 + 2) % 8; // N&E, E&S, S&W, W&N
                if ((mask & (1 << e1)) != 0 || (mask & (1 << e2)) != 0) continue;
                float a = e1 switch { 0 => py, 2 => size - px, 4 => size - py, _ => px };
                float bb = e2 switch { 2 => size - px, 4 => size - py, 6 => px, _ => py };
                if (a < round && bb < round)
                {
                    float d = round - MathF.Sqrt((round - a) * (round - a) + (round - bb) * (round - bb));
                    if (d < best) { best = d; side = a < bb ? e1 : e2; }
                }
            }

            uint src = fill.GetPixel(x, y);
            if (best >= inset + rim || side < 0) { tile.Pixels[y * size + x] = src; continue; }
            if (best < inset) continue; // transparent margin
            var c0 = Pixels.Straight(src);
            Color col;
            if (best < inset + 1)
                col = s.Outline ?? new Color((byte)(c0.R * 0.3f), (byte)(c0.G * 0.3f), (byte)(c0.B * 0.35f + 10));
            else if (side is 0 or 1 or 7) // top edges catch the light
                col = s.TopRim ?? new Color((byte)Math.Min(255, c0.R * 1.25f + 18), (byte)Math.Min(255, c0.G * 1.25f + 18), (byte)Math.Min(255, c0.B * 1.2f + 12));
            else
                col = new Color((byte)(c0.R * 0.62f), (byte)(c0.G * 0.62f), (byte)(c0.B * 0.66f));
            tile.Pixels[y * size + x] = col.WithAlpha((byte)255).Packed;
        }
        return tile;
    }
}
