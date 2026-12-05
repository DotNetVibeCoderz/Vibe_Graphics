using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Blitz.Net.Importers.Aseprite;
using Blitz.Net.Mathematics;

namespace Blitz.Net.Importers.Tests.Helpers;

/// <summary>
/// Minimal writer for the documented Aseprite binary format, used to author test fixtures and the gallery's sample
/// sprite (Aseprite itself cannot run in CI). Writes: header, palette, layers (with user data), raw / zlib / linked
/// cels, tags (with user data), slices with 9-slice centre and pivot.
/// </summary>
public sealed class AsepriteWriter
{
    public sealed class Layer
    {
        public string Name = "Layer";
        public AsepriteLayerFlags Flags = AsepriteLayerFlags.Visible | AsepriteLayerFlags.Editable;
        public AsepriteLayerType Type = AsepriteLayerType.Normal;
        public int ChildLevel;
        public AsepriteBlendMode Blend = AsepriteBlendMode.Normal;
        public byte Opacity = 255;
        public string? UserText;
    }

    public sealed class Cel
    {
        public int Layer, X, Y, Width, Height, ZIndex;
        public byte Opacity = 255;
        /// <summary>Pixels in the document's colour depth (RGBA bytes, gray+alpha pairs, or palette indices).</summary>
        public byte[] Pixels = [];
        public bool Compress = true;
        public int? LinkFrame;
    }

    public sealed class Frame
    {
        public int DurationMs = 100;
        public List<Cel> Cels { get; } = [];
    }

    public sealed class Tag
    {
        public string Name = "tag";
        public int From, To, Repeat;
        public AsepriteLoopDirection Direction;
        public Color Color = Color.White;
        public string? UserText;
    }

    public sealed class Slice
    {
        public string Name = "slice";
        public RectI Bounds;
        public RectI? Center;
        public (int X, int Y)? Pivot;
        public Color? UserColor;
    }

    public int Width { get; set; }
    public int Height { get; set; }
    public AsepriteColorDepth Depth { get; set; } = AsepriteColorDepth.Rgba;
    public byte TransparentIndex { get; set; }
    public List<Color> Palette { get; } = [];
    public List<Layer> Layers { get; } = [];
    public List<Frame> Frames { get; } = [];
    public List<Tag> Tags { get; } = [];
    public List<Slice> Slices { get; } = [];

    /// <summary>Straight RGBA bytes for a premultiplied engine texture region.</summary>
    public static byte[] ToRgba(Blitz.Net.Graphics.Texture2D tex, RectI? rect = null)
    {
        var r = rect ?? tex.Bounds;
        var bytes = new byte[r.Width * r.Height * 4];
        for (int y = 0; y < r.Height; y++)
        for (int x = 0; x < r.Width; x++)
        {
            uint p = tex.Pixels[(r.Y + y) * tex.Width + r.X + x];
            int a = (int)(p >> 24);
            int i = (y * r.Width + x) * 4;
            if (a == 0) continue;
            bytes[i] = (byte)Math.Min(255, (int)(p & 0xFF) * 255 / a);
            bytes[i + 1] = (byte)Math.Min(255, (int)((p >> 8) & 0xFF) * 255 / a);
            bytes[i + 2] = (byte)Math.Min(255, (int)((p >> 16) & 0xFF) * 255 / a);
            bytes[i + 3] = (byte)a;
        }
        return bytes;
    }

