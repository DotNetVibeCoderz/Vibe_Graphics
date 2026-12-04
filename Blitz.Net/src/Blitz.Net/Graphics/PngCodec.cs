using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;

namespace Blitz.Net.Graphics;

/// <summary>
/// Dependency-free PNG reader and writer. Reads 1/2/4/8/16-bit grayscale, RGB, palette, gray+alpha and
/// RGBA images (non-interlaced); writes 8-bit RGBA. Enough for game assets without pulling in an imaging
/// library, and safe under Native AOT and WebAssembly.
/// </summary>
public static class PngCodec
{
    private static ReadOnlySpan<byte> Signature => [137, 80, 78, 71, 13, 10, 26, 10];

    public static Texture2D Decode(Stream stream)
    {
        Span<byte> sig = stackalloc byte[8];
        stream.ReadExactly(sig);
        if (!sig.SequenceEqual(Signature)) throw new InvalidDataException("Not a PNG file.");

        int width = 0, height = 0, bitDepth = 0, colorType = 0, interlace = 0;
        byte[]? palette = null; byte[]? trns = null;
        using var idat = new MemoryStream();
        Span<byte> header = stackalloc byte[8];

        while (true)
        {
            stream.ReadExactly(header);
            int length = BinaryPrimitives.ReadInt32BigEndian(header);
            uint type = BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
            byte[] data = new byte[length];
            stream.ReadExactly(data);
            stream.ReadExactly(header[..4]); // CRC (not verified)

            switch (type)
            {
                case 0x49484452: // IHDR
                    width = BinaryPrimitives.ReadInt32BigEndian(data);
                    height = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(4));
                    bitDepth = data[8]; colorType = data[9]; interlace = data[12];
                    break;
                case 0x504C5445: palette = data; break;   // PLTE
                case 0x74524E53: trns = data; break;      // tRNS
                case 0x49444154: idat.Write(data); break; // IDAT
                case 0x49454E44: goto done;               // IEND
            }
        }
    done:
        if (width <= 0 || height <= 0) throw new InvalidDataException("PNG has no IHDR.");
        if (interlace != 0) throw new NotSupportedException("Interlaced PNG is not supported.");

