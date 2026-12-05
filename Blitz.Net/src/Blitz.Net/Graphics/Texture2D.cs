using System.Runtime.CompilerServices;
using Blitz.Net.Mathematics;

namespace Blitz.Net.Graphics;

/// <summary>
/// A CPU-side image of packed RGBA pixels (see <see cref="Color"/> for the layout), stored with
/// <b>premultiplied alpha</b>. Textures, render targets and the framebuffer are all <see cref="Texture2D"/>:
/// the software rasterizer reads from and writes to the same type.
/// </summary>
public sealed class Texture2D
{
    public int Width { get; }
    public int Height { get; }

    /// <summary>Row-major pixels, premultiplied alpha, length <c>Width * Height</c>.</summary>
    public uint[] Pixels { get; }

    /// <summary>Optional name used by asset managers and debug output.</summary>
    public string? Name { get; set; }

    /// <summary>
    /// Incremented by <see cref="MarkDirty()"/>. Hosts that mirror a texture on the GPU or in a UI bitmap
    /// compare versions to know when to re-upload.
    /// </summary>
    public int Version { get; private set; }

    public Texture2D(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        Width = width; Height = height;
        Pixels = new uint[width * height];
    }

    public Texture2D(int width, int height, uint[] premultipliedPixels)
    {
        if (premultipliedPixels.Length != width * height) throw new ArgumentException("Pixel count does not match size.");
        Width = width; Height = height; Pixels = premultipliedPixels;
    }

    public RectI Bounds => new(0, 0, Width, Height);

    public Span<uint> GetRow(int y) => Pixels.AsSpan(y * Width, Width);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public uint GetPixel(int x, int y) => Pixels[y * Width + x];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void SetPixel(int x, int y, uint premultiplied) => Pixels[y * Width + x] = premultiplied;

    /// <summary>Writes a straight-alpha color, premultiplying it.</summary>
    public void SetPixel(int x, int y, Color color) => Pixels[y * Width + x] = color.Premultiplied();

    public void Clear(Color color) { Pixels.AsSpan().Fill(color.Premultiplied()); MarkDirty(); }

    public void MarkDirty() { Version++; _partialBase = Version; _dirty = default; }

    // Upload tracking for mirrors (GPU textures): a consumer whose copy is at version >= _partialBase only
    // needs _dirty re-uploaded; any full MarkDirty() resets this so older copies re-upload everything.
    private int _partialBase;
    private RectI _dirty;

    /// <summary>
    /// Marks only <paramref name="region"/> as changed, so mirrors such as GPU textures can upload just that part
    /// (see <see cref="TryGetDirtyRegion"/>). Equivalent to <see cref="MarkDirty()"/> for version checks.
    /// </summary>
    public void MarkDirty(RectI region)
    {
        region = RectI.Intersect(region, Bounds);
        if (region.IsEmpty) return;
        if (_dirty.IsEmpty) { _partialBase = Version; _dirty = region; }
        else
        {
            int x0 = Math.Min(_dirty.X, region.X), y0 = Math.Min(_dirty.Y, region.Y);
            int x1 = Math.Max(_dirty.X + _dirty.Width, region.X + region.Width), y1 = Math.Max(_dirty.Y + _dirty.Height, region.Y + region.Height);
            _dirty = new RectI(x0, y0, x1 - x0, y1 - y0);
        }
        Version++;
    }

    /// <summary>
    /// For a mirror last synchronised at <paramref name="mirroredVersion"/>: true with the region that changed
    /// since then when only partial changes happened, false when the whole texture must be re-uploaded.
    /// </summary>
    public bool TryGetDirtyRegion(int mirroredVersion, out RectI region)
    {
        region = _dirty;
        return mirroredVersion != Version && !_dirty.IsEmpty && mirroredVersion >= _partialBase && mirroredVersion < Version;
    }

    public Texture2D Clone() => new(Width, Height, (uint[])Pixels.Clone()) { Name = Name };

    /// <summary>Copies a region of this texture into a new texture.</summary>
    public Texture2D Crop(RectI region)
    {
        var r = RectI.Intersect(region, Bounds);
        var t = new Texture2D(r.Width, r.Height);
        for (int y = 0; y < r.Height; y++)
            Pixels.AsSpan((r.Y + y) * Width + r.X, r.Width).CopyTo(t.GetRow(y));
        return t;
    }

    /// <summary>Copies <paramref name="source"/> into this texture at (x, y) without blending.</summary>
    public void Blit(Texture2D source, int x, int y)
    {
        var dst = RectI.Intersect(new RectI(x, y, source.Width, source.Height), Bounds);
        for (int row = 0; row < dst.Height; row++)
        {
            var src = source.Pixels.AsSpan((dst.Y - y + row) * source.Width + (dst.X - x), dst.Width);
            src.CopyTo(Pixels.AsSpan((dst.Y + row) * Width + dst.X, dst.Width));
        }
        MarkDirty();
    }

    /// <summary>Converts the premultiplied pixels to straight-alpha RGBA bytes (for PNG export or UI hosts).</summary>
    public void CopyToStraightRgba(Span<byte> destination)
    {
        if (destination.Length < Pixels.Length * 4) throw new ArgumentException("Destination too small.");
        for (int i = 0; i < Pixels.Length; i++)
        {
            uint p = Pixels[i];
            uint a = p >> 24;
            int o = i * 4;
            if (a == 255 || a == 0)
            {
                destination[o] = (byte)p; destination[o + 1] = (byte)(p >> 8); destination[o + 2] = (byte)(p >> 16); destination[o + 3] = (byte)a;
            }
            else
            {
                destination[o] = (byte)Math.Min(255, ((p & 0xFF) * 255 + a / 2) / a);
                destination[o + 1] = (byte)Math.Min(255, (((p >> 8) & 0xFF) * 255 + a / 2) / a);
                destination[o + 2] = (byte)Math.Min(255, (((p >> 16) & 0xFF) * 255 + a / 2) / a);
                destination[o + 3] = (byte)a;
            }
        }
    }

    /// <summary>Creates a texture from straight-alpha RGBA bytes.</summary>
    public static Texture2D FromStraightRgba(int width, int height, ReadOnlySpan<byte> rgba)
    {
        var t = new Texture2D(width, height);
        for (int i = 0; i < t.Pixels.Length; i++)
        {
            int o = i * 4;
            t.Pixels[i] = new Color(rgba[o], rgba[o + 1], rgba[o + 2], rgba[o + 3]).Premultiplied();
        }
        return t;
    }

    public static Texture2D LoadPng(Stream stream) => PngCodec.Decode(stream);
    public static Texture2D LoadPng(string path) { using var fs = File.OpenRead(path); return PngCodec.Decode(fs); }
    public void SavePng(Stream stream) => PngCodec.Encode(this, stream);
    public void SavePng(string path) { using var fs = File.Create(path); PngCodec.Encode(this, fs); }
}
