using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Blitz.Net.Mathematics;

namespace Blitz.Net.Importers.Aseprite;

/// <summary>Pixel format of an Aseprite document.</summary>
public enum AsepriteColorDepth : byte { Indexed = 8, Grayscale = 16, Rgba = 32 }

/// <summary>Tag playback direction.</summary>
public enum AsepriteLoopDirection : byte { Forward = 0, Reverse = 1, PingPong = 2, PingPongReverse = 3 }

/// <summary>Layer blend modes as stored in the file. Only <see cref="Normal"/> is composited exactly; see <see cref="AsepriteImporter.CompositeFrame"/>.</summary>
public enum AsepriteBlendMode : ushort
{
    Normal = 0, Multiply = 1, Screen = 2, Overlay = 3, Darken = 4, Lighten = 5, ColorDodge = 6, ColorBurn = 7,
    HardLight = 8, SoftLight = 9, Difference = 10, Exclusion = 11, Hue = 12, Saturation = 13, Color = 14, Luminosity = 15,
    Addition = 16, Subtract = 17, Divide = 18,
}

[Flags]
public enum AsepriteLayerFlags : ushort
{
    None = 0, Visible = 1, Editable = 2, LockMovement = 4, Background = 8, PreferLinkedCels = 16, Collapsed = 32, Reference = 64,
}

public enum AsepriteLayerType : ushort { Normal = 0, Group = 1, Tilemap = 2 }

/// <summary>Text and colour attached to a layer, cel, slice, tag or the sprite.</summary>
public sealed class AsepriteUserData
{
    public string? Text { get; set; }
    public Color? Color { get; set; }
}

public sealed class AsepriteLayer
{
    public int Index { get; set; }
    public string Name { get; set; } = "";
    public AsepriteLayerFlags Flags { get; set; }
    public AsepriteLayerType Type { get; set; }
    public int ChildLevel { get; set; }
    public AsepriteBlendMode BlendMode { get; set; }
    /// <summary>0..255 (255 when the file does not store layer opacity).</summary>
    public byte Opacity { get; set; } = 255;
    public AsepriteLayer? Parent { get; set; }
    public AsepriteUserData? UserData { get; set; }

    public bool IsVisible => (Flags & AsepriteLayerFlags.Visible) != 0;
    public bool IsBackground => (Flags & AsepriteLayerFlags.Background) != 0;
    public bool IsReference => (Flags & AsepriteLayerFlags.Reference) != 0;
    /// <summary>Visible and every parent group visible.</summary>
    public bool IsVisibleInTree => IsVisible && (Parent?.IsVisibleInTree ?? true);

    public override string ToString() => $"Layer '{Name}' ({Type})";
}

/// <summary>One cel: a layer's image in one frame.</summary>
public sealed class AsepriteCel
{
    public int LayerIndex { get; set; }
    public int X { get; set; }
    public int Y { get; set; }
    public byte Opacity { get; set; } = 255;
    public int ZIndex { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    /// <summary>Straight (non-premultiplied) RGBA, 4 bytes per pixel, after palette/grayscale expansion.</summary>
    public byte[] Pixels { get; set; } = [];
    /// <summary>For linked cels, the frame whose cel this one shares.</summary>
    public int? LinkedFrame { get; set; }
    public AsepriteUserData? UserData { get; set; }
}

public sealed class AsepriteFrame
{
    public int Index { get; set; }
    /// <summary>Duration in milliseconds.</summary>
    public int DurationMs { get; set; } = 100;
    public List<AsepriteCel> Cels { get; } = [];
}

public sealed class AsepriteTag
{
    public string Name { get; set; } = "";
    public int From { get; set; }
    public int To { get; set; }
    public AsepriteLoopDirection Direction { get; set; }
    /// <summary>Times to play (0 = loop forever).</summary>
    public int Repeat { get; set; }
    public Color Color { get; set; } = Color.White;
    public AsepriteUserData? UserData { get; set; }
    public override string ToString() => $"Tag '{Name}' {From}..{To} {Direction}";
}

public sealed class AsepriteSliceKey
{
    public int Frame { get; set; }
    public RectI Bounds { get; set; }
    /// <summary>9-slice centre rectangle, relative to <see cref="Bounds"/>.</summary>
    public RectI? Center { get; set; }
    /// <summary>Pivot relative to <see cref="Bounds"/>.</summary>
    public (int X, int Y)? Pivot { get; set; }
}

public sealed class AsepriteSlice
{
    public string Name { get; set; } = "";
    public List<AsepriteSliceKey> Keys { get; } = [];
    public AsepriteUserData? UserData { get; set; }
    public bool IsNineSlice => Keys.Any(k => k.Center != null);

