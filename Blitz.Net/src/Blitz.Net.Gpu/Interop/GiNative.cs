using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Blitz.Net.Gpu.Interop;

// Radiance-cascades GI (native/blitz_gpu/src/gi.rs). GpuGiParams mirrors gi::GiParams (64 bytes).
[StructLayout(LayoutKind.Sequential)]
internal struct GpuGiParams
{
    public Vector4 Ambient;
    public uint Cascades, BaseRays, Downscale, Emissive, Mask;
    public float Interval, Bounce, SourceRadius, OccluderWidth, EmissiveScale, Pad0, Pad1;
}

[StructLayout(LayoutKind.Sequential)]
internal struct GpuGiLight
{
    public Vector4 Pos, Color;
}

internal static unsafe partial class GpuNative
{
    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int bg_gi_apply(nint gpu, uint target, GpuGiParams* parameters, GpuGiLight* lights, uint lightCount, Vector4* occluders, uint occluderCount);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int bg_gi_read_fluence(nint gpu, uint target, float* output, uint length, uint* width, uint* height);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int bg_bc_supported(nint gpu);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int bg_texture_upload_bc(nint gpu, uint id, uint width, uint height, uint format, byte* data, ulong length);
}
