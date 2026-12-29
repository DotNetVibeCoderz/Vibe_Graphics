using System.Numerics;
using ThreeNet.Interop;

namespace ThreeNet;

/// <summary>
/// A node in the scene graph. A node is a thin handle into the native scene:
/// it holds no state of its own, and two handles pointing at the same node in
/// the same scene compare equal.
/// </summary>
public sealed class Node : IEquatable<Node>
{
    internal Node(Scene scene, uint id)
    {
        Scene = scene;
        Id = id;
    }

    /// <summary>The scene that owns this node.</summary>
    public Scene Scene { get; }

    /// <summary>Native identifier; <c>0</c> is the null handle.</summary>
    public uint Id { get; }

    /// <summary>True when this handle does not point at a node.</summary>
    public bool IsNull => Id == 0;

    /// <summary>Node name, used by <see cref="Scene.FindByName"/>.</summary>
    public unsafe string Name
    {
        get => NativeError.ReadString((buffer, capacity) =>
            NativeMethods.tn_node_get_name(Scene.Handle, Id, (byte*)buffer, capacity));
        set => NativeError.Check(NativeMethods.tn_node_set_name(Scene.Handle, Id, value));
    }

    /// <summary>Local position relative to the parent.</summary>
    public Vector3 Position
    {
        get => GetTransform().Translation;
        set => NativeError.Check(NativeMethods.tn_node_set_position(Scene.Handle, Id, value));
    }

    /// <summary>Local rotation relative to the parent.</summary>
    public Quaternion Rotation
    {
        get
        {
            NativeTransform transform = GetTransform();
            return new Quaternion(transform.Rotation.X, transform.Rotation.Y, transform.Rotation.Z, transform.Rotation.W);
        }
        set => NativeError.Check(NativeMethods.tn_node_set_rotation(
            Scene.Handle, Id, new Vector4(value.X, value.Y, value.Z, value.W)));
    }

    /// <summary>
    /// Local rotation as Euler angles in radians (pitch, yaw, roll), applied in
    /// YXZ order like Three.js.
    /// </summary>
    public Vector3 EulerAngles
    {
        get
        {
            NativeError.Check(NativeMethods.tn_node_get_euler_angles(Scene.Handle, Id, out Vector3 angles));
            return angles;
        }
        set => NativeError.Check(NativeMethods.tn_node_set_euler_angles(Scene.Handle, Id, value));
    }

    /// <summary>Local scale relative to the parent.</summary>
    public Vector3 Scale
    {
        get => GetTransform().Scale;
        set => NativeError.Check(NativeMethods.tn_node_set_scale(Scene.Handle, Id, value));
    }

    /// <summary>
    /// Hides the node and its subtree when false. This is the node's own switch: it stays true for a node whose
    /// parent is hidden.
    /// </summary>
    public bool Visible
    {
        get
        {
            NativeError.Check(NativeMethods.tn_node_get_visible(Scene.Handle, Id, out int visible));
            return visible != 0;
        }

        set => NativeError.Check(NativeMethods.tn_node_set_visible(Scene.Handle, Id, value ? 1 : 0));
    }

    /// <summary>Layer bitmask; a camera only renders nodes sharing a bit with it.</summary>
    public uint Layers
    {
        set => NativeError.Check(NativeMethods.tn_node_set_layers(Scene.Handle, Id, value));
    }

    /// <summary>Free slot for application data (an id, an index, a handle).</summary>
    public ulong Tag
    {
        get
        {
            NativeError.Check(NativeMethods.tn_node_get_user_data(Scene.Handle, Id, out ulong value));
            return value;
        }
        set => NativeError.Check(NativeMethods.tn_node_set_user_data(Scene.Handle, Id, value));
    }

    /// <summary>Light attached to this node, if any.</summary>
    public Light? Light
    {
        get
        {
            int status = NativeMethods.tn_node_get_light(Scene.Handle, Id, out NativeLightDesc desc);
            return status == NativeStatus.Ok ? ThreeNet.Light.FromNative(desc) : null;
        }
        set
        {
            if (value is { } light)
            {
                NativeLightDesc desc = light.ToNative();
                NativeError.Check(NativeMethods.tn_node_set_light(Scene.Handle, Id, in desc));
            }
            else
            {
                NativeError.Check(NativeMethods.tn_node_clear_light(Scene.Handle, Id));
            }
        }
    }

