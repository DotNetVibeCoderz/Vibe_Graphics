using System.Numerics;
using ThreeNet.Interop;

namespace ThreeNet;

/// <summary>What <see cref="XrRuntime.Probe"/> found.</summary>
public sealed record XrRuntimeInfo(
    bool LoaderFound,
    bool RuntimeFound,
    bool HeadsetFound,
    string RuntimeName,
    string RuntimeVersion,
    string SystemName,
    uint VendorId,
    int RecommendedEyeWidth,
    int RecommendedEyeHeight,
    int ViewCount,
    bool OrientationTracking,
    bool PositionTracking,
    string Message);

/// <summary>OpenXR discovery (the loader is opened dynamically).</summary>
public static class XrRuntime
{
    /// <summary>
    /// Looks for the OpenXR loader, an installed runtime and a connected head
    /// mounted display, and reads the recommended per-eye resolution.
    /// Render to the headset with <see cref="XrSession"/>; <see cref="StereoRig"/>
    /// covers stereo previews and 3D displays.
    /// </summary>
    public static unsafe XrRuntimeInfo Probe()
    {
        NativeXrInfo info = default;
        string text = NativeError.ReadString((buffer, capacity) => NativeMethods.tn_xr_probe(out info, (byte*)buffer, capacity));
        string[] parts = text.Split('|');
        string Part(int index) => index < parts.Length ? parts[index] : string.Empty;
        return new XrRuntimeInfo(
            info.LoaderFound != 0,
            info.RuntimeFound != 0,
            info.HeadsetFound != 0,
            Part(0),
            Part(1),
            Part(2),
            info.VendorId,
            (int)info.RecommendedWidth,
            (int)info.RecommendedHeight,
            (int)info.ViewCount,
            info.OrientationTracking != 0,
            info.PositionTracking != 0,
            Part(3));
    }
}

/// <summary>Graphics binding between the OpenXR runtime and the renderer.</summary>
public enum XrGraphicsApi
{
    /// <summary>D3D12 on Windows when the runtime offers it, otherwise Vulkan.</summary>
    Auto = 0,
    /// <summary><c>XR_KHR_D3D12_enable</c> (Windows Mixed Reality, HoloLens remoting, SteamVR, Meta Link).</summary>
    D3D12 = 1,
    /// <summary><c>XR_KHR_vulkan_enable2</c> (SteamVR, Monado, Meta Link).</summary>
    Vulkan = 2,
}

/// <summary>The space head poses are reported in; the camera rig node stands for its origin.</summary>
public enum XrReferenceSpace
{
    /// <summary>Where the headset was when tracking started (seated scale).</summary>
    Local = 0,
    /// <summary>The floor at the centre of the play area; falls back to <see cref="Local"/> without one.</summary>
    Stage = 1,
}

/// <summary>OpenXR session states (the values of <c>XrSessionState</c>).</summary>
public enum XrSessionState
{
    Unknown = 0,
    Idle = 1,
    Ready = 2,
    Synchronized = 3,
    Visible = 4,
    Focused = 5,
    Stopping = 6,
    LossPending = 7,
    Exiting = 8,
}

/// <summary>How the headset composes the image with the world.</summary>
public enum XrBlendMode
{
    Unknown = 0,
    /// <summary>VR headsets.</summary>
    Opaque = 1,
    /// <summary>See-through displays such as HoloLens: black is transparent.</summary>
    Additive = 2,
    /// <summary>Passthrough video.</summary>
    AlphaBlend = 3,
}

/// <summary>Settings for <see cref="XrSession.Create"/>.</summary>
public sealed record XrSessionOptions
{
    /// <summary>Renderer quality. Width, height and BGRA output come from the swapchain; motion blur is forced off.</summary>
    public RendererOptions Renderer { get; init; } = RendererOptions.Default;

    public XrGraphicsApi Graphics { get; init; } = XrGraphicsApi.Auto;

    public XrReferenceSpace ReferenceSpace { get; init; } = XrReferenceSpace.Local;

    /// <summary>Multiplies the runtime's recommended eye resolution (clamped to its maximum).</summary>
    public float ResolutionScale { get; init; } = 1f;

    public float Near { get; init; } = 0.05f;

    public float Far { get; init; } = 1000f;

    internal NativeXrSessionDesc ToNative() => new()
    {
        Renderer = Renderer.ToNative(),
        Graphics = (uint)Graphics,
        ReferenceSpace = (uint)ReferenceSpace,
        ResolutionScale = ResolutionScale,
        Near = Near,
        Far = Far,
    };
}