    public byte[] Write()
    {
        var body = new MemoryStream();
        for (int f = 0; f < Frames.Count; f++)
        {
            var chunks = new List<(ushort Type, byte[] Data)>();
            if (f == 0)
            {
                if (Palette.Count > 0) chunks.Add((0x2019, PaletteChunk()));
                foreach (var l in Layers)
                {
                    chunks.Add((0x2004, LayerChunk(l)));
                    if (l.UserText != null) chunks.Add((0x2020, UserData(l.UserText, null)));
                }
                if (Tags.Count > 0)
                {
                    chunks.Add((0x2018, TagsChunk()));
                    foreach (var t in Tags) chunks.Add((0x2020, UserData(t.UserText, null)));
                }
                foreach (var s in Slices)
                {
                    chunks.Add((0x2022, SliceChunk(s)));
                    if (s.UserColor != null) chunks.Add((0x2020, UserData(null, s.UserColor)));
                }
            }
            foreach (var c in Frames[f].Cels) chunks.Add((0x2005, CelChunk(c)));

            var frame = new MemoryStream();
            foreach (var (type, data) in chunks)
            {
                W32(frame, (uint)(data.Length + 6));
                W16(frame, type);
                frame.Write(data);
            }
            W32(body, (uint)(frame.Length + 16));
            W16(body, 0xF1FA);
            W16(body, (ushort)Math.Min(chunks.Count, 0xFFFF));
            W16(body, (ushort)Frames[f].DurationMs);
            W16(body, 0);
            W32(body, (uint)chunks.Count);
            frame.Position = 0;
            frame.CopyTo(body);
        }

        var header = new byte[128];
        BinaryPrimitives.WriteUInt32LittleEndian(header, (uint)(128 + body.Length));
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), 0xA5E0);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6), (ushort)Frames.Count);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(8), (ushort)Width);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(10), (ushort)Height);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(12), (ushort)Depth);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(14), 1); // layer opacity is valid
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(18), 100);
        header[28] = TransparentIndex;
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(32), (ushort)Palette.Count);
        header[34] = 1; header[35] = 1;
        var result = new byte[128 + body.Length];
        header.CopyTo(result, 0);
        body.ToArray().CopyTo(result, 128);
        return result;
    }

    private byte[] PaletteChunk()
    {
        var m = new MemoryStream();
        W32(m, (uint)Palette.Count); W32(m, 0); W32(m, (uint)(Palette.Count - 1));
        m.Write(new byte[8]);
        foreach (var c in Palette) { W16(m, 0); m.WriteByte(c.R); m.WriteByte(c.G); m.WriteByte(c.B); m.WriteByte(c.A); }
        return m.ToArray();
    }

    private static byte[] LayerChunk(Layer l)
    {
        var m = new MemoryStream();
        W16(m, (ushort)l.Flags); W16(m, (ushort)l.Type); W16(m, (ushort)l.ChildLevel);
        W16(m, 0); W16(m, 0); W16(m, (ushort)l.Blend);
        m.WriteByte(l.Opacity); m.Write(new byte[3]);
        Str(m, l.Name);
        return m.ToArray();
    }

    private byte[] TagsChunk()
    {
        var m = new MemoryStream();
        W16(m, (ushort)Tags.Count); m.Write(new byte[8]);
        foreach (var t in Tags)
        {
            W16(m, (ushort)t.From); W16(m, (ushort)t.To); m.WriteByte((byte)t.Direction); W16(m, (ushort)t.Repeat);
            m.Write(new byte[6]);
            m.WriteByte(t.Color.R); m.WriteByte(t.Color.G); m.WriteByte(t.Color.B); m.WriteByte(0);
            Str(m, t.Name);
        }
        return m.ToArray();
    }

    private static byte[] SliceChunk(Slice s)
    {
        var m = new MemoryStream();
        uint flags = (s.Center != null ? 1u : 0) | (s.Pivot != null ? 2u : 0);
        W32(m, 1); W32(m, flags); W32(m, 0);
        Str(m, s.Name);
        W32(m, 0);
        W32(m, (uint)s.Bounds.X); W32(m, (uint)s.Bounds.Y); W32(m, (uint)s.Bounds.Width); W32(m, (uint)s.Bounds.Height);
        if (s.Center is { } c) { W32(m, (uint)c.X); W32(m, (uint)c.Y); W32(m, (uint)c.Width); W32(m, (uint)c.Height); }
        if (s.Pivot is { } p) { W32(m, (uint)p.X); W32(m, (uint)p.Y); }
        return m.ToArray();
    }

    private static byte[] UserData(string? text, Color? color)
    {
        var m = new MemoryStream();
        uint flags = (text != null ? 1u : 0) | (color != null ? 2u : 0);
        W32(m, flags);
        if (text != null) Str(m, text);
        if (color is { } c) { m.WriteByte(c.R); m.WriteByte(c.G); m.WriteByte(c.B); m.WriteByte(c.A); }
        return m.ToArray();
    }

    private static byte[] CelChunk(Cel c)
    {
        var m = new MemoryStream();
        W16(m, (ushort)c.Layer); W16(m, (ushort)(short)c.X); W16(m, (ushort)(short)c.Y);
        m.WriteByte(c.Opacity);
        ushort type = c.LinkFrame != null ? (ushort)1 : c.Compress ? (ushort)2 : (ushort)0;
        W16(m, type); W16(m, (ushort)(short)c.ZIndex); m.Write(new byte[5]);
        if (c.LinkFrame is int lf) { W16(m, (ushort)lf); return m.ToArray(); }
        W16(m, (ushort)c.Width); W16(m, (ushort)c.Height);
        if (c.Compress)
        {
            using var z = new ZLibStream(m, CompressionLevel.Optimal, leaveOpen: true);
            z.Write(c.Pixels);
        }
        else m.Write(c.Pixels);
        return m.ToArray();
    }

    private static void W16(Stream s, ushort v) { Span<byte> b = stackalloc byte[2]; BinaryPrimitives.WriteUInt16LittleEndian(b, v); s.Write(b); }
    private static void W32(Stream s, uint v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(b, v); s.Write(b); }
    private static void Str(Stream s, string v) { var b = Encoding.UTF8.GetBytes(v); W16(s, (ushort)b.Length); s.Write(b); }
}
