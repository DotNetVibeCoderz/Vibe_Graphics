using System.Numerics;
using Blitz.Net.Mathematics;

namespace Blitz.Net.Graphics;

/// <summary>
/// Collects draw calls between <see cref="Begin"/> and <see cref="End"/>, then rasterizes them into the
/// target. Rendering is split into horizontal bands processed in parallel; each band replays every
/// command clipped to itself, so the output is identical to a single-threaded render regardless of
/// core count. The API follows MonoGame's SpriteBatch closely.
/// </summary>
public sealed class SpriteBatch
{
    private DrawCommand[] _commands;
    private int _count;
    private bool _active;
    private Texture2D? _target;
    private Matrix3x2 _transform;
    private SpriteSortMode _sort;
    private RectI _scissor;
    private readonly Comparison<DrawCommand> _backToFront = (a, b) => a.Depth != b.Depth ? a.Depth.CompareTo(b.Depth) : a.Order.CompareTo(b.Order);
    private readonly Comparison<DrawCommand> _frontToBack = (a, b) => a.Depth != b.Depth ? b.Depth.CompareTo(a.Depth) : a.Order.CompareTo(b.Order);

    /// <summary>Blend mode applied to subsequent draws. Reset by <see cref="Begin"/>.</summary>
    public BlendMode Blend { get; set; }

    /// <summary>
    /// GPU material id recorded into subsequent draws (<see cref="DrawCommand.MaterialId"/>; 0 = none). Reset by
    /// <see cref="Begin"/>. Backends that support materials (Blitz.Net.Gpu) shade those draws with it; the CPU
    /// rasterizer ignores it.
    /// </summary>
    public ushort MaterialId { get; set; }

    /// <summary>Minimum number of commands before rendering is parallelised.</summary>
    public int ParallelThreshold { get; set; } = 64;

    /// <summary>Draw calls rasterized by the last <see cref="End"/>.</summary>
    public int LastCommandCount { get; private set; }

    /// <summary>Total draw calls since the counter was last reset by the host (for profilers).</summary>
    public long TotalCommands { get; set; }

    /// <summary>
    /// Optional renderer that receives the recorded commands at <see cref="End"/> (for example the wgpu backend
    /// in Blitz.Net.Gpu). When it returns false, or is null, the built-in CPU rasterizer draws the batch.
    /// </summary>
    public IRenderBackend? Backend { get; set; }

    /// <summary>
    /// Process-wide diagnostics hook (editor frame debugger, profilers): sees every batch, after sorting, before
    /// it is rendered. Keep implementations cheap; leave null in shipping builds.
    /// </summary>
    public static IBatchObserver? Observer { get; set; }

    public SpriteBatch(int initialCapacity = 2048) => _commands = new DrawCommand[initialCapacity];

    public bool IsActive => _active;
    public Matrix3x2 Transform => _transform;
    public Texture2D? Target => _target;

    public void Begin(Texture2D target, Matrix3x2? transform = null, BlendMode blend = BlendMode.Alpha,
        SpriteSortMode sortMode = SpriteSortMode.Deferred, RectI? scissor = null)
    {
        if (_active) throw new InvalidOperationException("Begin called twice without End.");
        _active = true; _target = target; _transform = transform ?? Matrix3x2.Identity;
        _sort = sortMode; Blend = blend; MaterialId = 0; _count = 0;
        _scissor = scissor is { } s ? RectI.Intersect(s, target.Bounds) : target.Bounds;
    }

    private ref DrawCommand Push()
    {
        if (!_active) throw new InvalidOperationException("Call Begin before drawing.");
        if (_count == _commands.Length) Array.Resize(ref _commands, _count * 2);
        ref var c = ref _commands[_count];
        c = default;
        c.Order = _count++;
        c.Blend = Blend;
        c.MaterialId = MaterialId;
        return ref c;
    }

    // ---------------------------------------------------------------- sprites

    public void Draw(Texture2D texture, Vector2 position, Color color) =>
        Draw(new TextureRegion(texture), position, color);

    public void Draw(TextureRegion region, Vector2 position, Color color) =>
        Draw(region, position, color, 0f, Vector2.Zero, Vector2.One);