    /// <summary>Camera attached to this node, if any.</summary>
    public Camera? Camera
    {
        get
        {
            int status = NativeMethods.tn_node_get_camera(Scene.Handle, Id, out NativeCameraDesc desc);
            return status == NativeStatus.Ok ? ThreeNet.Camera.FromNative(desc) : null;
        }
        set
        {
            if (value is { } camera)
            {
                NativeCameraDesc desc = camera.ToNative();
                NativeError.Check(NativeMethods.tn_node_set_camera(Scene.Handle, Id, in desc));
            }
            else
            {
                NativeError.Check(NativeMethods.tn_node_clear_camera(Scene.Handle, Id));
            }
        }
    }

    /// <summary>Projected decal attached to this node, if any.</summary>
    public Decal? Decal
    {
        get
        {
            int status = NativeMethods.tn_node_get_decal(Scene.Handle, Id, out NativeDecalDesc desc);
            return status == NativeStatus.Ok ? ThreeNet.Decal.FromNative(Scene, desc) : null;
        }
        set
        {
            if (value is { } decal)
            {
                NativeDecalDesc desc = decal.ToNative();
                NativeError.Check(NativeMethods.tn_node_set_decal(Scene.Handle, Id, in desc));
            }
            else
            {
                NativeError.Check(NativeMethods.tn_node_clear_decal(Scene.Handle, Id));
            }
        }
    }

    /// <summary>Local reflection probe attached to this node, if any.</summary>
    public ReflectionProbe? ReflectionProbe
    {
        get
        {
            int status = NativeMethods.tn_node_get_reflection_probe(
                Scene.Handle, Id, out NativeReflectionProbeDesc desc);
            return status == NativeStatus.Ok ? ThreeNet.ReflectionProbe.FromNative(Scene, desc) : null;
        }
        set
        {
            if (value is { } probe)
            {
                NativeReflectionProbeDesc desc = probe.ToNative();
                NativeError.Check(NativeMethods.tn_node_set_reflection_probe(Scene.Handle, Id, in desc));
            }
            else
            {
                NativeError.Check(NativeMethods.tn_node_clear_reflection_probe(Scene.Handle, Id));
            }
        }
    }

    /// <summary>Planar reflection mirror / calm-water plane attached to this node, if any.</summary>
    public PlanarReflection? PlanarReflection
    {
        get
        {
            int status = NativeMethods.tn_node_get_planar_reflection(
                Scene.Handle, Id, out NativePlanarReflectionDesc desc);
            return status == NativeStatus.Ok ? ThreeNet.PlanarReflection.FromNative(desc) : null;
        }
        set
        {
            if (value is { } reflector)
            {
                NativePlanarReflectionDesc desc = reflector.ToNative();
                NativeError.Check(NativeMethods.tn_node_set_planar_reflection(Scene.Handle, Id, in desc));
            }
            else
            {
                NativeError.Check(NativeMethods.tn_node_clear_planar_reflection(Scene.Handle, Id));
            }
        }
    }

    /// <summary>Parent node, or null for the root.</summary>
    public Node? Parent
    {
        get
        {
            uint parent = NativeMethods.tn_node_get_parent(Scene.Handle, Id);
            return parent == 0 ? null : new Node(Scene, parent);
        }
        set => NativeError.Check(NativeMethods.tn_scene_set_parent(Scene.Handle, Id, value?.Id ?? 0));
    }

    /// <summary>Direct children of this node.</summary>
    public IReadOnlyList<Node> Children
    {
        get
        {
            uint count = NativeMethods.tn_node_get_child_count(Scene.Handle, Id);
            Node[] children = new Node[count];
            for (uint i = 0; i < count; i++)
            {
                children[i] = new Node(Scene, NativeMethods.tn_node_get_child(Scene.Handle, Id, i));
            }

            return children;
        }
    }

    /// <summary>World matrix, with every ancestor transform applied.</summary>
    public unsafe Matrix4x4 WorldMatrix
    {
        get
        {
            Matrix4x4 matrix;
            NativeError.Check(NativeMethods.tn_node_get_world_matrix(Scene.Handle, Id, (float*)&matrix));
            return matrix;
        }
    }