        int channels = colorType switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, 6 => 4, _ => throw new InvalidDataException($"Bad color type {colorType}.") };
        int bitsPerPixel = channels * bitDepth;
        int stride = (width * bitsPerPixel + 7) / 8;
        int bpp = Math.Max(1, bitsPerPixel / 8);

        byte[] raw = ArrayPool<byte>.Shared.Rent((stride + 1) * height);
        try
        {
            idat.Position = 0;
            using (var z = new ZLibStream(idat, CompressionMode.Decompress, leaveOpen: true))
                z.ReadExactly(raw, 0, (stride + 1) * height);

            var tex = new Texture2D(width, height);
            byte[] prev = new byte[stride], cur = new byte[stride];
            for (int y = 0; y < height; y++)
            {
                int filter = raw[y * (stride + 1)];
                raw.AsSpan(y * (stride + 1) + 1, stride).CopyTo(cur);
                Unfilter(filter, cur, prev, bpp);
                WriteRow(tex, y, cur, width, colorType, bitDepth, palette, trns);
                (prev, cur) = (cur, prev);
            }
            return tex;
        }
        finally { ArrayPool<byte>.Shared.Return(raw); }
    }

    private static void Unfilter(int filter, Span<byte> cur, ReadOnlySpan<byte> prev, int bpp)
    {
        switch (filter)
        {
            case 0: break;
            case 1: for (int i = bpp; i < cur.Length; i++) cur[i] += cur[i - bpp]; break;
            case 2: for (int i = 0; i < cur.Length; i++) cur[i] += prev[i]; break;
            case 3:
                for (int i = 0; i < cur.Length; i++)
                    cur[i] += (byte)(((i >= bpp ? cur[i - bpp] : 0) + prev[i]) >> 1);
                break;
            case 4:
                for (int i = 0; i < cur.Length; i++)
                {
                    int a = i >= bpp ? cur[i - bpp] : 0, b = prev[i], c = i >= bpp ? prev[i - bpp] : 0;
                    int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
                    cur[i] += (byte)(pa <= pb && pa <= pc ? a : pb <= pc ? b : c);
                }
                break;
            default: throw new InvalidDataException($"Bad PNG filter {filter}.");
        }
    }

    private static void WriteRow(Texture2D tex, int y, ReadOnlySpan<byte> row, int width, int colorType, int depth,
        byte[]? palette, byte[]? trns)
    {
        var dst = tex.GetRow(y);
        int maxSample = (1 << depth) - 1;
        for (int x = 0; x < width; x++)
        {
            int r, g, b, a = 255;
            switch (colorType)
            {
                case 0:
                {
                    int v = Sample(row, x, depth);
                    if (trns is { Length: >= 2 } && v == (trns[0] << 8 | trns[1])) a = 0;
                    r = g = b = depth == 16 ? v >> 8 : v * 255 / maxSample;
                    break;
                }
                case 2:
                    if (depth == 16) { r = row[x * 6]; g = row[x * 6 + 2]; b = row[x * 6 + 4]; }
                    else { r = row[x * 3]; g = row[x * 3 + 1]; b = row[x * 3 + 2]; }
                    if (trns is { Length: 6 } && depth == 8 && r == trns[1] && g == trns[3] && b == trns[5]) a = 0;
                    break;
                case 3:
                {
                    int i = Sample(row, x, depth);
                    r = palette![i * 3]; g = palette[i * 3 + 1]; b = palette[i * 3 + 2];
                    if (trns != null && i < trns.Length) a = trns[i];
                    break;
                }
                case 4:
                    if (depth == 16) { r = g = b = row[x * 4]; a = row[x * 4 + 2]; }
                    else { r = g = b = row[x * 2]; a = row[x * 2 + 1]; }
                    break;
                default:
                    if (depth == 16) { r = row[x * 8]; g = row[x * 8 + 2]; b = row[x * 8 + 4]; a = row[x * 8 + 6]; }
                    else { r = row[x * 4]; g = row[x * 4 + 1]; b = row[x * 4 + 2]; a = row[x * 4 + 3]; }
                    break;
            }
            dst[x] = new Mathematics.Color((byte)r, (byte)g, (byte)b, (byte)a).Premultiplied();
        }
    }

    private static int Sample(ReadOnlySpan<byte> row, int x, int depth) => depth switch
    {
        8 => row[x],
        16 => row[x * 2] << 8 | row[x * 2 + 1],
        _ => (row[x * depth / 8] >> (8 - depth - (x * depth % 8))) & ((1 << depth) - 1),
    };

    public static void Encode(Texture2D texture, Stream stream)
    {
        stream.Write(Signature);
        Span<byte> ihdr = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr, texture.Width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr[4..], texture.Height);
        ihdr[8] = 8; ihdr[9] = 6; ihdr[10] = 0; ihdr[11] = 0; ihdr[12] = 0;
        WriteChunk(stream, "IHDR"u8, ihdr);

        int stride = texture.Width * 4;
        byte[] rgba = new byte[texture.Pixels.Length * 4];
        texture.CopyToStraightRgba(rgba);
        using var compressed = new MemoryStream();
        using (var z = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
        {
            byte[] line = new byte[stride + 1];
            for (int y = 0; y < texture.Height; y++)
            {
                // "Sub" filter: cheap and compresses flat-shaded game art far better than "None".
                line[0] = 1;
                var src = rgba.AsSpan(y * stride, stride);
                for (int i = 0; i < stride; i++) line[i + 1] = (byte)(src[i] - (i >= 4 ? src[i - 4] : 0));
                z.Write(line);
            }
        }
        WriteChunk(stream, "IDAT"u8, compressed.GetBuffer().AsSpan(0, (int)compressed.Length));
        WriteChunk(stream, "IEND"u8, []);
    }

    private static void WriteChunk(Stream s, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> buf = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(buf, data.Length);
        s.Write(buf);
        s.Write(type);
        s.Write(data);
        uint crc = Crc32.Update(Crc32.Update(0xFFFFFFFFu, type), data) ^ 0xFFFFFFFFu;
        BinaryPrimitives.WriteUInt32BigEndian(buf, crc);
        s.Write(buf);
    }

    private static class Crc32
    {
        private static readonly uint[] Table = Build();
        private static uint[] Build()
        {
            var t = new uint[256];
            for (uint n = 0; n < 256; n++)
            {
                uint c = n;
                for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                t[n] = c;
            }
            return t;
        }
        public static uint Update(uint crc, ReadOnlySpan<byte> data)
        {
            foreach (byte b in data) crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
            return crc;
        }
    }
}
