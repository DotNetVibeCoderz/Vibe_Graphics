using System.Buffers.Binary;
using Blitz.Net.Gpu.Interop;
using Blitz.Net.Graphics;

namespace Blitz.Net.Gpu;

/// <summary>GPU block-compression formats produced by the Blitz.Net content pipeline.</summary>
public enum BlockCompression
{
    /// <summary>RGB + 1-bit alpha, 4 bits per texel (8:1 vs RGBA8).</summary>
    Bc1 = 1,
    /// <summary>RGB + smooth alpha, 8 bits per texel.</summary>
    Bc3 = 3,
    /// <summary>High-quality RGBA, 8 bits per texel.</summary>
    Bc7 = 7,
}

/// <summary>
/// A block-compressed texture (one mip level) in a <c>.dds</c> file. Upload it with
/// <see cref="GpuRenderBackend.UploadCompressed"/>; the CPU rasterizer keeps drawing the <see cref="Texture2D"/>
/// you associate it with.
/// </summary>
public sealed class CompressedTexture
{
    public CompressedTexture(int width, int height, BlockCompression format, byte[] data)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (data.Length < SizeOf(format, width, height)) throw new ArgumentException("Compressed data is shorter than the image needs.", nameof(data));
        Width = width; Height = height; Format = format; Data = data;
    }

    public int Width { get; }
    public int Height { get; }
    public BlockCompression Format { get; }
    public byte[] Data { get; }

    /// <summary>Bytes needed for one level.</summary>
    public static int SizeOf(BlockCompression format, int width, int height) =>
        ((width + 3) / 4) * ((height + 3) / 4) * (format == BlockCompression.Bc1 ? 8 : 16);

    private const uint DdsMagic = 0x20534444; // "DDS "

    /// <summary>Reads a DDS file with DXT1, DXT5 or DX10 (BC1/BC3/BC7 UNORM) data; the first mip level only.</summary>
    public static CompressedTexture LoadDds(Stream stream)
    {
        var header = new byte[128];
        stream.ReadExactly(header);
        if (BinaryPrimitives.ReadUInt32LittleEndian(header) != DdsMagic) throw new InvalidDataException("Not a DDS file.");
        int height = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(12));
        int width = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(16));
        uint fourCC = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(84));
        BlockCompression format;
        if (fourCC == FourCC("DXT1")) format = BlockCompression.Bc1;
        else if (fourCC == FourCC("DXT5")) format = BlockCompression.Bc3;
        else if (fourCC == FourCC("DX10"))
        {
            var ext = new byte[20];
            stream.ReadExactly(ext);
            uint dxgi = BinaryPrimitives.ReadUInt32LittleEndian(ext);
            format = dxgi switch
            {
                71 or 72 => BlockCompression.Bc1,
                77 or 78 => BlockCompression.Bc3,
                98 or 99 => BlockCompression.Bc7,
                _ => throw new InvalidDataException($"Unsupported DXGI format {dxgi} (BC1, BC3 and BC7 are supported)."),
            };
        }
        else throw new InvalidDataException("Unsupported DDS pixel format (BC1, BC3 and BC7 are supported).");
        var data = new byte[SizeOf(format, width, height)];
        stream.ReadExactly(data);
        return new CompressedTexture(width, height, format, data);
    }

    public static CompressedTexture LoadDds(string path) { using var fs = File.OpenRead(path); return LoadDds(fs); }

    /// <summary>Writes a DDS file (DXT1/DXT5 FourCC for BC1/BC3, a DX10 header for BC7).</summary>
    public void SaveDds(Stream stream) => WriteDds(stream, Width, Height, Format, Data);

    /// <summary>Writes a DDS file for raw BC data (shared with the content pipeline's format).</summary>
    public static void WriteDds(Stream stream, int width, int height, BlockCompression format, ReadOnlySpan<byte> data)
    {
        bool dx10 = format == BlockCompression.Bc7;
        var h = new byte[dx10 ? 148 : 128];
        var s = h.AsSpan();
        BinaryPrimitives.WriteUInt32LittleEndian(s, DdsMagic);
        BinaryPrimitives.WriteUInt32LittleEndian(s[4..], 124);
        BinaryPrimitives.WriteUInt32LittleEndian(s[8..], 0x1 | 0x2 | 0x4 | 0x1000 | 0x80000); // caps, height, width, pixelformat, linear size
        BinaryPrimitives.WriteInt32LittleEndian(s[12..], height);
        BinaryPrimitives.WriteInt32LittleEndian(s[16..], width);
        BinaryPrimitives.WriteInt32LittleEndian(s[20..], SizeOf(format, width, height));
        BinaryPrimitives.WriteUInt32LittleEndian(s[28..], 1); // mip count
        BinaryPrimitives.WriteUInt32LittleEndian(s[76..], 32); // pixel format size
        BinaryPrimitives.WriteUInt32LittleEndian(s[80..], 0x4); // DDPF_FOURCC
        BinaryPrimitives.WriteUInt32LittleEndian(s[84..], format switch { BlockCompression.Bc1 => FourCC("DXT1"), BlockCompression.Bc3 => FourCC("DXT5"), _ => FourCC("DX10") });
        BinaryPrimitives.WriteUInt32LittleEndian(s[108..], 0x1000); // DDSCAPS_TEXTURE
        if (dx10)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(s[128..], 98); // DXGI_FORMAT_BC7_UNORM
            BinaryPrimitives.WriteUInt32LittleEndian(s[132..], 3);  // D3D10_RESOURCE_DIMENSION_TEXTURE2D
            BinaryPrimitives.WriteUInt32LittleEndian(s[140..], 1);  // array size
        }
        stream.Write(h);
        stream.Write(data[..SizeOf(format, width, height)]);
    }

    private static uint FourCC(string s) => (uint)(s[0] | s[1] << 8 | s[2] << 16 | s[3] << 24);
}

public sealed unsafe partial class GpuRenderBackend
{
    /// <summary>True when the adapter samples BC1/BC3/BC7 directly (TEXTURE_COMPRESSION_BC).</summary>
    public bool SupportsBlockCompression => _gpu != 0 && GpuNative.bg_bc_supported(_gpu) == 1;

    /// <summary>
    /// Makes the GPU draw <paramref name="texture"/> from block-compressed data instead of uploading its pixels.
    /// Without BC support the blocks are decoded on the CPU and uploaded as RGBA8 (returns false). The CPU path
    /// keeps using <paramref name="texture"/>'s pixels; if they change (a new <see cref="Texture2D.Version"/>), the
    /// plain pixels are uploaded again. Throws when the sizes differ.
    /// </summary>
    public bool UploadCompressed(Texture2D texture, CompressedTexture data)
    {
        ArgumentNullException.ThrowIfNull(texture);
        ArgumentNullException.ThrowIfNull(data);
        if (texture.Width != data.Width || texture.Height != data.Height)
            throw new ArgumentException($"Size mismatch: texture {texture.Width}x{texture.Height}, compressed {data.Width}x{data.Height}.");
        ObjectDisposedException.ThrowIf(_gpu == 0, this);
        var s = State(texture);
        int rc;
        fixed (byte* p = data.Data)
            rc = GpuNative.bg_texture_upload_bc(_gpu, s.Id, (uint)data.Width, (uint)data.Height, (uint)data.Format, p, (ulong)data.Data.Length);
        if (rc < 0) { Fail("compressed texture upload"); throw new InvalidOperationException(LastError); }
        s.UploadedVersion = texture.Version;
        return rc == 1;
    }
}