    /// <summary>World space position, taken from the world matrix.</summary>
    public Vector3 WorldPosition => WorldMatrix.Translation;

    /// <summary>Creates a child node.</summary>
    public Node CreateChild(string? name = null) => Scene.CreateNode(this, name);

    /// <summary>Attaches a geometry / material pair so the node renders as a mesh.</summary>
    public void AttachMesh(Geometry geometry, Material material) =>
        NativeError.Check(NativeMethods.tn_node_attach_mesh(Scene.Handle, Id, geometry.Id, material.Id));

    /// <summary>
    /// Draws the mesh on this node many times from one draw call, once per
    /// transform given. The transforms apply inside the node transform, so
    /// moving the node still moves the whole set.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is what a forest or a crowd wants: <see cref="Clone"/> shares the
    /// geometry but still costs a draw call each, while a thousand instances
    /// here are one. The cost is that they share everything - one material, one
    /// set of morph weights, one entry in the frustum test, which uses the
    /// node's own bounds rather than each instance's.
    /// </para>
    /// <para>
    /// Pass an empty span to make it an ordinary single mesh again.
    /// </para>
    /// </remarks>
    public unsafe void SetInstances(ReadOnlySpan<Matrix4x4> transforms)
    {
        fixed (Matrix4x4* matrices = transforms)
        {
            NativeError.Check(NativeMethods.tn_node_set_instances(
                Scene.Handle, Id, (float*)matrices, (uint)transforms.Length));
        }
    }

    /// <summary>
    /// Places instances from positions alone, each with its own uniform scale
    /// and turn about Y - which is most of what scattering trees or rocks needs.
    /// </summary>
    public void SetInstances(ReadOnlySpan<Vector3> positions, float scale = 1f)
    {
        Matrix4x4[] transforms = new Matrix4x4[positions.Length];
        for (int i = 0; i < positions.Length; i++)
        {
            transforms[i] = Matrix4x4.CreateScale(scale) * Matrix4x4.CreateTranslation(positions[i]);
        }

        SetInstances(transforms);
    }

    /// <summary>Drops the instances, leaving an ordinary single mesh.</summary>
    public unsafe void ClearInstances() =>
        NativeError.Check(NativeMethods.tn_node_set_instances(Scene.Handle, Id, null, 0));

    /// <summary>How many copies this node draws; 0 means it is an ordinary mesh.</summary>
    public int InstanceCount => Math.Max(0, NativeMethods.tn_node_instance_count(Scene.Handle, Id));

    /// <summary>
    /// Replaces the mesh with a different geometry as the camera gets further

    /// away. Each level is the geometry to draw and the distance it is used out
    /// to, nearest first; past the last distance the node is not drawn at all,
    /// so pass <see cref="float.PositiveInfinity"/> last to keep it forever.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The level is chosen before the bounds are taken, so culling and the
    /// shadow caster agree with whatever is being drawn. Distance is measured
    /// from the camera to the node origin, not to the nearest point of the mesh.
    /// </para>
    /// <para>
    /// A null geometry draws nothing, which is how a node is allowed to
    /// disappear in the distance:
    /// </para>
    /// <code>
    /// node.SetLevelsOfDetail(
    ///     (detailed, 20f),                  // close up
    ///     (cheap, 120f),                    // further out
    ///     (null, float.PositiveInfinity));  // gone past that
    /// </code>
    /// </remarks>
    public unsafe void SetLevelsOfDetail(params (Geometry? Geometry, float Distance)[] levels)
    {
        Span<uint> ids = levels.Length <= 16 ? stackalloc uint[levels.Length] : new uint[levels.Length];
        Span<float> distances = levels.Length <= 16 ? stackalloc float[levels.Length] : new float[levels.Length];
        for (int i = 0; i < levels.Length; i++)
        {
            ids[i] = levels[i].Geometry?.Id ?? 0;
            distances[i] = levels[i].Distance;
        }

        fixed (uint* geometries = ids)
        fixed (float* ranges = distances)
        {
            NativeError.Check(NativeMethods.tn_node_set_lod(Scene.Handle, Id, geometries, ranges, (uint)levels.Length));
        }
    }