    /// <summary>The key active at a frame (the last key whose frame ≤ <paramref name="frame"/>).</summary>
    public AsepriteSliceKey? KeyAt(int frame)
    {
        AsepriteSliceKey? best = null;
        foreach (var k in Keys) if (k.Frame <= frame && (best == null || k.Frame >= best.Frame)) best = k;
        return best ?? (Keys.Count > 0 ? Keys[0] : null);
    }
}

/// <summary>
/// A parsed <c>.aseprite</c>/<c>.ase</c> document. Implements the public file specification
/// (github.com/aseprite/aseprite/blob/main/docs/ase-file-specs.md): header, frames, layers, raw/compressed/linked
/// cels, RGBA/grayscale/indexed colour with palettes, tags, slices (9-slice and pivot) and user data.
/// Tilemap layers and external files are skipped.
/// </summary>
public sealed class AsepriteFile
{
    public int Width { get; set; }
    public int Height { get; set; }
    public AsepriteColorDepth ColorDepth { get; set; }
    public int TransparentIndex { get; set; }
    public List<AsepriteLayer> Layers { get; } = [];
    public List<AsepriteFrame> Frames { get; } = [];
    public List<AsepriteTag> Tags { get; } = [];
    public List<AsepriteSlice> Slices { get; } = [];
    /// <summary>Palette as straight RGBA colours.</summary>
    public Color[] Palette { get; set; } = [];
    public AsepriteUserData? SpriteUserData { get; set; }

    public static AsepriteFile Load(string path) => Read(File.ReadAllBytes(path));

    public static AsepriteFile Read(Stream stream)
    {
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return Read(ms.ToArray());
    }

