using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Blitz.Net.Gpu.Interop;

// ------------------------------------------------------------------------------------------------
// Blittable mirrors of the #[repr(C)] structs in native/blitz_gpu/src. Field order and sizes must match;
// GpuLayoutTests asserts the sizes.
// ------------------------------------------------------------------------------------------------

/// <summary>One SpriteBatch command (sprite.wgsl documents the fields). 48 bytes.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct GpuInstance
{
    public Vector4 A, B;
    public uint C0, C1, C2, C3;
}

/// <summary>A run of instances with the same texture, blend mode and material. 20 bytes.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct GpuBatch
{
    public uint First, Count, Texture, Blend, Material;
}

[StructLayout(LayoutKind.Sequential)]
internal struct GpuCreateOptions
{
    public uint Power, ForceFallback, Hdr, ToneMap;
    public float Exposure;
    public uint Backends;
}

[StructLayout(LayoutKind.Sequential)]
internal struct GpuAdapterInfo
{
    public uint Backend, DeviceType, Vendor, Device, Hdr;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct GpuPostEffect
{
    public uint Kind;
    public fixed float P[7];
}

[StructLayout(LayoutKind.Sequential)]
internal struct GpuLightParams
{
    public Vector4 Ambient;
    public int Downscale, Bins, Softness, Pad0;
    public float CameraRotation, Zoom, Pad1, Pad2;
}

[StructLayout(LayoutKind.Sequential)]
internal struct GpuLightDesc
{
    public Vector4 Screen, Color, Spot, World;
}

[StructLayout(LayoutKind.Sequential)]
internal struct GpuWindowConfig
{
    public uint Width, Height, Fullscreen, VSync, Resizable, Pad;
    public GpuCreateOptions Options;
}

[StructLayout(LayoutKind.Sequential)]
internal struct GpuInputEvent
{
    public uint Kind, Code;
    public float X, Y;
}

/// <summary>
/// Source-generated (<see cref="LibraryImportAttribute"/>) bindings over the flat C ABI of blitz_gpu: no
/// runtime marshalling, so they work under Native AOT and trimming. Every entry point catches Rust panics.
/// </summary>
internal static unsafe partial class GpuNative
{
    public const string Library = "blitz_gpu";

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial uint bg_version();

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial uint bg_last_error(byte* buf, uint cap);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int bg_create(GpuCreateOptions* options, nint* gpu);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void bg_destroy(nint gpu);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int bg_info(nint gpu, GpuAdapterInfo* info, byte* name, uint cap, uint* nameLength);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void bg_set_time(nint gpu, float seconds);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void bg_set_tonemap(nint gpu, uint mode, float exposure);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int bg_texture_upload(nint gpu, uint id, uint width, uint height, uint* pixels, uint x, uint y, uint w, uint h);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void bg_texture_release(nint gpu, uint id);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int bg_target_upload(nint gpu, uint id, uint width, uint height, uint* pixels, uint x, uint y, uint w, uint h);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int bg_render(nint gpu, uint target, int sx, int sy, int sw, int sh, GpuInstance* instances, uint instanceCount, GpuBatch* batches, uint batchCount);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int bg_target_read(nint gpu, uint id, uint* output, uint length);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int bg_target_read_async(nint gpu, uint id, uint* output, uint length);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int bg_post_apply(nint gpu, uint target, GpuPostEffect* effects, uint count);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int bg_lighting_apply(nint gpu, uint target, GpuLightParams* parameters, GpuLightDesc* lights, uint lightCount, Vector4* occluders, uint occluderCount);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int bg_material_validate(byte* name, uint nameLength, byte* parameters, uint parametersLength, byte* source, uint sourceLength);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int bg_material_create(nint gpu, byte* name, uint nameLength, byte* parameters, uint parametersLength, byte* source, uint sourceLength, uint paramSlots, uint* id);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int bg_material_set_params(nint gpu, uint id, float* values, uint count);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int bg_material_set_texture(nint gpu, uint id, uint slot, uint texture);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void bg_material_release(nint gpu, uint id);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int bg_presenter_create(nint gpu, uint kind, ulong a, ulong b, uint width, uint height, uint vsync, uint* id);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int bg_presenter_resize(nint gpu, uint id, uint width, uint height);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void bg_presenter_release(nint gpu, uint id);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int bg_present(nint gpu, uint presenter, uint target, uint integerScale);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int bg_window_run(GpuWindowConfig* config, byte* title, uint titleLength,
        delegate* unmanaged[Cdecl]<nint, nint, uint, float, uint, uint, int> frame,
        delegate* unmanaged[Cdecl]<nint, GpuInputEvent*, void> input, nint user);

    /// <summary>The calling thread's last native error message.</summary>
    public static string LastError()
    {
        Span<byte> buf = stackalloc byte[1024];
        fixed (byte* p = buf)
        {
            uint n = bg_last_error(p, (uint)buf.Length);
            if (n <= buf.Length) return System.Text.Encoding.UTF8.GetString(buf[..(int)n]);
            var big = new byte[n];
            fixed (byte* q = big) bg_last_error(q, n);
            return System.Text.Encoding.UTF8.GetString(big);
        }
    }
}