    /// <summary>Draws a texture region with full transform control.</summary>
    /// <param name="region">The texture area to draw.</param>
    /// <param name="position">Where the origin lands, in batch (usually world) space.</param>
    /// <param name="color">Tint, multiplied with the texture (white = unchanged).</param>
    /// <param name="rotation">Rotation in radians around the origin.</param>
    /// <param name="origin">Pivot in region pixels; position, rotation and scale are applied around it.</param>
    /// <param name="scale">Scale per axis.</param>
    /// <param name="effects">Horizontal and/or vertical flipping.</param>
    /// <param name="depth">Sort key used by <see cref="SpriteSortMode.BackToFront"/> and <see cref="SpriteSortMode.FrontToBack"/>.</param>
    public void Draw(TextureRegion region, Vector2 position, Color color, float rotation, Vector2 origin, Vector2 scale,
        SpriteEffects effects = SpriteEffects.None, float depth = 0f)
    {
        if (region.Source.IsEmpty) return;
        var m = Matrix3x2.CreateTranslation(-origin);
        if (effects != SpriteEffects.None)
        {
            // Mirror within the region's own pixel space before anything else.
            float sx = (effects & SpriteEffects.FlipHorizontally) != 0 ? -1 : 1;
            float sy = (effects & SpriteEffects.FlipVertically) != 0 ? -1 : 1;
            var flip = Matrix3x2.CreateScale(sx, sy) * Matrix3x2.CreateTranslation(sx < 0 ? region.Width : 0, sy < 0 ? region.Height : 0);
            m = flip * m;
        }
        if (scale != Vector2.One) m *= Matrix3x2.CreateScale(scale);
        if (rotation != 0f) m *= Matrix3x2.CreateRotation(rotation);
        m *= Matrix3x2.CreateTranslation(position);
        DrawTransformed(region, m, color, depth);
    }

    public void Draw(TextureRegion region, Vector2 position, Color color, float rotation, Vector2 origin, float scale,
        SpriteEffects effects = SpriteEffects.None, float depth = 0f) =>
        Draw(region, position, color, rotation, origin, new Vector2(scale), effects, depth);

    /// <summary>Stretches a region to fill a destination rectangle.</summary>
    public void Draw(TextureRegion region, Rect destination, Color color, float depth = 0f)
    {
        if (region.Source.IsEmpty) return;
        var m = Matrix3x2.CreateScale(destination.Width / region.Width, destination.Height / region.Height) *
                Matrix3x2.CreateTranslation(destination.X, destination.Y);
        DrawTransformed(region, m, color, depth);
    }

    /// <summary>Draws a region with an arbitrary local-to-world matrix (e.g. a scene node's global transform).</summary>
    public void DrawTransformed(TextureRegion region, in Matrix3x2 localToWorld, Color color, float depth = 0f)
    {
        ref var c = ref Push();
        c.Kind = DrawKind.Sprite;
        c.Texture = region.Texture;
        c.Source = region.Source;
        c.Transform = localToWorld * _transform;
        c.Color = color.Premultiplied();
        c.Depth = depth;
        Vector2 a = Vector2.Transform(Vector2.Zero, c.Transform), b = Vector2.Transform(new Vector2(region.Width, 0), c.Transform),
            d = Vector2.Transform(new Vector2(0, region.Height), c.Transform), e = Vector2.Transform(region.Size, c.Transform);
        SetYRange(ref c, MathF.Min(MathF.Min(a.Y, b.Y), MathF.Min(d.Y, e.Y)), MathF.Max(MathF.Max(a.Y, b.Y), MathF.Max(d.Y, e.Y)));
    }

    /// <summary>
    /// Draws a region stretched to an arbitrary quad defined by its top edge and height direction;
    /// used by 9-slice panels and trails.
    /// </summary>
    public void DrawStretched(TextureRegion region, Vector2 position, Vector2 size, Color color, float depth = 0f) =>
        Draw(region, new Rect(position, size), color, depth);

    /// <summary>Draws a 9-slice panel: corners keep their size, edges and centre stretch.</summary>
    public void DrawNineSlice(TextureRegion region, Rect dest, int border, Color color, float depth = 0f)
    {
        var s = region.Source;
        int b = border;
        float[] dx = [dest.X, dest.X + b, dest.Right - b, dest.Right];
        float[] dy = [dest.Y, dest.Y + b, dest.Bottom - b, dest.Bottom];
        int[] sx = [s.X, s.X + b, s.Right - b, s.Right];
        int[] sy = [s.Y, s.Y + b, s.Bottom - b, s.Bottom];
        for (int j = 0; j < 3; j++)
        for (int i = 0; i < 3; i++)
        {
            var src = new RectI(sx[i], sy[j], sx[i + 1] - sx[i], sy[j + 1] - sy[j]);
            var dst = new Rect(dx[i], dy[j], dx[i + 1] - dx[i], dy[j + 1] - dy[j]);
            if (!src.IsEmpty && !dst.IsEmpty) Draw(new TextureRegion(region.Texture, src), dst, color, depth);
        }
    }