/// <summary>What an <see cref="XrSession"/> negotiated with the runtime.</summary>
public sealed record XrSessionInfo(
    XrGraphicsApi Graphics,
    int EyeWidth,
    int EyeHeight,
    int ViewCount,
    bool BgraSwapchain,
    XrBlendMode BlendMode,
    XrReferenceSpace ReferenceSpace,
    string RuntimeName,
    string SystemName);

/// <summary>
/// Renders a <see cref="ThreeNet.Scene"/> to an OpenXR headset. Each frame call
/// <see cref="PollEvents"/> (it begins and ends the session as the runtime
/// asks), then <see cref="TryRenderFrame"/> while <see cref="IsRunning"/>.
/// <see cref="TryRenderFrame"/> blocks in <c>xrWaitFrame</c>, which paces the
/// loop to the display; call everything from one thread and keep the session
/// off the UI thread. Dispose when <see cref="State"/> reaches
/// <see cref="XrSessionState.Exiting"/> or <see cref="XrSessionState.LossPending"/>.
/// </summary>
public sealed class XrSession : IDisposable
{
    /// <summary>Native status meaning "no runtime, headset or graphics binding".</summary>
    public const int UnavailableStatus = NativeStatus.XrUnavailable;

    private nint _handle;

    private XrSession(Scene scene, nint handle)
    {
        Scene = scene;
        _handle = handle;
        Info = ReadInfo(out _);
    }

    public Scene Scene { get; }

    public XrSessionInfo Info { get; }

    /// <summary>State after the last <see cref="PollEvents"/>.</summary>
    public XrSessionState State { get; private set; }

    /// <summary>Between READY and STOPPING: frames are being shown.</summary>
    public bool IsRunning
    {
        get
        {
            ReadInfo(out NativeXrSessionInfo info);
            return info.Running != 0;
        }
    }

    /// <summary>The runtime ended the session; dispose it.</summary>
    public bool ShouldExit => State is XrSessionState.Exiting or XrSessionState.LossPending;

    private nint Handle
    {
        get
        {
            ObjectDisposedException.ThrowIf(_handle == nint.Zero, this);
            return _handle;
        }
    }

    /// <summary>
    /// Starts a session on the connected headset. Throws a
    /// <see cref="ThreeNetException"/> whose <see cref="ThreeNetException.Status"/>
    /// is <see cref="UnavailableStatus"/> when there is no runtime or headset;
    /// see <see cref="TryCreate"/> for the non-throwing form.
    /// </summary>
    public static XrSession Create(Scene scene, XrSessionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(scene);
        NativeXrSessionDesc desc = (options ?? new XrSessionOptions()).ToNative();
        int status = NativeMethods.tn_xr_session_create(in desc, out nint handle);
        if (status < 0 || handle == nint.Zero)
        {
            throw new ThreeNetException($"XrSession.Create failed: {NativeError.GetLastMessage()} (status {status})", status);
        }

        return new XrSession(scene, handle);
    }

    /// <summary>Like <see cref="Create"/>, but returns false with the reason when no headset can be used.</summary>
    public static bool TryCreate(Scene scene, XrSessionOptions? options, out XrSession? session, out string message)
    {
        try
        {
            session = Create(scene, options);
            message = string.Empty;
            return true;
        }
        catch (ThreeNetException exception) when (exception.Status == UnavailableStatus)
        {
            session = null;
            message = exception.Message;
            return false;
        }
    }

    /// <summary>Handles runtime events and returns the session state.</summary>
    public XrSessionState PollEvents()
    {
        NativeError.Check(NativeMethods.tn_xr_session_poll_events(Handle, out int state));
        State = (XrSessionState)state;
        return State;
    }

    /// <summary>
    /// Waits for the next display frame, renders both eyes from
    /// <paramref name="cameraRig"/> (the reference space origin placed in the
    /// world; move it to move the viewer) and submits them. Two child eye nodes
    /// are created under the rig on first use. Returns false when nothing was
    /// shown: the session is not running, the runtime skipped the frame or
    /// tracking is lost.
    /// </summary>
    public bool TryRenderFrame(Node cameraRig)
    {
        ArgumentNullException.ThrowIfNull(cameraRig);
        if (!ReferenceEquals(cameraRig.Scene, Scene))
        {
            throw new ArgumentException("the camera rig belongs to another scene", nameof(cameraRig));
        }

        NativeError.Check(NativeMethods.tn_xr_session_render_frame(Handle, Scene.Handle, cameraRig.Id, out int rendered));
        return rendered != 0;
    }

