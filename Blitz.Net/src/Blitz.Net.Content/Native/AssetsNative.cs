using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Blitz.Net.Content.Native;

/// <summary>Source-generated bindings over the flat C ABI of native/blitz_assets (Native AOT safe).</summary>
internal static unsafe partial class AssetsNative
{
    public const string Library = "blitz_assets";

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial uint ba_version();

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial uint ba_last_error(byte* buf, uint cap);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial byte* ba_buffer_data(nint buffer);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial ulong ba_buffer_len(nint buffer);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void ba_buffer_free(nint buffer);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int ba_image_decode(byte* data, ulong length, uint premultiply, uint* width, uint* height, nint* buffer);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int ba_image_resize(byte* rgba, uint width, uint height, uint newWidth, uint newHeight, uint filter, byte* output);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int ba_premultiply(byte* rgba, ulong length);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial ulong ba_bc_size(uint format, uint width, uint height);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int ba_bc_compress(uint format, uint quality, byte* rgba, uint width, uint height, byte* output, ulong capacity);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int ba_bc_decompress(uint format, byte* data, ulong length, uint width, uint height, byte* output);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int ba_audio_decode(byte* data, ulong length, byte* hint, uint hintLength, uint* channels, uint* rate, nint* buffer);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int ba_audio_resample(float* samples, ulong frames, uint channels, uint sourceRate, uint targetRate, nint* buffer);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int ba_wav_encode(float* samples, ulong frames, uint channels, uint rate, uint bits, nint* buffer);

    public static string LastError()
    {
        Span<byte> buf = stackalloc byte[1024];
        fixed (byte* p = buf)
        {
            uint n = ba_last_error(p, (uint)buf.Length);
            return System.Text.Encoding.UTF8.GetString(buf[..(int)Math.Min(n, (uint)buf.Length)]);
        }
    }

    /// <summary>Copies a native buffer into a managed array and frees it.</summary>
    public static byte[] Take(nint buffer)
    {
        try
        {
            ulong n = ba_buffer_len(buffer);
            var bytes = new byte[n];
            new ReadOnlySpan<byte>(ba_buffer_data(buffer), (int)n).CopyTo(bytes);
            return bytes;
        }
        finally { ba_buffer_free(buffer); }
    }

    public static float[] TakeFloats(nint buffer)
    {
        try
        {
            ulong n = ba_buffer_len(buffer) / 4;
            var floats = new float[n];
            new ReadOnlySpan<float>(ba_buffer_data(buffer), (int)n).CopyTo(floats);
            return floats;
        }
        finally { ba_buffer_free(buffer); }
    }
}
