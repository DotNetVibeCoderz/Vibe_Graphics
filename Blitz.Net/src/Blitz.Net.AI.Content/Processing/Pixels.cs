using System.Runtime.CompilerServices;
using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;

namespace Blitz.Net.AI.Content;

/// <summary>Small helpers for premultiplied <see cref="Texture2D"/> pixels shared by the processing steps.</summary>
internal static class Pixels
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte Alpha(uint p) => (byte)(p >> 24);

    /// <summary>Straight (un-premultiplied) color of a premultiplied pixel.</summary>
    public static Color Straight(uint p)
    {
        uint a = p >> 24;
        if (a == 255) return new Color(p);
        if (a == 0) return Color.Transparent;
        return new Color((byte)Math.Min(255, ((p & 0xFF) * 255 + a / 2) / a), (byte)Math.Min(255, (((p >> 8) & 0xFF) * 255 + a / 2) / a),
                         (byte)Math.Min(255, (((p >> 16) & 0xFF) * 255 + a / 2) / a), (byte)a);
    }

    /// <summary>Premultiplied pixel from straight RGB and alpha.</summary>
    public static uint Premul(int r, int g, int b, int a) => new Color((byte)Math.Clamp(r, 0, 255), (byte)Math.Clamp(g, 0, 255), (byte)Math.Clamp(b, 0, 255), (byte)Math.Clamp(a, 0, 255)).Premultiplied();

    /// <summary>Euclidean RGB distance normalised to [0,1].</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Distance(Color a, Color b)
    {
        int dr = a.R - b.R, dg = a.G - b.G, db = a.B - b.B;
        return MathF.Sqrt(dr * dr + dg * dg + db * db) * (1f / 441.673f);
    }

    /// <summary>Perceptually weighted squared distance (cheap "redmean"-style weights) for palette matching.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int WeightedDistance(int r1, int g1, int b1, int r2, int g2, int b2)
    {
        int rm = (r1 + r2) >> 1;
        int dr = r1 - r2, dg = g1 - g2, db = b1 - b2;
        return (((512 + rm) * dr * dr) >> 8) + 4 * dg * dg + (((767 - rm) * db * db) >> 8);
    }

    public static bool HasTransparency(Texture2D t, byte threshold = 250)
    {
        foreach (var p in t.Pixels) if ((p >> 24) < threshold) return true;
        return false;
    }
}
