using Blitz.Net.Graphics;

namespace Blitz.Net.Importers.Tests;

internal static class TestAssets
{
    public static string Dir => Path.Combine(AppContext.BaseDirectory, "Assets");
    public static string Get(string file) => System.IO.Path.Combine(Dir, file).Replace('\\', '/');

    public static byte[] Png(Texture2D tex)
    {
        using var ms = new MemoryStream();
        tex.SavePng(ms);
        return ms.ToArray();
    }

    public static int Alpha(Texture2D t, int x, int y) => (int)(t.Pixels[y * t.Width + x] >> 24);
    public static int Alpha(TextureRegion r, int x, int y) => Alpha(r.Texture, r.Source.X + x, r.Source.Y + y);
    public static uint Pixel(TextureRegion r, int x, int y) => r.Texture.Pixels[(r.Source.Y + y) * r.Texture.Width + r.Source.X + x];
}
