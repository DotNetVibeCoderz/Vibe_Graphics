using System.Numerics;
using System.Runtime.InteropServices;
using Blitz.Net.Gpu.Interop;
using Blitz.Net.Graphics;
using Blitz.Net.Input;

namespace Blitz.Net.Gpu;

/// <summary>A native window handle a <see cref="GpuPresenter"/> can draw into.</summary>
public readonly record struct NativeWindowHandle(NativeWindowKind Kind, nint Window, nint Display)
{
    /// <summary>Win32: HWND and (optionally) HINSTANCE.</summary>
    public static NativeWindowHandle Win32(nint hwnd, nint hinstance = 0) => new(NativeWindowKind.Win32, hwnd, hinstance);
    /// <summary>X11: the Window id and the Display*.</summary>
    public static NativeWindowHandle Xlib(nint window, nint display) => new(NativeWindowKind.Xlib, window, display);
    /// <summary>Wayland: wl_surface* and wl_display*.</summary>
    public static NativeWindowHandle Wayland(nint surface, nint display) => new(NativeWindowKind.Wayland, surface, display);
    /// <summary>macOS: an NSView* (layer-backed).</summary>
    public static NativeWindowHandle AppKit(nint nsView) => new(NativeWindowKind.AppKit, nsView, 0);
}

public enum NativeWindowKind
{
    Win32 = 1,
    Xlib = 2,
    Wayland = 3,
    AppKit = 4,
}

/// <summary>
/// Shows a render target directly in a native window through a wgpu surface: no readback, no CPU copy. Combine
/// with <see cref="GpuReadbackMode.None"/> so frames never leave the GPU. The frame is letterboxed and scaled
/// with nearest filtering (whole multiples when <see cref="IntegerScaling"/> is set).
/// </summary>
public sealed unsafe class GpuPresenter : IDisposable
{
    private readonly GpuRenderBackend _backend;
    private uint _id;

    internal GpuPresenter(GpuRenderBackend backend, uint id, int width, int height)
    {
        _backend = backend; _id = id; Width = width; Height = height;
    }

    /// <summary>Surface size in pixels.</summary>
    public int Width { get; private set; }
    public int Height { get; private set; }

    public bool IntegerScaling { get; set; }

    /// <summary>Creates a presenter for a window you own. Throws when the adapter cannot present to it.</summary>
    public static GpuPresenter Create(GpuRenderBackend backend, NativeWindowHandle window, int width, int height, bool vsync = true)
    {
        uint id = 0;
        if (GpuNative.bg_presenter_create(backend.Handle, (uint)window.Kind, (ulong)window.Window, (ulong)window.Display,
                (uint)width, (uint)height, vsync ? 1u : 0u, &id) != 0)
            throw new InvalidOperationException(GpuNative.LastError());
        return new GpuPresenter(backend, id, width, height);
    }

    /// <summary>Call when the window is resized.</summary>
    public void Resize(int width, int height)
    {
        if (width <= 0 || height <= 0 || (width == Width && height == Height)) return;
        Width = width; Height = height;
        GpuNative.bg_presenter_resize(_backend.Handle, _id, (uint)width, (uint)height);
    }

    /// <summary>Presents <paramref name="target"/> (uploading CPU changes first). Returns false when the frame was skipped.</summary>
    public bool Present(Texture2D target)
    {
        if (_id == 0 || !_backend.EnsureTarget(target, out uint tid)) return false;
        return GpuNative.bg_present(_backend.Handle, _id, tid, IntegerScaling ? 1u : 0u) == 1;
    }

    /// <summary>Maps a window pixel to framebuffer coordinates, using the same letterbox as <see cref="Present"/>.</summary>
    public Vector2 WindowToFramebuffer(Vector2 window, int framebufferWidth, int framebufferHeight) =>
        Letterbox.ToFramebuffer(window, Width, Height, framebufferWidth, framebufferHeight, IntegerScaling);

    public void Dispose()
    {
        if (_id != 0 && _backend.Handle != 0) GpuNative.bg_presenter_release(_backend.Handle, _id);
        _id = 0;
    }
}

internal static class Letterbox
{
    public static Vector2 ToFramebuffer(Vector2 p, int sw, int sh, int tw, int th, bool integer)
    {
        float scale = MathF.Min(sw / (float)tw, sh / (float)th);
        if (integer && scale >= 1) scale = MathF.Floor(scale);
        float dw = MathF.Round(tw * scale), dh = MathF.Round(th * scale);
        float dx = MathF.Floor((sw - dw) / 2), dy = MathF.Floor((sh - dh) / 2);
        return new Vector2((p.X - dx) / dw * tw, (p.Y - dy) / dh * th);
    }
}

/// <summary>Settings for <see cref="BlitzGpuWindow.Run"/>.</summary>
public sealed record GpuWindowOptions
{
    /// <summary>Window title; defaults to the game's title.</summary>
    public string? Title { get; init; }
    /// <summary>Initial client size; defaults to the framebuffer size times <see cref="Scale"/>.</summary>
    public int Width { get; init; }
    public int Height { get; init; }
    public int Scale { get; init; } = 2;
    /// <summary>Borderless fullscreen on the current monitor.</summary>
    public bool Fullscreen { get; init; }
    public bool VSync { get; init; } = true;
    public bool Resizable { get; init; } = true;
    public bool IntegerScaling { get; init; }
    /// <summary>Device options (HDR, tone mapping, adapter). Readback is forced to <see cref="GpuReadbackMode.None"/>.</summary>
    public GpuOptions Gpu { get; init; } = new();
}