    /// <summary>Asks the runtime to end the session (it moves through STOPPING to EXITING).</summary>
    public void RequestExit() => NativeError.Check(NativeMethods.tn_xr_session_request_exit(Handle));

    private unsafe XrSessionInfo ReadInfo(out NativeXrSessionInfo info)
    {
        NativeXrSessionInfo native = default;
        nint handle = Handle;
        // The first (sizing) call already fills the struct, even when both names are empty.
        string text = NativeError.ReadString((buffer, capacity) =>
            NativeMethods.tn_xr_session_get_info(handle, out native, (byte*)buffer, capacity));
        info = native;
        string[] parts = text.Split('|');
        return new XrSessionInfo(
            (XrGraphicsApi)native.Graphics,
            (int)native.Width,
            (int)native.Height,
            (int)native.ViewCount,
            native.ColorFormat == 2,
            (XrBlendMode)native.BlendMode,
            (XrReferenceSpace)native.ReferenceSpace,
            parts.Length > 0 ? parts[0] : string.Empty,
            parts.Length > 1 ? parts[1] : string.Empty);
    }

    public void Dispose()
    {
        if (_handle == nint.Zero)
        {
            return;
        }

        NativeMethods.tn_xr_session_destroy(_handle);
        _handle = nint.Zero;
        GC.SuppressFinalize(this);
    }

    ~XrSession() => Dispose();
}

/// <summary>
/// Two eye cameras under a head node with off-axis frusta that converge at a
/// focal distance (no toe-in, so no vertical parallax). Render each eye with
/// its own camera, or use <see cref="RenderSideBySide"/> for 3D displays and
/// previews.
/// </summary>
public sealed class StereoRig
{
    public StereoRig(Scene scene, Node head, float interpupillaryDistance = 0.064f, float verticalFieldOfView = 1.6f, float focalDistance = 2f)
    {
        Scene = scene;
        Head = head;
        LeftEye = scene.CreateNode(head, "left eye");
        RightEye = scene.CreateNode(head, "right eye");
        InterpupillaryDistance = interpupillaryDistance;
        VerticalFieldOfView = verticalFieldOfView;
        FocalDistance = focalDistance;
        Apply(1f);
    }

    public Scene Scene { get; }

    public Node Head { get; }

    public Node LeftEye { get; }

    public Node RightEye { get; }

    public float InterpupillaryDistance { get; set; }

    public float VerticalFieldOfView { get; set; }

    /// <summary>Distance at which both eyes' images coincide (zero parallax plane).</summary>
    public float FocalDistance { get; set; }

    public float Near { get; set; } = 0.05f;

    public float Far { get; set; } = 1000f;

    /// <summary>Recomputes eye offsets and frusta for an eye aspect ratio (width / height).</summary>
    public void Apply(float eyeAspect)
    {
        float halfIpd = InterpupillaryDistance * 0.5f;
        float tanY = MathF.Tan(VerticalFieldOfView * 0.5f);
        float tanX = tanY * eyeAspect;
        float focal = MathF.Max(FocalDistance, 0.01f);
        (Node node, float offset)[] eyes = [(LeftEye, -halfIpd), (RightEye, halfIpd)];
        foreach ((Node node, float offset) in eyes)
        {
            node.Position = new Vector3(offset, 0f, 0f);
            // Shift the frustum so the focal plane centre stays on the head axis.
            float shift = -offset / focal;
            node.Camera = Camera.OffAxis(MathF.Atan(-tanX + shift), MathF.Atan(tanX + shift), MathF.Atan(tanY), MathF.Atan(-tanY), Near, Far);
        }
    }

    /// <summary>
    /// Renders both eyes with <paramref name="eyeRenderer"/> (sized for one eye)
    /// and returns a side-by-side RGBA / BGRA image twice the renderer width.
    /// </summary>
    public byte[] RenderSideBySide(Renderer eyeRenderer)
    {
        Apply(eyeRenderer.AspectRatio);
        int width = eyeRenderer.Width;
        int height = eyeRenderer.Height;
        byte[] result = new byte[width * 2 * height * 4];
        eyeRenderer.Render(Scene, LeftEye);
        byte[] left = eyeRenderer.ReadPixels();
        eyeRenderer.Render(Scene, RightEye);
        byte[] right = eyeRenderer.ReadPixels();
        for (int y = 0; y < height; y++)
        {
            left.AsSpan(y * width * 4, width * 4).CopyTo(result.AsSpan(y * width * 2 * 4, width * 4));
            right.AsSpan(y * width * 4, width * 4).CopyTo(result.AsSpan((y * width * 2 * 4) + (width * 4), width * 4));
        }

        return result;
    }
}