    /// <summary>Drops every level, so the mesh is drawn as it is again.</summary>
    public unsafe void ClearLevelsOfDetail() =>
        NativeError.Check(NativeMethods.tn_node_set_lod(Scene.Handle, Id, null, null, 0));

    /// <summary>How many levels of detail this node carries.</summary>
    public int LevelOfDetailCount => Math.Max(0, NativeMethods.tn_node_lod_count(Scene.Handle, Id));

    /// <summary>
    /// Whether the mesh on this node renders into shadow maps. Defaults to true;
    /// has no effect on nodes without a mesh.
    /// </summary>

    public bool CastShadow
    {
        get => (GetShadowFlags() & 1) != 0;
        set => NativeError.Check(NativeMethods.tn_node_set_shadow_flags(Scene.Handle, Id, value ? 1 : 0, ReceiveShadow ? 1 : 0));
    }

    /// <summary>Whether the mesh on this node is darkened by shadows. Defaults to true.</summary>
    public bool ReceiveShadow
    {
        get => (GetShadowFlags() & 2) != 0;
        set => NativeError.Check(NativeMethods.tn_node_set_shadow_flags(Scene.Handle, Id, CastShadow ? 1 : 0, value ? 1 : 0));
    }

    /// <summary>
    /// Sets <see cref="CastShadow"/> and <see cref="ReceiveShadow"/> on this node and
    /// every descendant that has a mesh (handy for imported models).
    /// </summary>
    public void SetShadowsRecursive(bool cast, bool receive)
    {
        Stack<Node> pending = new();
        pending.Push(this);
        while (pending.TryPop(out Node? node))
        {
            // Nodes without a mesh report "no mesh"; they are simply skipped.
            _ = NativeMethods.tn_node_set_shadow_flags(Scene.Handle, node.Id, cast ? 1 : 0, receive ? 1 : 0);
            foreach (Node child in node.Children)
            {
                pending.Push(child);
            }
        }
    }

    private uint GetShadowFlags()
    {
        NativeError.Check(NativeMethods.tn_node_get_shadow_flags(Scene.Handle, Id, out uint flags));
        return flags;
    }

    /// <summary>Removes the mesh from this node, keeping the node itself.</summary>
    public void DetachMesh() => NativeError.Check(NativeMethods.tn_node_detach_mesh(Scene.Handle, Id));

    /// <summary>The geometry this node draws, or null when it has no mesh.</summary>
    /// <summary>
    /// Deforms this skinned mesh on the GPU instead of the CPU.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Only the joint matrices travel each frame - a few kilobytes for a
    /// skeleton - against a whole vertex buffer per mesh on the CPU path, and
    /// the deformed vertices are written straight into the buffer the draw
    /// reads. For a crowd of skinned characters that is the difference between
    /// the bus being the bottleneck and it not mattering.
    /// </para>
    /// <para>
    /// The cost is that the CPU no longer knows the pose. A raycast against
    /// this mesh hits its bind pose, and so do its bounds, so a character that
    /// animates well outside the bind pose can cull wrongly at the edge of the
    /// frame. CPU skinning stays correct and stays the right choice unless
    /// throughput is the actual problem.
    /// </para>
    /// <para>
    /// Morph targets are applied on the CPU and do not reach this path. Needs
    /// <see cref="Renderer.SupportsCompute"/>; without it the mesh simply stays
    /// in its bind pose.
    /// </para>
    /// </remarks>
    public bool GpuSkinning
    {
        get
        {
            int value = NativeMethods.tn_node_get_gpu_skinning(Scene.Handle, Id);
            NativeError.Check(value);
            return value != 0;
        }

        set => NativeError.Check(NativeMethods.tn_node_set_gpu_skinning(Scene.Handle, Id, value ? 1 : 0));
    }

    public Geometry? Geometry
    {
        get
        {
            NativeError.Check(NativeMethods.tn_node_get_mesh(Scene.Handle, Id, out uint geometry, out _));
            return geometry == 0 ? null : new Geometry(Scene, geometry);
        }
    }

    /// <summary>The material this node draws with, or null when it has no mesh.</summary>
    public Material? Material
    {
        get
        {
            NativeError.Check(NativeMethods.tn_node_get_mesh(Scene.Handle, Id, out _, out uint material));
            return material == 0 ? null : new Material(Scene, material);
        }
    }

