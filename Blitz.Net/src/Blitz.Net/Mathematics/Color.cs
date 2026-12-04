using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Blitz.Net.Mathematics;

/// <summary>
/// 8-bit RGBA color packed into one <see cref="uint"/> in memory order R, G, B, A
/// (little-endian: <c>R | G &lt;&lt; 8 | B &lt;&lt; 16 | A &lt;&lt; 24</c>). This is the layout of every
/// framebuffer and texture in Blitz.Net, so a <see cref="Color"/> can be stored straight into a pixel.
/// Colors are straight (not premultiplied) alpha; textures store premultiplied pixels.
/// </summary>
[StructLayout(LayoutKind.Sequential, Size = 4)]
public readonly struct Color : IEquatable<Color>
{
    public readonly uint Packed;

    public Color(uint packed) => Packed = packed;

    public Color(byte r, byte g, byte b, byte a = 255) => Packed = (uint)(r | g << 8 | b << 16 | a << 24);

    public Color(int r, int g, int b, int a = 255)
        : this((byte)Math.Clamp(r, 0, 255), (byte)Math.Clamp(g, 0, 255), (byte)Math.Clamp(b, 0, 255), (byte)Math.Clamp(a, 0, 255)) { }

    public Color(float r, float g, float b, float a = 1f)
        : this((int)(r * 255f + 0.5f), (int)(g * 255f + 0.5f), (int)(b * 255f + 0.5f), (int)(a * 255f + 0.5f)) { }

    public byte R => (byte)Packed;
    public byte G => (byte)(Packed >> 8);
    public byte B => (byte)(Packed >> 16);
    public byte A => (byte)(Packed >> 24);

    /// <summary>Parses <c>#RGB</c>, <c>#RRGGBB</c> or <c>#RRGGBBAA</c>.</summary>
    public static Color FromHex(string hex)
    {
        ReadOnlySpan<char> s = hex.AsSpan().TrimStart('#');
        static int H(char c) => c <= '9' ? c - '0' : (c | 0x20) - 'a' + 10;
        return s.Length switch
        {
            3 => new Color(H(s[0]) * 17, H(s[1]) * 17, H(s[2]) * 17),
            6 => new Color(H(s[0]) << 4 | H(s[1]), H(s[2]) << 4 | H(s[3]), H(s[4]) << 4 | H(s[5])),
            8 => new Color(H(s[0]) << 4 | H(s[1]), H(s[2]) << 4 | H(s[3]), H(s[4]) << 4 | H(s[5]), H(s[6]) << 4 | H(s[7])),
            _ => throw new FormatException($"Invalid color '{hex}'."),
        };
    }

    public static Color FromHsv(float h, float s, float v, float a = 1f)
    {
        h = (h % 360f + 360f) % 360f / 60f;
        int i = (int)h;
        float f = h - i, p = v * (1 - s), q = v * (1 - s * f), t = v * (1 - s * (1 - f));
        return i switch
        {
            0 => new Color(v, t, p, a),
            1 => new Color(q, v, p, a),
            2 => new Color(p, v, t, a),
            3 => new Color(p, q, v, a),
            4 => new Color(t, p, v, a),
            _ => new Color(v, p, q, a),
        };
    }

    public Color WithAlpha(byte a) => new((Packed & 0x00FFFFFFu) | (uint)a << 24);
    public Color WithAlpha(float a) => WithAlpha((byte)Math.Clamp((int)(a * 255f + 0.5f), 0, 255));

    /// <summary>Returns the premultiplied packed value (RGB scaled by alpha).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public uint Premultiplied()
    {
        uint a = A;
        if (a == 255) return Packed;
        uint r = (R * a + 127) / 255, g = (G * a + 127) / 255, b = (B * a + 127) / 255;
        return r | g << 8 | b << 16 | a << 24;
    }

    public static Color Lerp(Color a, Color b, float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return new Color(
            (int)(a.R + (b.R - a.R) * t + 0.5f), (int)(a.G + (b.G - a.G) * t + 0.5f),
            (int)(a.B + (b.B - a.B) * t + 0.5f), (int)(a.A + (b.A - a.A) * t + 0.5f));
    }

    public static Color operator *(Color c, float s) =>
        new((int)(c.R * s), (int)(c.G * s), (int)(c.B * s), c.A);

    public static Color operator *(Color a, Color b) =>
        new((byte)(a.R * b.R / 255), (byte)(a.G * b.G / 255), (byte)(a.B * b.B / 255), (byte)(a.A * b.A / 255));

    public bool Equals(Color other) => Packed == other.Packed;
    public override bool Equals(object? obj) => obj is Color c && Equals(c);
    public override int GetHashCode() => (int)Packed;
    public static bool operator ==(Color a, Color b) => a.Packed == b.Packed;
    public static bool operator !=(Color a, Color b) => a.Packed != b.Packed;
    public override string ToString() => $"#{R:X2}{G:X2}{B:X2}{A:X2}";

    public static readonly Color Transparent = new(0u);
    public static readonly Color White = new(255, 255, 255);
    public static readonly Color Black = new(0, 0, 0);
    public static readonly Color Red = new(230, 57, 70);
    public static readonly Color Green = new(46, 196, 113);
    public static readonly Color Blue = new(52, 120, 246);
    public static readonly Color Yellow = new(255, 209, 64);
    public static readonly Color Orange = new(255, 140, 50);
    public static readonly Color Purple = new(155, 89, 240);
    public static readonly Color Cyan = new(64, 224, 230);
    public static readonly Color Gray = new(128, 128, 128);
    public static readonly Color DarkGray = new(40, 42, 54);
    public static readonly Color CornflowerBlue = new(100, 149, 237);
    /// <summary>The Blitz.Net brand accent.</summary>
    public static readonly Color Blitz = new(255, 196, 0);
}