    /// <summary>Parses file bytes.</summary>
    public static AsepriteFile Read(ReadOnlySpan<byte> data)
    {
        if (data.Length < 128) throw new InvalidDataException("File too small to be an Aseprite document.");
        var r = new Reader(data);
        r.U32(); // file size
        if (r.U16() != 0xA5E0) throw new InvalidDataException("Not an Aseprite file (bad magic number).");
        int frames = r.U16();
        var file = new AsepriteFile { Width = r.U16(), Height = r.U16() };
        int depth = r.U16();
        if (depth is not (8 or 16 or 32)) throw new InvalidDataException($"Unsupported colour depth {depth}.");
        file.ColorDepth = (AsepriteColorDepth)depth;
        uint headerFlags = r.U32();
        r.U16(); // deprecated speed
        r.U32(); r.U32();
        file.TransparentIndex = r.U8();
        r.Skip(3);
        int colors = r.U16();
        r.Pos = 128;
        file.Palette = new Color[Math.Max(colors, 256)];
        bool layerOpacityValid = (headerFlags & 1) != 0;
        bool hasUuid = (headerFlags & 4) != 0;

        // User data chunks attach to the previous chunk; tags take user data one by one after the tags chunk.
        object? userDataTarget = null;
        int tagUserDataIndex = -1;

        for (int f = 0; f < frames; f++)
        {
            int frameStart = r.Pos;
            uint frameBytes = r.U32();
            if (r.U16() != 0xF1FA) throw new InvalidDataException($"Bad frame magic in frame {f}.");
            int oldChunks = r.U16();
            var frame = new AsepriteFrame { Index = f, DurationMs = r.U16() };
            r.Skip(2);
            uint newChunks = r.U32();
            long chunks = newChunks == 0 ? oldChunks : newChunks;
            file.Frames.Add(frame);

            for (long c = 0; c < chunks; c++)
            {
                int chunkStart = r.Pos;
                int size = (int)r.U32();
                int type = r.U16();
                int end = chunkStart + size;
                if (size < 6 || end > data.Length) throw new InvalidDataException("Corrupt chunk size.");
                switch (type)
                {
                    case 0x2004: // layer
                    {
                        var layer = new AsepriteLayer { Index = file.Layers.Count };
                        layer.Flags = (AsepriteLayerFlags)r.U16();
                        layer.Type = (AsepriteLayerType)r.U16();
                        layer.ChildLevel = r.U16();
                        r.U16(); r.U16();
                        layer.BlendMode = (AsepriteBlendMode)r.U16();
                        byte opacity = r.U8();
                        layer.Opacity = layerOpacityValid ? opacity : (byte)255;
                        r.Skip(3);
                        layer.Name = r.Str();
                        // Parent = the closest previous layer one level up.
                        for (int i = file.Layers.Count - 1; i >= 0; i--)
                            if (file.Layers[i].ChildLevel == layer.ChildLevel - 1) { layer.Parent = file.Layers[i]; break; }
                        file.Layers.Add(layer);
                        userDataTarget = layer;
                        break;
                    }
                    case 0x2005: // cel
                    {
                        var cel = new AsepriteCel { LayerIndex = r.U16(), X = r.S16(), Y = r.S16(), Opacity = r.U8() };
                        int celType = r.U16();
                        cel.ZIndex = r.S16();
                        r.Skip(5);
                        switch (celType)
                        {
                            case 0: // raw
                            {
                                cel.Width = r.U16(); cel.Height = r.U16();
                                int bpp = depth / 8;
                                cel.Pixels = file.ToRgba(data.Slice(r.Pos, Math.Min(cel.Width * cel.Height * bpp, end - r.Pos)), cel.Width * cel.Height, file.Layers.ElementAtOrDefault(cel.LayerIndex)?.IsBackground ?? false);
                                break;
                            }
                            case 1: // linked
                                cel.LinkedFrame = r.U16();
                                break;
                            case 2: // zlib compressed
                            {
                                cel.Width = r.U16(); cel.Height = r.U16();
                                int bpp = depth / 8;
                                var raw = Inflate(data[r.Pos..end], cel.Width * cel.Height * bpp);
                                cel.Pixels = file.ToRgba(raw, cel.Width * cel.Height, file.Layers.ElementAtOrDefault(cel.LayerIndex)?.IsBackground ?? false);
                                break;
                            }
                            default: // 3 = compressed tilemap: not supported, cel stays empty
                                break;
                        }
                        frame.Cels.Add(cel);
                        userDataTarget = cel;
                        break;
                    }
                    case 0x2018: // tags
                    {
                        int n = r.U16();
                        r.Skip(8);
                        for (int i = 0; i < n; i++)
                        {
                            var tag = new AsepriteTag { From = r.U16(), To = r.U16(), Direction = (AsepriteLoopDirection)Math.Min((int)r.U8(), 3), Repeat = r.U16() };
                            r.Skip(6);
                            byte cr = r.U8(), cg = r.U8(), cb = r.U8();
                            r.Skip(1);
                            tag.Color = new Color(cr, cg, cb);
                            tag.Name = r.Str();
                            file.Tags.Add(tag);
                        }
                        userDataTarget = null;
                        tagUserDataIndex = file.Tags.Count - n;
                        break;
                    }
                    case 0x2019: // palette
                    {
                        int newSize = (int)r.U32(), first = (int)r.U32(), last = (int)r.U32();
                        r.Skip(8);
                        if (file.Palette.Length < newSize) { var p = file.Palette; Array.Resize(ref p, newSize); file.Palette = p; }
                        for (int i = first; i <= last; i++)
                        {
                            int flags = r.U16();
                            var col = new Color(r.U8(), r.U8(), r.U8(), r.U8());
                            if (i < file.Palette.Length) file.Palette[i] = col;
                            if ((flags & 1) != 0) r.Str();
                        }
                        if (f == 0) userDataTarget = file; // sprite user data follows the first palette
                        break;
                    }
                    case 0x0004: // old palette (used by old files; ignored when a new palette chunk exists in the frame)
                    case 0x0011:
                    {
                        int packets = r.U16(), index = 0;
                        for (int p = 0; p < packets; p++)
                        {
                            index += r.U8();
                            int count = r.U8();
                            if (count == 0) count = 256;
                            for (int i = 0; i < count; i++, index++)
                            {
                                byte cr = r.U8(), cg = r.U8(), cb = r.U8();
                                if (type == 0x0011) { cr = (byte)(cr * 255 / 63); cg = (byte)(cg * 255 / 63); cb = (byte)(cb * 255 / 63); }
                                if (index < file.Palette.Length && file.Palette[index].Packed == 0) file.Palette[index] = new Color(cr, cg, cb);
                            }
                        }
                        break;
                    }
                    case 0x2020: // user data
                    {
                        var ud = new AsepriteUserData();
                        uint flags = r.U32();
                        if ((flags & 1) != 0) ud.Text = r.Str();
                        if ((flags & 2) != 0) ud.Color = new Color(r.U8(), r.U8(), r.U8(), r.U8());
                        // Properties maps (flag 4) are skipped: the chunk end bounds them.
                        if (tagUserDataIndex >= 0 && tagUserDataIndex < file.Tags.Count && userDataTarget == null)
                            file.Tags[tagUserDataIndex++].UserData = ud;
                        else
                        {
                            switch (userDataTarget)
                            {
                                case AsepriteLayer l: l.UserData = ud; break;
                                case AsepriteCel ce: ce.UserData = ud; break;
                                case AsepriteSlice s: s.UserData = ud; break;
                                case AsepriteFile: file.SpriteUserData = ud; break;
                            }
                            userDataTarget = null;
                        }
                        break;
                    }
                    case 0x2022: // slice
                    {
                        int keys = (int)r.U32();
                        uint flags = r.U32();
                        r.U32();
                        var slice = new AsepriteSlice { Name = r.Str() };
                        for (int k = 0; k < keys; k++)
                        {
                            var key = new AsepriteSliceKey { Frame = (int)r.U32() };
                            key.Bounds = new RectI(r.S32(), r.S32(), (int)r.U32(), (int)r.U32());
                            if ((flags & 1) != 0) key.Center = new RectI(r.S32(), r.S32(), (int)r.U32(), (int)r.U32());
                            if ((flags & 2) != 0) key.Pivot = (r.S32(), r.S32());
                            slice.Keys.Add(key);
                        }
                        file.Slices.Add(slice);
                        userDataTarget = slice;
                        tagUserDataIndex = -1;
                        break;
                    }
                    default:
                        // 0x2006 cel extra, 0x2007 colour profile, 0x2008 external files, 0x2016 mask,
                        // 0x2017 path, 0x2023 tileset: not needed for sprites.
                        break;
                }
                if (type != 0x2020 && type != 0x2018 && tagUserDataIndex >= 0 && type != 0x2022) tagUserDataIndex = -1;
                r.Pos = end;
            }
            r.Pos = frameStart + (int)frameBytes;
        }
        _ = hasUuid; // layer UUIDs follow the name; skipped implicitly by jumping to the chunk end
        return file;
    }