    // ---------------------------------------------------------------- primitives

    public void FillRect(Rect rect, Color color, float depth = 0f) =>
        FillQuad(rect.Position, new Vector2(rect.Right, rect.Y), new Vector2(rect.Right, rect.Bottom), new Vector2(rect.X, rect.Bottom), color, depth);

    public void DrawRect(Rect rect, Color color, float thickness = 1f, float depth = 0f)
    {
        FillRect(new Rect(rect.X, rect.Y, rect.Width, thickness), color, depth);
        FillRect(new Rect(rect.X, rect.Bottom - thickness, rect.Width, thickness), color, depth);
        FillRect(new Rect(rect.X, rect.Y + thickness, thickness, rect.Height - thickness * 2), color, depth);
        FillRect(new Rect(rect.Right - thickness, rect.Y + thickness, thickness, rect.Height - thickness * 2), color, depth);
    }

    public void DrawLine(Vector2 a, Vector2 b, Color color, float thickness = 1f, float depth = 0f)
    {
        Vector2 d = b - a;
        float len = d.Length();
        if (len < 1e-5f) return;
        Vector2 n = new Vector2(-d.Y, d.X) / len * (thickness * 0.5f);
        FillQuad(a + n, b + n, b - n, a - n, color, depth);
    }

    public void FillTriangle(Vector2 a, Vector2 b, Vector2 c, Color color, float depth = 0f)
    {
        ref var cmd = ref Push();
        cmd.Kind = DrawKind.Convex; cmd.Color = color.Premultiplied(); cmd.Depth = depth; cmd.PointCount = 3;
        cmd.P0 = Vector2.Transform(a, _transform); cmd.P1 = Vector2.Transform(b, _transform); cmd.P2 = Vector2.Transform(c, _transform);
        SetYRange(ref cmd, MathF.Min(cmd.P0.Y, MathF.Min(cmd.P1.Y, cmd.P2.Y)), MathF.Max(cmd.P0.Y, MathF.Max(cmd.P1.Y, cmd.P2.Y)));
    }

    /// <summary>Fills a convex quad given in order around its perimeter.</summary>
    public void FillQuad(Vector2 a, Vector2 b, Vector2 c, Vector2 d, Color color, float depth = 0f)
    {
        ref var cmd = ref Push();
        cmd.Kind = DrawKind.Convex; cmd.Color = color.Premultiplied(); cmd.Depth = depth; cmd.PointCount = 4;
        cmd.P0 = Vector2.Transform(a, _transform); cmd.P1 = Vector2.Transform(b, _transform);
        cmd.P2 = Vector2.Transform(c, _transform); cmd.P3 = Vector2.Transform(d, _transform);
        SetYRange(ref cmd, MathF.Min(MathF.Min(cmd.P0.Y, cmd.P1.Y), MathF.Min(cmd.P2.Y, cmd.P3.Y)),
            MathF.Max(MathF.Max(cmd.P0.Y, cmd.P1.Y), MathF.Max(cmd.P2.Y, cmd.P3.Y)));
    }

    public void FillCircle(Vector2 center, float radius, Color color, float depth = 0f) =>
        CircleCore(center, radius, 0f, color, depth);

    public void DrawCircle(Vector2 center, float radius, Color color, float thickness = 1f, float depth = 0f) =>
        CircleCore(center, radius, MathF.Max(0.01f, radius - thickness), color, depth);

    private void CircleCore(Vector2 center, float radius, float inner, Color color, float depth)
    {
        // Circles stay circles only under uniform scale + translation; take the scale from the matrix.
        float scale = MathF.Sqrt(MathF.Abs(_transform.M11 * _transform.M22 - _transform.M12 * _transform.M21));
        ref var c = ref Push();
        c.Kind = DrawKind.Circle; c.Color = color.Premultiplied(); c.Depth = depth;
        c.P0 = Vector2.Transform(center, _transform); c.Radius = radius * scale; c.InnerRadius = inner * scale;
        SetYRange(ref c, c.P0.Y - c.Radius - 1, c.P0.Y + c.Radius + 1);
    }

    // ---------------------------------------------------------------- text

