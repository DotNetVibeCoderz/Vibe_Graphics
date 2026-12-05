using System.Diagnostics;
using Blitz.Net.Graphics;
using Blitz.Net.Input;
using Blitz.Net.Mathematics;

namespace Blitz.Net;

/// <summary>Startup settings for a <see cref="Game"/>.</summary>
public sealed record GameSettings
{
    public string Title { get; init; } = "Blitz.Net Game";
    /// <summary>Logical resolution of the framebuffer. Hosts scale it to the window.</summary>
    public int Width { get; init; } = 640;
    public int Height { get; init; } = 360;
    /// <summary>Fixed simulation rate for <see cref="Game.FixedUpdate"/> (physics, netcode).</summary>
    public int FixedUpdateHz { get; init; } = 60;
    /// <summary>Caps catch-up ticks after a hitch, preventing the "spiral of death".</summary>
    public int MaxFixedStepsPerFrame { get; init; } = 5;
    public Color ClearColor { get; init; } = new(24, 26, 36);
    /// <summary>Hosts scale the framebuffer by whole multiples only (crisp pixel art).</summary>
    public bool IntegerScaling { get; init; }
}

/// <summary>
/// The base class of every Blitz.Net game. A host (Avalonia window, Blazor canvas, headless test runner)
/// owns the clock and calls <see cref="Tick"/>; the game advances fixed-step simulation, variable-step
/// update, and renders into <see cref="Framebuffer"/>, which the host then presents.
///
/// Override <see cref="Initialize"/>, <see cref="Update"/>, <see cref="FixedUpdate"/> and
/// <see cref="Draw"/>, or set <see cref="Scene"/> to let a scene tree do the work.
/// </summary>
public abstract class Game : IDisposable
{
    private double _accumulator;
    private double _total;
    private long _frame, _ticks;
    private bool _initialized;

    protected Game(GameSettings? settings = null)
    {
        Settings = settings ?? new GameSettings();
        Framebuffer = new Texture2D(Settings.Width, Settings.Height) { Name = "Framebuffer" };
        Camera = new Camera2D(Settings.Width, Settings.Height) { Position = new(Settings.Width / 2f, Settings.Height / 2f) };
    }

    public GameSettings Settings { get; }
    public Texture2D Framebuffer { get; private set; }
    public SpriteBatch Batch { get; } = new();
    public InputState Input { get; } = new();
    public Camera2D Camera { get; }
    public FrameStats Stats { get; } = new();
    public Assets.AssetManager Assets { get; } = new();

    /// <summary>Optional scene tree; when set it is updated and drawn automatically.</summary>
    public Scene.SceneTree? Scene { get; set; }

    public int Width => Framebuffer.Width;
    public int Height => Framebuffer.Height;
    public float FixedStep => 1f / Settings.FixedUpdateHz;
    public bool Paused { get; set; }
    /// <summary>Global time multiplier (slow motion, fast forward).</summary>
    public float TimeScale { get; set; } = 1f;
    public double TotalTime => _total;
    public long FrameCount => _frame;
    public bool ExitRequested { get; private set; }

    /// <summary>Asks the host to close the game.</summary>
    public void Exit() => ExitRequested = true;

    /// <summary>Changes the logical resolution (e.g. when the host window is resized in "fill" mode).</summary>
    public void Resize(int width, int height)
    {
        if (width == Framebuffer.Width && height == Framebuffer.Height) return;
        Framebuffer = new Texture2D(Math.Max(1, width), Math.Max(1, height)) { Name = "Framebuffer" };
        Camera.ViewportSize = new(Framebuffer.Width, Framebuffer.Height);
        OnResize(Framebuffer.Width, Framebuffer.Height);
    }

    // ------------------------------------------------------------------ overridables

    /// <summary>Called once before the first frame. Load assets and build the world here.</summary>
    protected virtual void Initialize() { }

    /// <summary>Called at <see cref="GameSettings.FixedUpdateHz"/>, possibly several times per frame.</summary>
    protected virtual void FixedUpdate(in GameTime time) { }

    /// <summary>Called once per frame with the real (scaled) delta time.</summary>
    protected virtual void Update(in GameTime time) { }