    private static byte[] Inflate(ReadOnlySpan<byte> compressed, int expected)
    {
        var output = new byte[expected];
        using var z = new ZLibStream(new MemoryStream(compressed.ToArray()), CompressionMode.Decompress);
        int total = 0;
        while (total < expected)
        {
            int n = z.Read(output, total, expected - total);
            if (n <= 0) break;
            total += n;
        }
        return output;
    }

    // Expands file pixels into straight RGBA bytes.
    private byte[] ToRgba(ReadOnlySpan<byte> src, int count, bool background)
    {
        var dst = new byte[count * 4];
        switch (ColorDepth)
        {
            case AsepriteColorDepth.Rgba:
                src[..Math.Min(src.Length, dst.Length)].CopyTo(dst);
                break;
            case AsepriteColorDepth.Grayscale:
                for (int i = 0; i < count && i * 2 + 1 < src.Length; i++)
                {
                    byte v = src[i * 2], a = src[i * 2 + 1];
                    dst[i * 4] = v; dst[i * 4 + 1] = v; dst[i * 4 + 2] = v; dst[i * 4 + 3] = a;
                }
                break;
            case AsepriteColorDepth.Indexed:
                for (int i = 0; i < count && i < src.Length; i++)
                {
                    int idx = src[i];
                    if (idx == TransparentIndex && !background) continue;
                    var c = idx < Palette.Length ? Palette[idx] : default;
                    dst[i * 4] = c.R; dst[i * 4 + 1] = c.G; dst[i * 4 + 2] = c.B; dst[i * 4 + 3] = c.A;
                }
                break;
        }
        return dst;
    }

    private ref struct Reader(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        public int Pos;
        public void Skip(int n) => Pos += n;
        public byte U8() => _data[Pos++];
        public ushort U16() { var v = BinaryPrimitives.ReadUInt16LittleEndian(_data[Pos..]); Pos += 2; return v; }
        public short S16() { var v = BinaryPrimitives.ReadInt16LittleEndian(_data[Pos..]); Pos += 2; return v; }
        public uint U32() { var v = BinaryPrimitives.ReadUInt32LittleEndian(_data[Pos..]); Pos += 4; return v; }
        public int S32() { var v = BinaryPrimitives.ReadInt32LittleEndian(_data[Pos..]); Pos += 4; return v; }
        public string Str() { int n = U16(); var s = Encoding.UTF8.GetString(_data.Slice(Pos, n)); Pos += n; return s; }
    }
}
