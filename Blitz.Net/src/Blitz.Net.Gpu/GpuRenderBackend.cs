using System.Collections.Concurrent;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Blitz.Net.Gpu.Interop;
using Blitz.Net.Graphics;
using Blitz.Net.Graphics.Lighting;
using Blitz.Net.Graphics.PostProcessing;
using Blitz.Net.Mathematics;

namespace Blitz.Net.Gpu;

/// <summary>
/// Draws <see cref="SpriteBatch"/> commands with wgpu (Vulkan, DX12, Metal or GL) instead of the CPU rasterizer.
/// <code>
/// batch.Backend = GpuRenderBackend.CreateOrNull(); // null (CPU) when there is no GPU or native library
/// </code>
/// <para>
/// <b>Residency.</b> Every <see cref="Texture2D"/> used as a target keeps a GPU copy. The CPU pixels are uploaded
/// only when the texture's <see cref="Texture2D.Version"/> changed since the GPU last synchronised it (partial
/// uploads when only <see cref="Texture2D.MarkDirty(RectI)"/> regions changed), so consecutive batches, GPU
/// lighting and GPU post effects chain on the GPU. With <see cref="GpuReadbackMode.Synchronous"/> (default) the
/// result is copied back after every operation, so CPU code always sees correct pixels.
/// </para>
/// <para>Use one backend from one thread (the game loop). It is not thread-safe.</para>
/// </summary>
public sealed unsafe partial class GpuRenderBackend : IRenderBackend, IDisposable
{
    private nint _gpu;
    private readonly bool _owns;
    private readonly ConditionalWeakTable<Texture2D, TexState> _states = new();
    private readonly ConcurrentQueue<uint> _released = new();
    private uint _nextId = 1;
    private GpuInstance[] _instances = new GpuInstance[4096];
    private GpuBatch[] _batches = new GpuBatch[256];
    private readonly long _start = Stopwatch.GetTimestamp();
    private readonly string _name;

    /// <summary>Why the last <see cref="CreateOrNull"/> returned null (null after a success).</summary>
    public static string? LastCreateError { get; private set; }

    /// <summary>The adapter in use.</summary>
    public GpuInfo Info { get; }

    /// <summary>The options this backend was created with.</summary>
    public GpuOptions Options { get; }

    /// <inheritdoc />
    public string Name => _name;

    /// <summary>When pixels are copied back to the CPU. Can be changed at any time.</summary>
    public GpuReadbackMode Readback { get; set; }

    /// <summary>Seconds passed to materials as <c>input.time</c>. Null (default) uses the time since creation.</summary>
    public float? Time { get; set; }

    /// <summary>The last native error (validation, device lost...), or null. Operations that fail fall back to the CPU.</summary>
    public string? LastError { get; private set; }

    /// <summary>Instances and batches (draw calls) submitted by the last <see cref="Render"/>.</summary>
    public int LastInstanceCount { get; private set; }

    /// <inheritdoc cref="LastInstanceCount"/>
    public int LastBatchCount { get; private set; }

    /// <summary>GPU light map renderer; assign to <see cref="LightingSystem.Backend"/> (or call <see cref="Attach"/>).</summary>
    public ILightingBackend Lighting { get; }

    /// <summary>GPU post effects; assign to <see cref="PostProcessor.Backend"/> (or call <see cref="Attach"/>).</summary>
    public IPostProcessBackend PostProcessing { get; }

    private GpuRenderBackend(nint gpu, bool owns, GpuOptions options)
    {
        _gpu = gpu; _owns = owns; Options = options; Readback = options.Readback;
        Info = QueryInfo(gpu);
        _name = $"wgpu ({Info.ApiName})";
        Lighting = new GpuLighting(this);
        PostProcessing = new GpuPostProcessing(this);
    }