    public void DrawString(BitmapFont font, ReadOnlySpan<char> text, Vector2 position, Color color, float scale = 1f, float depth = 0f)
    {
        Vector2 pen = position;
        foreach (char ch in text)
        {
            if (ch == '\n') { pen = new Vector2(position.X, pen.Y + font.LineHeight * scale); continue; }
            if (ch != ' ' && font.TryGetGlyph(ch, out var src))
                Draw(new TextureRegion(font.Texture, src), pen, color, 0f, Vector2.Zero, new Vector2(scale), SpriteEffects.None, depth);
            pen.X += font.Advance * scale;
        }
    }

    /// <summary>Draws text with a 1px drop shadow, readable over any background.</summary>
    public void DrawStringShadowed(BitmapFont font, ReadOnlySpan<char> text, Vector2 position, Color color, float scale = 1f, Color? shadow = null)
    {
        DrawString(font, text, position + new Vector2(MathF.Max(1, scale), MathF.Max(1, scale)), shadow ?? new Color(0, 0, 0, 180), scale);
        DrawString(font, text, position, color, scale);
    }

    public void DrawString(ReadOnlySpan<char> text, Vector2 position, Color color, float scale = 1f) =>
        DrawString(BitmapFont.Default, text, position, color, scale);

    // ---------------------------------------------------------------- submit

    private void SetYRange(ref DrawCommand c, float minY, float maxY)
    {
        c.MinY = Math.Max(_scissor.Y, (int)MathF.Floor(minY));
        c.MaxY = Math.Min(_scissor.Bottom, (int)MathF.Ceiling(maxY));
        if (c.MaxY <= c.MinY) _count--; // fully outside: drop it
    }

    /// <summary>Rasterizes all queued draws into the target.</summary>
    public void End()
    {
        if (!_active) throw new InvalidOperationException("End called without Begin.");
        _active = false;
        var target = _target!;
        _target = null;
        LastCommandCount = _count;
        TotalCommands += _count;
        if (_count == 0) return;

        if (_sort == SpriteSortMode.BackToFront) _commands.AsSpan(0, _count).Sort(_backToFront);
        else if (_sort == SpriteSortMode.FrontToBack) _commands.AsSpan(0, _count).Sort(_frontToBack);

        var commands = new ReadOnlySpan<DrawCommand>(_commands, 0, _count);
        Observer?.OnBatch(target, _scissor, commands);
        if (Backend is { } backend && backend.Render(target, _scissor, commands))
        {
            target.MarkDirty();
            Array.Clear(_commands, 0, _count);
            return;
        }

        int height = _scissor.Height;
        int bands = Math.Clamp(Math.Min(Environment.ProcessorCount * 2, height / 24), 1, 64);
        if (bands == 1 || _count < ParallelThreshold)
        {
            RenderBand(target, _scissor);
        }
        else
        {
            // A cached work object instead of a capturing lambda: the per-frame dispatch allocates nothing.
            var work = _bandWork ??= new BandWork(this);
            work.Target = target; work.Scissor = _scissor; work.Bands = bands;
            Jobs.JobScheduler.Run(work, bands);
            work.Target = null;
        }
        target.MarkDirty();
        // Release texture references so a batch doesn't keep unloaded assets alive.
        Array.Clear(_commands, 0, _count);
    }

    private BandWork? _bandWork;

    private sealed class BandWork(SpriteBatch batch) : Jobs.ParallelWork
    {
        public Texture2D? Target;
        public RectI Scissor;
        public int Bands;

        public override void Execute(int i)
        {
            int h = Scissor.Height;
            int y0 = Scissor.Y + h * i / Bands, y1 = Scissor.Y + h * (i + 1) / Bands;
            batch.RenderBand(Target!, new RectI(Scissor.X, y0, Scissor.Width, y1 - y0));
        }
    }

    private void RenderBand(Texture2D target, RectI clip)
    {
        Span<Vector2> pts = stackalloc Vector2[4];
        for (int i = 0; i < _count; i++)
        {
            ref var c = ref _commands[i];
            if (c.MaxY <= clip.Y || c.MinY >= clip.Bottom) continue;
            switch (c.Kind)
            {
                case DrawKind.Sprite:
                    Rasterizer.DrawSprite(target, clip, c.Texture!, c.Source, c.Transform, c.Color, c.Blend);
                    break;
                case DrawKind.Convex:
                    pts[0] = c.P0; pts[1] = c.P1; pts[2] = c.P2; pts[3] = c.P3;
                    Rasterizer.FillConvex(target, clip, pts[..c.PointCount], c.Color, c.Blend);
                    break;
                case DrawKind.Circle:
                    Rasterizer.FillCircle(target, clip, c.P0, c.Radius, c.InnerRadius, c.Color, c.Blend);
                    break;
            }
        }
    }
}