    /// <summary>Renders the frame. The default clears, draws the scene through <see cref="Camera"/>.</summary>
    protected virtual void Draw(in GameTime time)
    {
        Framebuffer.Clear(Settings.ClearColor);
        if (Scene != null) Scene.Draw(this, time);
    }

    protected virtual void OnResize(int width, int height) { }

    // ------------------------------------------------------------------ loop

    /// <summary>Advances the game by <paramref name="elapsedSeconds"/> of real time and renders one frame.</summary>
    public void Tick(double elapsedSeconds)
    {
        if (!_initialized) { _initialized = true; Initialize(); Scene?.EnsureReady(); }
        long frameStart = Stopwatch.GetTimestamp();
        elapsedSeconds = Math.Clamp(elapsedSeconds, 0, 0.25);
        double dt = Paused ? 0 : elapsedSeconds * TimeScale;

        // Profiler hooks: one frame per tick, with a scope per phase. All no-ops (one branch) while disabled.
        bool profiling = Diagnostics.Profiler.BeginFrame(this);
        using (Diagnostics.Profiler.Scope("Input")) Input.BeginFrame();
        long updateStart = Stopwatch.GetTimestamp();
        _accumulator += dt;
        int steps = 0;
        double step = 1.0 / Settings.FixedUpdateHz;
        using (Diagnostics.Profiler.Scope("Fixed"))
        {
            while (_accumulator >= step && steps < Settings.MaxFixedStepsPerFrame)
            {
                var ft = GameTime.Fixed((float)step, _total, _ticks++);
                FixedUpdate(ft);
                Scene?.FixedUpdate(ft);
                _accumulator -= step;
                steps++;
            }
        }
        // Hit the catch-up cap: drop the backlog (keep the fractional remainder) instead of spiralling.
        if (_accumulator >= step) _accumulator %= step;
        _total += dt;
        var time = new GameTime((float)dt, _total, _frame, (float)(_accumulator / step));
        using (Diagnostics.Profiler.Scope("Update"))
        {
            Update(time);
            Scene?.Update(time);
            Camera.Update((float)dt);
        }
        Stats.UpdateMs = Stopwatch.GetElapsedTime(updateStart).TotalMilliseconds;
        Stats.FixedTicksLastFrame = steps;

        long drawStart = Stopwatch.GetTimestamp();
        Batch.TotalCommands = 0;
        using (Diagnostics.Profiler.Scope("Draw")) Draw(time);
        using (Diagnostics.Profiler.Scope("Post"))
        {
            Framebuffer.MarkDirty();
            Stats.DrawMs = Stopwatch.GetElapsedTime(drawStart).TotalMilliseconds;
            Stats.DrawCalls = (int)Batch.TotalCommands;
            _frame++;
            Stats.Push(Stopwatch.GetElapsedTime(frameStart).TotalMilliseconds);
        }
        if (profiling) Diagnostics.Profiler.EndFrame();
    }

    /// <summary>Runs <paramref name="frames"/> frames at a fixed rate with no host: for tests, servers and screenshots.</summary>
    public void RunHeadless(int frames, double frameSeconds = 1.0 / 60)
    {
        for (int i = 0; i < frames && !ExitRequested; i++) Tick(frameSeconds);
    }

    /// <summary>Saves the current framebuffer as PNG.</summary>
    public void SaveScreenshot(string path) => Framebuffer.SavePng(path);

    /// <summary>Draws FPS and timing in the corner. Call at the end of <see cref="Draw"/>.</summary>
    protected void DrawDebugOverlay()
    {
        Batch.Begin(Framebuffer);
        string text = $"FPS {Stats.Fps:0}  frame {Stats.AverageFrameMs:0.0}ms  draw {Stats.DrawMs:0.0}ms  calls {Stats.DrawCalls}";
        var size = BitmapFont.Default.MeasureString(text);
        Batch.FillRect(new Rect(4, 4, size.X + 8, size.Y + 4), new Color(0, 0, 0, 160));
        Batch.DrawString(text, new(8, 6), Color.White);
        Batch.End();
    }

    public virtual void Dispose() { GC.SuppressFinalize(this); }
}