    /// <summary>
    /// How many blend shape weights this node carries, one per morph target on
    /// its mesh. Zero when the mesh has no blend shapes.
    /// </summary>
    public int MorphWeightCount
    {
        get
        {
            int count = NativeMethods.tn_node_morph_weight_count(Scene.Handle, Id);
            NativeError.Check(count);
            return count;
        }
    }

    /// <summary>
    /// Sets one blend shape weight. 0 is the rest pose and 1 the full shape;
    /// values outside that range are allowed and are what over-driven
    /// expressions are made of.
    /// </summary>
    /// <remarks>
    /// The mesh is deformed on the CPU during <see cref="Scene.UpdateAnimations"/>,
    /// so call that once a frame after changing weights. Two nodes sharing one
    /// morphed geometry cannot hold different expressions.
    /// </remarks>
    public void SetMorphWeight(int index, float value) =>
        NativeError.Check(NativeMethods.tn_node_set_morph_weight(Scene.Handle, Id, (uint)index, value));

    /// <summary>Replaces every weight at once.</summary>
    public unsafe void SetMorphWeights(ReadOnlySpan<float> weights)
    {
        fixed (float* values = weights)
        {
            NativeError.Check(NativeMethods.tn_node_set_morph_weights(Scene.Handle, Id, values, (uint)weights.Length));
        }
    }

    /// <summary>Reads the current weights.</summary>
    public unsafe float[] GetMorphWeights()
    {
        int count = MorphWeightCount;
        if (count <= 0)
        {
            return [];
        }

        float[] weights = new float[count];
        fixed (float* values = weights)
        {
            NativeError.Check(NativeMethods.tn_node_get_morph_weights(Scene.Handle, Id, values, (uint)count));
        }

        return weights;
    }

    /// <summary>Sets the local transform in one call.</summary>
    public void SetTransform(Vector3 position, Quaternion rotation, Vector3 scale)
    {
        NativeTransform transform = new()
        {
            Translation = position,
            Rotation = new Vector4(rotation.X, rotation.Y, rotation.Z, rotation.W),
            Scale = scale,
        };
        NativeError.Check(NativeMethods.tn_node_set_transform(Scene.Handle, Id, in transform));
    }

    /// <summary>Rotates the node so its -Z axis points at <paramref name="target"/>.</summary>
    public void LookAt(Vector3 target, Vector3? up = null) =>
        NativeError.Check(NativeMethods.tn_node_look_at(Scene.Handle, Id, target, up ?? Vector3.UnitY));

    /// <summary>Moves the node by <paramref name="delta"/> in parent space.</summary>
    public void Translate(Vector3 delta) => Position += delta;

    /// <summary>Rotates the node by <paramref name="rotation"/> in local space.</summary>
    public void Rotate(Quaternion rotation) => Rotation = Quaternion.Normalize(Rotation * rotation);

    /// <summary>
    /// Copies this node and its whole subtree under <paramref name="parent"/>
    /// (the scene root when null). The copy shares geometry, materials and
    /// textures, so instancing an imported model costs almost nothing.
    /// </summary>
    public Node Clone(Node? parent = null) =>
        new(Scene, NativeError.CheckHandle(NativeMethods.tn_node_clone(Scene.Handle, Id, parent?.Id ?? 0)));

    /// <summary>Removes this node and its subtree from the scene.</summary>
    public void Remove() => Scene.Remove(this);

    private NativeTransform GetTransform()
    {
        NativeError.Check(NativeMethods.tn_node_get_transform(Scene.Handle, Id, out NativeTransform transform));
        return transform;
    }

    public bool Equals(Node? other) => other is not null && Id == other.Id && ReferenceEquals(Scene, other.Scene);

    public override bool Equals(object? obj) => Equals(obj as Node);

    public override int GetHashCode() => HashCode.Combine(Scene, Id);

    public override string ToString() => IsNull ? "Node(null)" : $"Node(#{Id} {Name})";

    public static bool operator ==(Node? left, Node? right) =>
        left is null ? right is null : left.Equals(right);

    public static bool operator !=(Node? left, Node? right) => !(left == right);
}