/// <summary>
/// Runs a <see cref="Game"/> in a native window (winit, in Rust) rendered entirely on the GPU: SpriteBatch, the
/// scene's lighting and post effects go through <see cref="GpuRenderBackend"/> and the frame is presented straight
/// from VRAM, with no Avalonia and no readback.
/// <code>
/// BlitzGpuWindow.Run(new MyGame(), new GpuWindowOptions { Fullscreen = true });
/// </code>
/// Blocks until the window closes or the game calls <c>Exit()</c>. Not available in the browser or on mobile.
/// </summary>
public static unsafe class BlitzGpuWindow
{
    private sealed class Session(Game game, GpuWindowOptions options)
    {
        public readonly Game Game = game;
        public readonly GpuWindowOptions Options = options;
        public GpuRenderBackend? Backend;
        public uint Presenter;
        public int SurfaceWidth, SurfaceHeight;
        public Exception? Error;
    }

    /// <summary>Opens the window and runs the game. Throws when no window or GPU could be created.</summary>
    public static void Run(Game game, GpuWindowOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(game);
        options ??= new GpuWindowOptions();
        if (!GpuRuntime.IsAvailable) throw new PlatformNotSupportedException($"Blitz.Net GPU library unavailable: {GpuRuntime.UnavailableReason}");
        var session = new Session(game, options);
        Exception? failure = null;
        void Loop()
        {
            var handle = GCHandle.Alloc(session);
            try
            {
                var cfg = new GpuWindowConfig
                {
                    Width = (uint)(options.Width > 0 ? options.Width : game.Width * Math.Max(1, options.Scale)),
                    Height = (uint)(options.Height > 0 ? options.Height : game.Height * Math.Max(1, options.Scale)),
                    Fullscreen = options.Fullscreen ? 1u : 0u,
                    VSync = options.VSync ? 1u : 0u,
                    Resizable = options.Resizable ? 1u : 0u,
                    Options = GpuRenderBackend.ToNative(options.Gpu),
                };
                byte[] title = System.Text.Encoding.UTF8.GetBytes(options.Title ?? game.Settings.Title);
                int rc;
                fixed (byte* t = title)
                    rc = GpuNative.bg_window_run(&cfg, t, (uint)title.Length, &OnFrame, &OnEvent, GCHandle.ToIntPtr(handle));
                if (session.Error != null) failure = session.Error;
                else if (rc != 0) failure = new InvalidOperationException(GpuNative.LastError());
            }
            finally
            {
                session.Backend?.Detach(game);
                handle.Free();
            }
        }
        if (OperatingSystem.IsWindows())
        {
            // winit wants an STA thread on Windows; .NET's main thread may not be one.
            var thread = new Thread(Loop) { Name = "Blitz.Net GPU window" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
        }
        else Loop();
        if (failure != null) throw new InvalidOperationException("BlitzGpuWindow failed: " + failure.Message, failure);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static int OnFrame(nint user, nint gpu, uint presenter, float dt, uint width, uint height)
    {
        var s = (Session)GCHandle.FromIntPtr(user).Target!;
        try
        {
            s.Backend ??= GpuRenderBackend.Wrap(gpu, s.Options.Gpu with { Readback = GpuReadbackMode.None });
            s.Presenter = presenter;
            s.SurfaceWidth = (int)width; s.SurfaceHeight = (int)height;
            s.Backend.Attach(s.Game);
            s.Game.Tick(dt);
            s.Backend.Attach(s.Game); // the scene may have been created in Initialize during the first Tick
            if (s.Backend.EnsureTarget(s.Game.Framebuffer, out uint tid))
                GpuNative.bg_present(gpu, presenter, tid, s.Options.IntegerScaling ? 1u : 0u);
            return s.Game.ExitRequested ? 0 : 1;
        }
        catch (Exception e)
        {
            s.Error = e;
            return 0;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static void OnEvent(nint user, GpuInputEvent* e)
    {
        var s = (Session)GCHandle.FromIntPtr(user).Target!;
        try
        {
            var input = s.Game.Input;
            switch (e->Kind)
            {
                case 1 or 2 when e->Code > 0 && e->Code < (uint)Keys.Count:
                    input.SetKey((Keys)e->Code, e->Kind == 1);
                    break;
                case 3 or 4 when e->Code <= 2:
                    input.SetMouseButton((MouseButton)e->Code, e->Kind == 3);
                    break;
                case 5 when s.SurfaceWidth > 0:
                    input.SetMousePosition(Letterbox.ToFramebuffer(new Vector2(e->X, e->Y), s.SurfaceWidth, s.SurfaceHeight,
                        s.Game.Width, s.Game.Height, s.Options.IntegerScaling));
                    break;
                case 6:
                    input.AddWheel(e->Y);
                    break;
                case 7:
                    s.SurfaceWidth = (int)e->X; s.SurfaceHeight = (int)e->Y;
                    break;
                case 9 when e->Code == 0:
                    input.ReleaseAll();
                    break;
            }
        }
        catch (Exception ex) { s.Error ??= ex; }
    }
}
