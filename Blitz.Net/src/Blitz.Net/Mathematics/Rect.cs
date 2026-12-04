using System.Numerics;

namespace Blitz.Net.Mathematics;

/// <summary>Axis-aligned float rectangle (top-left origin, Y grows downward).</summary>
public struct Rect : IEquatable<Rect>
{
    public float X, Y, Width, Height;

    public Rect(float x, float y, float width, float height) { X = x; Y = y; Width = width; Height = height; }
    public Rect(Vector2 position, Vector2 size) : this(position.X, position.Y, size.X, size.Y) { }

    public readonly float Left => X;
    public readonly float Top => Y;
    public readonly float Right => X + Width;
    public readonly float Bottom => Y + Height;
    public readonly Vector2 Position => new(X, Y);
    public readonly Vector2 Size => new(Width, Height);
    public readonly Vector2 Center => new(X + Width * 0.5f, Y + Height * 0.5f);
    public readonly bool IsEmpty => Width <= 0 || Height <= 0;

    public static Rect FromCenter(Vector2 center, Vector2 size) => new(center - size * 0.5f, size);
    public static Rect FromMinMax(Vector2 min, Vector2 max) => new(min.X, min.Y, max.X - min.X, max.Y - min.Y);

    public readonly bool Contains(Vector2 p) => p.X >= X && p.Y >= Y && p.X < Right && p.Y < Bottom;
    public readonly bool Intersects(in Rect o) => X < o.Right && o.X < Right && Y < o.Bottom && o.Y < Bottom;

    public static Rect Intersect(in Rect a, in Rect b)
    {
        float x = MathF.Max(a.X, b.X), y = MathF.Max(a.Y, b.Y);
        float r = MathF.Min(a.Right, b.Right), btm = MathF.Min(a.Bottom, b.Bottom);
        return r <= x || btm <= y ? default : new Rect(x, y, r - x, btm - y);
    }

    public static Rect Union(in Rect a, in Rect b)
    {
        float x = MathF.Min(a.X, b.X), y = MathF.Min(a.Y, b.Y);
        return new Rect(x, y, MathF.Max(a.Right, b.Right) - x, MathF.Max(a.Bottom, b.Bottom) - y);
    }

    public readonly Rect Inflate(float amount) => new(X - amount, Y - amount, Width + amount * 2, Height + amount * 2);
    public readonly Rect Offset(Vector2 d) => new(X + d.X, Y + d.Y, Width, Height);

    public readonly bool Equals(Rect o) => X == o.X && Y == o.Y && Width == o.Width && Height == o.Height;
    public override readonly bool Equals(object? obj) => obj is Rect r && Equals(r);
    public override readonly int GetHashCode() => HashCode.Combine(X, Y, Width, Height);
    public static bool operator ==(Rect a, Rect b) => a.Equals(b);
    public static bool operator !=(Rect a, Rect b) => !a.Equals(b);
    public override readonly string ToString() => $"({X}, {Y}, {Width}x{Height})";
}

/// <summary>Axis-aligned integer rectangle, used for pixel regions such as atlas frames.</summary>
public struct RectI : IEquatable<RectI>
{
    public int X, Y, Width, Height;

    public RectI(int x, int y, int width, int height) { X = x; Y = y; Width = width; Height = height; }

    public readonly int Right => X + Width;
    public readonly int Bottom => Y + Height;
    public readonly bool IsEmpty => Width <= 0 || Height <= 0;
    public readonly bool Contains(int x, int y) => x >= X && y >= Y && x < Right && y < Bottom;
    public readonly bool Intersects(in RectI o) => X < o.Right && o.X < Right && Y < o.Bottom && o.Y < Bottom;

    public static RectI Intersect(in RectI a, in RectI b)
    {
        int x = Math.Max(a.X, b.X), y = Math.Max(a.Y, b.Y);
        int r = Math.Min(a.Right, b.Right), btm = Math.Min(a.Bottom, b.Bottom);
        return r <= x || btm <= y ? default : new RectI(x, y, r - x, btm - y);
    }

    public static implicit operator Rect(RectI r) => new(r.X, r.Y, r.Width, r.Height);

    public readonly bool Equals(RectI o) => X == o.X && Y == o.Y && Width == o.Width && Height == o.Height;
    public override readonly bool Equals(object? obj) => obj is RectI r && Equals(r);
    public override readonly int GetHashCode() => HashCode.Combine(X, Y, Width, Height);
    public static bool operator ==(RectI a, RectI b) => a.Equals(b);
    public static bool operator !=(RectI a, RectI b) => !a.Equals(b);
    public override readonly string ToString() => $"({X}, {Y}, {Width}x{Height})";
}
