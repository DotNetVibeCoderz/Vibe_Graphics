using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Blitz.Net.Particles;

namespace Blitz.Net.Native.Interop;

// ------------------------------------------------------------------------------------------------
// Blittable mirrors of the #[repr(C)] structs in native/blitz_native/src/physics.rs.
// Field order and sizes must match exactly; NativeLayoutTests asserts the sizes.
// ------------------------------------------------------------------------------------------------

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct BnShape
{
    public uint ShapeType;
    public uint VertexCount;
    public float Radius;
    public float HalfWidth;
    public float HalfHeight;
    public fixed float Vertices[16];
}

[StructLayout(LayoutKind.Sequential)]
internal struct BnBodyDesc
{
    public uint BodyType;
    public uint Flags;
    public float X, Y, Rotation, Vx, Vy, AngularVelocity;
    public float Density, Friction, Restitution, GravityScale, LinearDamping, AngularDamping;
    public uint Category, Mask;
    public BnShape Shape;
}

[StructLayout(LayoutKind.Sequential)]
internal struct BnFilter
{
    public ulong Exclude;
    public uint Mask;
    public uint Flags;
}

[StructLayout(LayoutKind.Sequential)]
internal struct BnHit
{
    public ulong Body;
    public float X, Y, Nx, Ny, Fraction, Pad;
}

[StructLayout(LayoutKind.Sequential)]
internal struct BnContact
{
    public ulong Body;
    public float Nx, Ny, Depth, X, Y, Pad;
}

[StructLayout(LayoutKind.Sequential)]
internal struct BnEvent
{
    public ulong A, B;
    public uint Kind;   // 1 begin, 0 end
    public uint Sensor;
}

internal static class BnConst
{
    public const uint FlagFixedRotation = 1, FlagSensor = 2, FlagBullet = 4, FlagNoSleep = 8;
    public const uint FilterIncludeSensors = 1, FilterOnlySensors = 2;
    public const uint ParamGravityScale = 0, ParamLinearDamping = 1, ParamAngularDamping = 2, ParamFriction = 3,
        ParamRestitution = 4, ParamDensity = 5, ParamFixedRotation = 6, ParamSensor = 7, ParamBodyType = 8, ParamBullet = 9;
    public const int TransformStride = 6;
    public const int AStarErrorBase = -1_000_000_000;
}

/// <summary>Owns a native rapier world; destroys it when released (even if the managed wrapper is never disposed).</summary>
internal sealed class PhysicsWorldSafeHandle : SafeHandle
{
    public PhysicsWorldSafeHandle() : base(IntPtr.Zero, ownsHandle: true) { }
    public override bool IsInvalid => handle == IntPtr.Zero;
    protected override bool ReleaseHandle()
    {
        NativeMethods.blitz_physics_world_destroy(handle);
        return true;
    }
}

/// <summary>
/// Source-generated (<see cref="LibraryImportAttribute"/>) bindings: no runtime marshalling stubs, so they
/// work under Native AOT and trimming. Every function is a thin C ABI entry point that never unwinds.
/// </summary>
internal static unsafe partial class NativeMethods
{
    public const string Library = "blitz_native";

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial uint blitz_native_version();

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial uint blitz_native_features();

    // ---------------------------------------------------------------- physics world

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial PhysicsWorldSafeHandle blitz_physics_world_create(float gravityX, float gravityY, float lengthUnit);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void blitz_physics_world_destroy(IntPtr world);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int blitz_physics_world_set_gravity(PhysicsWorldSafeHandle world, float gx, float gy);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int blitz_physics_world_set_iterations(PhysicsWorldSafeHandle world, int iterations);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int blitz_physics_world_step(PhysicsWorldSafeHandle world, float dt, int substeps);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int blitz_physics_drain_events(PhysicsWorldSafeHandle world, BnEvent* output, int capacity);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int blitz_physics_slot_count(PhysicsWorldSafeHandle world);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int blitz_physics_body_count(PhysicsWorldSafeHandle world);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int blitz_physics_read_transforms(PhysicsWorldSafeHandle world, float* output, int capacity);

    // ---------------------------------------------------------------- bodies

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial ulong blitz_physics_body_create(PhysicsWorldSafeHandle world, BnBodyDesc* desc);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int blitz_physics_body_destroy(PhysicsWorldSafeHandle world, ulong body);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int blitz_physics_body_set_transform(PhysicsWorldSafeHandle world, ulong body, float x, float y, float rotation);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int blitz_physics_body_set_velocity(PhysicsWorldSafeHandle world, ulong body, float vx, float vy, float angular);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int blitz_physics_body_apply(PhysicsWorldSafeHandle world, ulong body, int kind, float fx, float fy, float px, float py, int atPoint);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int blitz_physics_body_apply_torque(PhysicsWorldSafeHandle world, ulong body, int kind, float value);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int blitz_physics_body_set_param(PhysicsWorldSafeHandle world, ulong body, uint param, float value);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int blitz_physics_body_set_filter(PhysicsWorldSafeHandle world, ulong body, uint category, uint mask);

    // ---------------------------------------------------------------- joints

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial ulong blitz_physics_joint_create_distance(PhysicsWorldSafeHandle world, ulong a, ulong b, float ax, float ay, float bx, float by, float length, float frequencyHz, float dampingRatio);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial ulong blitz_physics_joint_create_revolute(PhysicsWorldSafeHandle world, ulong a, ulong b, float x, float y);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int blitz_physics_joint_destroy(PhysicsWorldSafeHandle world, ulong joint);

    // ---------------------------------------------------------------- queries

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int blitz_physics_raycast(PhysicsWorldSafeHandle world, float ox, float oy, float tx, float ty, BnFilter* filter, BnHit* output);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int blitz_physics_raycast_all(PhysicsWorldSafeHandle world, float ox, float oy, float tx, float ty, BnFilter* filter, BnHit* output, int capacity);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int blitz_physics_shapecast(PhysicsWorldSafeHandle world, BnShape* shape, float x, float y, float rotation, float tx, float ty, BnFilter* filter, BnHit* output);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int blitz_physics_overlap_shape(PhysicsWorldSafeHandle world, BnShape* shape, float x, float y, float rotation, BnFilter* filter, ulong* output, int capacity);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int blitz_physics_overlap_aabb(PhysicsWorldSafeHandle world, float minX, float minY, float maxX, float maxY, BnFilter* filter, ulong* output, int capacity);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int blitz_physics_collide_shape(PhysicsWorldSafeHandle world, BnShape* shape, float x, float y, float rotation, BnFilter* filter, BnContact* output, int capacity);

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int blitz_physics_read_contact_points(PhysicsWorldSafeHandle world, float* output, int capacity);

    // ---------------------------------------------------------------- pathfinding

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int blitz_astar_find_path(byte* costs, int width, int height, int sx, int sy, int gx, int gy, int connectivity, int* outXy, int outCapacity, float* outCost);

    // ---------------------------------------------------------------- particles

    [LibraryImport(Library)] [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int blitz_particles_update(float* px, float* py, float* vx, float* vy, float* life, float* rotation, float* angularVelocity,
        int count, ParticleForces* forces, float dt, int parallel);
}