    /// <summary>
    /// Creates the backend, or returns null when the native library is missing or no GPU adapter (not even the
    /// software fallback) is available. <see cref="LastCreateError"/> says why.
    /// </summary>
    public static GpuRenderBackend? CreateOrNull(GpuOptions? options = null)
    {
        options ??= new GpuOptions();
        if (!GpuRuntime.IsAvailable) { LastCreateError = GpuRuntime.UnavailableReason; return null; }
        var o = ToNative(options);
        nint gpu = 0;
        try
        {
            if (GpuNative.bg_create(&o, &gpu) != 0 || gpu == 0) { LastCreateError = GpuNative.LastError(); return null; }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { LastCreateError = e.Message; return null; }
        LastCreateError = null;
        return new GpuRenderBackend(gpu, owns: true, options);
    }

    /// <summary>Wraps a device owned by native code (the <see cref="BlitzGpuWindow"/> loop).</summary>
    internal static GpuRenderBackend Wrap(nint gpu, GpuOptions options) => new(gpu, owns: false, options);

    internal nint Handle => _gpu;

    internal static GpuCreateOptions ToNative(GpuOptions o) => new()
    {
        Power = o.PowerPreference == GpuPowerPreference.LowPower ? 1u : 0u,
        ForceFallback = o.ForceFallbackAdapter ? 1u : 0u,
        Hdr = o.Hdr ? 1u : 0u,
        ToneMap = (uint)o.ToneMapping,
        Exposure = o.Exposure,
        Backends = (uint)o.Backends,
    };

    private static GpuInfo QueryInfo(nint gpu)
    {
        GpuAdapterInfo i;
        byte* name = stackalloc byte[256];
        uint len = 0;
        GpuNative.bg_info(gpu, &i, name, 256, &len);
        string n = System.Text.Encoding.UTF8.GetString(name, (int)Math.Min(len, 256u));
        var api = i.Backend switch { 1 => GpuApi.Vulkan, 2 => GpuApi.Metal, 3 => GpuApi.Dx12, 4 => GpuApi.Gl, 5 => GpuApi.WebGpu, _ => GpuApi.Unknown };
        return new GpuInfo(n, api, (GpuDeviceType)Math.Min(i.DeviceType, 4u), i.Vendor, i.Device, i.Hdr != 0);
    }

    /// <summary>Changes the HDR tone mapping used by readback and present.</summary>
    public void SetToneMapping(GpuToneMapping mode, float exposure = 1f)
    {
        if (_gpu != 0) GpuNative.bg_set_tonemap(_gpu, (uint)mode, exposure);
    }

    /// <summary>
    /// Routes <paramref name="game"/>'s batch, and its scene's lighting and post-processing if present, through this
    /// backend. Call again after the scene changes (cheap and idempotent).
    /// </summary>
    public void Attach(Game game)
    {
        game.Batch.Backend = this;
        if (game.Scene is { } scene)
        {
            if (scene.Lighting is { } l) l.Backend = Lighting;
            if (scene.PostProcess is { } p) p.Backend = PostProcessing;
        }
    }

    /// <summary>Returns <paramref name="game"/> to the CPU rasterizer.</summary>
    public void Detach(Game game)
    {
        if (ReferenceEquals(game.Batch.Backend, this)) game.Batch.Backend = null;
        if (game.Scene is { } scene)
        {
            if (scene.Lighting is { } l && ReferenceEquals(l.Backend, Lighting)) l.Backend = null;
            if (scene.PostProcess is { } p && ReferenceEquals(p.Backend, PostProcessing)) p.Backend = null;
        }
    }

    // ------------------------------------------------------------------ texture and target tracking

    /// <summary>Per-texture GPU bookkeeping. Collected with the texture; the finalizer queues the GPU copy for release.</summary>
    private sealed class TexState(uint id, ConcurrentQueue<uint> released)
    {
        public readonly uint Id = id;
        public int UploadedVersion = int.MinValue;
        public int SyncedVersion = int.MinValue;
        public bool HasTarget;
        ~TexState() => released.Enqueue(Id);
    }

    private TexState State(Texture2D t)
    {
        if (_states.TryGetValue(t, out var s)) return s;
        s = new TexState(_nextId++, _released);
        _states.Add(t, s);
        return s;
    }

    private void DrainReleases()
    {
        while (_released.TryDequeue(out uint id)) GpuNative.bg_texture_release(_gpu, id);
    }

    /// <summary>The GPU id of <paramref name="texture"/>, uploading it (or its dirty region) when it changed.</summary>
    internal bool EnsureTexture(Texture2D texture, out uint id)
    {
        var s = State(texture);
        id = s.Id;
        if (s.UploadedVersion == texture.Version) return true;
        var r = texture.TryGetDirtyRegion(s.UploadedVersion, out var d) ? d : texture.Bounds;
        int rc;
        fixed (uint* p = texture.Pixels)
            rc = GpuNative.bg_texture_upload(_gpu, id, (uint)texture.Width, (uint)texture.Height, p, (uint)r.X, (uint)r.Y, (uint)r.Width, (uint)r.Height);
        if (rc != 0) return Fail("texture upload");
        s.UploadedVersion = texture.Version;
        return true;
    }

    /// <summary>Makes the GPU copy of a render target current, uploading CPU changes when its version moved.</summary>
    internal bool EnsureTarget(Texture2D target, out uint id)
    {
        id = 0;
        if (_gpu == 0) return false;
        DrainReleases();
        var s = State(target);
        id = s.Id;
        if (s.HasTarget && s.SyncedVersion == target.Version) return true;
        var r = s.HasTarget && target.TryGetDirtyRegion(s.SyncedVersion, out var d) ? d : target.Bounds;
        int rc;
        fixed (uint* p = target.Pixels)
            rc = GpuNative.bg_target_upload(_gpu, id, (uint)target.Width, (uint)target.Height, p, (uint)r.X, (uint)r.Y, (uint)r.Width, (uint)r.Height);
        if (rc != 0) { s.HasTarget = false; return Fail("target upload"); }
        s.HasTarget = true;
        s.SyncedVersion = target.Version;
        return true;
    }

    /// <summary>
    /// Ends a GPU operation on <paramref name="target"/>: reads back per <see cref="Readback"/>, and records the
    /// version the caller's hook will produce (every engine hook marks the target dirty exactly once afterwards).
    /// </summary>
    internal bool Finish(Texture2D target, uint id, bool callerMarksDirty = true)
    {
        var s = State(target);
        if (Readback == GpuReadbackMode.Synchronous)
        {
            int rc;
            fixed (uint* p = target.Pixels) rc = GpuNative.bg_target_read(_gpu, id, p, (uint)target.Pixels.Length);
            if (rc != 0) { s.HasTarget = false; return Fail("readback"); }
        }
        s.SyncedVersion = target.Version + (callerMarksDirty ? 1 : 0);
        return true;
    }

    private bool Fail(string what)
    {
        LastError = $"{what}: {GpuNative.LastError()}";
        Debug.WriteLine($"Blitz.Net.Gpu: {LastError}");
        return false;
    }

    /// <summary>
    /// <see cref="GpuReadbackMode.Deferred"/>: queues a readback of this frame and copies the previous one into
    /// <paramref name="target"/>'s pixels (one frame of latency; the CPU never waits for the current frame).
    /// Call once per frame as the last step of <c>Game.Draw</c>. Returns true when the pixels were updated.
    /// Does nothing in the other modes.
    /// </summary>
    /// <param name="target">The frame (usually <c>Game.Framebuffer</c>).</param>
    /// <param name="hostMarksDirtyAfter">True when called inside <c>Game.Draw</c>: <c>Game.Tick</c> marks the
    /// framebuffer dirty afterwards, which must not trigger a re-upload of the older CPU pixels.</param>
    public bool EndFrame(Texture2D target, bool hostMarksDirtyAfter = true)
    {
        if (Readback != GpuReadbackMode.Deferred || _gpu == 0) return false;
        var s = State(target);
        if (!s.HasTarget || s.SyncedVersion != target.Version) return false;
        int rc;
        fixed (uint* p = target.Pixels) rc = GpuNative.bg_target_read_async(_gpu, s.Id, p, (uint)target.Pixels.Length);
        if (rc < 0) { s.HasTarget = false; return Fail("async readback"); }
        if (rc == 1) target.MarkDirty();
        s.SyncedVersion = target.Version + (hostMarksDirtyAfter ? 1 : 0);
        return rc == 1;
    }

    /// <summary>Synchronously copies the GPU copy of <paramref name="target"/> into its pixels (any mode).</summary>
    public bool ReadBack(Texture2D target)
    {
        if (_gpu == 0) return false;
        var s = State(target);
        if (!s.HasTarget || s.SyncedVersion != target.Version) return false;
        int rc;
        fixed (uint* p = target.Pixels) rc = GpuNative.bg_target_read(_gpu, s.Id, p, (uint)target.Pixels.Length);
        if (rc != 0) return Fail("readback");
        target.MarkDirty();
        s.SyncedVersion = target.Version;
        return true;
    }

    // ------------------------------------------------------------------ IRenderBackend

    /// <inheritdoc />
    public bool Render(Texture2D target, RectI scissor, ReadOnlySpan<DrawCommand> commands)
    {
        if (!EnsureTarget(target, out uint tid)) return false;
        if (!Convert(commands, out int instanceCount, out int batchCount)) return false;
        if (_materials.Count > 0 && !SyncMaterials()) return false;
        GpuNative.bg_set_time(_gpu, Time ?? (float)Stopwatch.GetElapsedTime(_start).TotalSeconds);
        int rc;
        fixed (GpuInstance* ip = _instances)
        fixed (GpuBatch* bp = _batches)
            rc = GpuNative.bg_render(_gpu, tid, scissor.X, scissor.Y, scissor.Width, scissor.Height, ip, (uint)instanceCount, bp, (uint)batchCount);
        LastInstanceCount = instanceCount; LastBatchCount = batchCount;
        if (rc != 0) { State(target).HasTarget = false; return Fail("render"); }
        return Finish(target, tid);
    }

    /// <summary>Packs commands into instances and same-texture/blend/material runs. Allocation-free once warmed up.</summary>
    private bool Convert(ReadOnlySpan<DrawCommand> commands, out int instanceCount, out int batchCount)
    {
        instanceCount = 0; batchCount = 0;
        if (_instances.Length < commands.Length) _instances = new GpuInstance[Math.Max(commands.Length, _instances.Length * 2)];
        var inst = _instances;
        Texture2D? lastTex = null;
        uint lastId = 0;
        int n = 0, nb = 0;
        // Current run; texture 0 = shapes only so far (a later sprite may adopt the run).
        uint curTex = 0, curBlend = uint.MaxValue, curMat = 0;
        for (int i = 0; i < commands.Length; i++)
        {
            ref readonly var c = ref commands[i];
            ref var o = ref inst[n];
            uint tex = 0, mat = 0;
            uint flags = c.Blend == BlendMode.Opaque ? 1u << 8 : 0u;
            switch (c.Kind)
            {
                case DrawKind.Sprite:
                    if (c.Color == 0 || c.Texture is null) continue; // the CPU skips fully transparent tints too
                    if (!ReferenceEquals(c.Texture, lastTex))
                    {
                        if (!EnsureTexture(c.Texture, out lastId)) return false;
                        lastTex = c.Texture;
                    }
                    tex = lastId;
                    if (c.MaterialId != 0 && _materials.ContainsKey(c.MaterialId)) mat = c.MaterialId;
                    var m = c.Transform;
                    o.A = new Vector4(m.M11, m.M12, m.M21, m.M22);
                    o.B = new Vector4(m.M31, m.M32, c.Source.Width, c.Source.Height);
                    o.C0 = (uint)c.Source.X; o.C1 = (uint)c.Source.Y; o.C2 = c.Color; o.C3 = 0u | flags;
                    break;
                case DrawKind.Convex:
                    var p3 = c.PointCount >= 4 ? c.P3 : c.P2;
                    o.A = new Vector4(c.P0.X, c.P0.Y, c.P1.X, c.P1.Y);
                    o.B = new Vector4(c.P2.X, c.P2.Y, p3.X, p3.Y);
                    o.C0 = 0; o.C1 = 0; o.C2 = c.Color; o.C3 = 1u | flags;
                    break;
                default:
                    o.A = new Vector4(c.P0.X, c.P0.Y, c.Radius, c.InnerRadius);
                    o.B = default;
                    o.C0 = 0; o.C1 = 0; o.C2 = c.Color; o.C3 = 2u | flags;
                    break;
            }
            uint blend = (uint)c.Blend;
            bool joins = nb > 0 && blend == curBlend && mat == curMat && (tex == 0 || curTex == 0 || tex == curTex);
            if (joins)
            {
                _batches[nb - 1].Count++;
                if (curTex == 0 && tex != 0) { curTex = tex; _batches[nb - 1].Texture = tex; }
            }
            else
            {
                if (nb == _batches.Length) Array.Resize(ref _batches, nb * 2);
                _batches[nb++] = new GpuBatch { First = (uint)n, Count = 1, Texture = tex, Blend = blend, Material = mat };
                curTex = tex; curBlend = blend; curMat = mat;
            }
            n++;
        }
        instanceCount = n; batchCount = nb;
        return true;
    }

    // ------------------------------------------------------------------ disposal

    public void Dispose()
    {
        if (_gpu == 0) return;
        foreach (var m in _materials.Values.ToArray()) m.Dispose();
        if (_owns) GpuNative.bg_destroy(_gpu);
        _gpu = 0;
    }
}
