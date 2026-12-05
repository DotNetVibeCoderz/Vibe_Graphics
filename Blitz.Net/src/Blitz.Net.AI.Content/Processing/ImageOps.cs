using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;

namespace Blitz.Net.AI.Content;

/// <summary>Where content sits when an image is padded to a larger canvas.</summary>
public enum CanvasAnchor : byte
{
    Center,
    /// <summary>Centred horizontally, resting on the bottom edge: keeps feet on one baseline across frames.</summary>
    BottomCenter,
    TopLeft,
}

/// <summary>Cropping, padding and resampling.</summary>
public static class ImageOps
{
    /// <summary>Bounds of the pixels with alpha above <paramref name="threshold"/>; empty when nothing is opaque.</summary>
    public static RectI OpaqueBounds(Texture2D image, byte threshold = 8) => OpaqueBounds(image, image.Bounds, threshold);

    /// <summary>Bounds of the opaque pixels inside <paramref name="area"/>.</summary>
    public static RectI OpaqueBounds(Texture2D image, RectI area, byte threshold = 8)
    {
        area = RectI.Intersect(area, image.Bounds);
        int x0 = int.MaxValue, y0 = int.MaxValue, x1 = -1, y1 = -1;
        for (int y = area.Y; y < area.Bottom; y++)
        for (int x = area.X; x < area.Right; x++)
        {
            if ((image.Pixels[y * image.Width + x] >> 24) <= threshold) continue;
            if (x < x0) x0 = x; if (x > x1) x1 = x;
            if (y < y0) y0 = y; if (y > y1) y1 = y;
        }
        return x1 < 0 ? default : new RectI(x0, y0, x1 - x0 + 1, y1 - y0 + 1);
    }

    /// <summary>Crops to the opaque content, then adds <paramref name="padding"/> transparent pixels on every side.</summary>
    public static Texture2D AutoCrop(Texture2D image, int padding = 0, byte threshold = 8)
    {
        var b = OpaqueBounds(image, threshold);
        if (b.IsEmpty) return new Texture2D(Math.Max(1, padding * 2), Math.Max(1, padding * 2));
        var cropped = image.Crop(b);
        return padding > 0 ? Pad(cropped, padding) : cropped;
    }

    /// <summary>Adds transparent borders.</summary>
    public static Texture2D Pad(Texture2D image, int left, int top, int right, int bottom)
    {
        var t = new Texture2D(image.Width + left + right, image.Height + top + bottom);
        t.Blit(image, left, top);
        return t;
    }

    public static Texture2D Pad(Texture2D image, int all) => Pad(image, all, all, all, all);

    /// <summary>Places the image on a <paramref name="width"/>×<paramref name="height"/> transparent canvas (cropping if larger).</summary>
    public static Texture2D PadTo(Texture2D image, int width, int height, CanvasAnchor anchor = CanvasAnchor.Center, int bottomMargin = 0)
    {
        var t = new Texture2D(width, height);
        int x = anchor == CanvasAnchor.TopLeft ? 0 : (width - image.Width) / 2;
        int y = anchor switch
        {
            CanvasAnchor.TopLeft => 0,
            CanvasAnchor.BottomCenter => height - image.Height - bottomMargin,
            _ => (height - image.Height) / 2,
        };
        t.Blit(image, x, y);
        return t;
    }

    /// <summary>Nearest-neighbour resize (upscaling pixel art, or a crude downscale).</summary>
    public static Texture2D ResizeNearest(Texture2D image, int width, int height)
    {
        var t = new Texture2D(width, height);
        for (int y = 0; y < height; y++)
        {
            int sy = Math.Min(image.Height - 1, (int)((y + 0.5f) * image.Height / height));
            for (int x = 0; x < width; x++)
                t.Pixels[y * width + x] = image.Pixels[sy * image.Width + Math.Min(image.Width - 1, (int)((x + 0.5f) * image.Width / width))];
        }
        return t;
    }

    /// <summary>
    /// Area-averaging (box) resize in premultiplied space, the correct filter for shrinking: every source pixel
    /// contributes by the fraction of it each destination pixel covers, so no detail is skipped and edges do not
    /// darken. Upscaling falls back to nearest.
    /// </summary>
    public static Texture2D ResizeBox(Texture2D image, int width, int height)
    {
        if (width >= image.Width && height >= image.Height) return ResizeNearest(image, width, height);
        var t = new Texture2D(width, height);
        double sx = (double)image.Width / width, sy = (double)image.Height / height;
        for (int y = 0; y < height; y++)
        {
            double fy0 = y * sy, fy1 = (y + 1) * sy;
            for (int x = 0; x < width; x++)
            {
                double fx0 = x * sx, fx1 = (x + 1) * sx;
                double r = 0, g = 0, b = 0, a = 0, total = 0;
                for (int py = (int)fy0; py < Math.Min(image.Height, (int)Math.Ceiling(fy1)); py++)
                {
                    double wy = Math.Min(py + 1, fy1) - Math.Max(py, fy0);
                    if (wy <= 0) continue;
                    for (int px = (int)fx0; px < Math.Min(image.Width, (int)Math.Ceiling(fx1)); px++)
                    {
                        double wx = Math.Min(px + 1, fx1) - Math.Max(px, fx0);
                        if (wx <= 0) continue;
                        double wgt = wx * wy;
                        uint p = image.Pixels[py * image.Width + px];
                        r += (p & 0xFF) * wgt; g += ((p >> 8) & 0xFF) * wgt; b += ((p >> 16) & 0xFF) * wgt; a += (p >> 24) * wgt;
                        total += wgt;
                    }
                }
                if (total <= 0) continue;
                uint ia = (uint)Math.Round(a / total), ir = Math.Min(ia, (uint)Math.Round(r / total)), ig = Math.Min(ia, (uint)Math.Round(g / total)), ib = Math.Min(ia, (uint)Math.Round(b / total));
                t.Pixels[y * width + x] = ir | ig << 8 | ib << 16 | ia << 24;
            }
        }
        return t;
    }

    /// <summary>The largest size with the image's aspect ratio that fits inside <paramref name="maxWidth"/>×<paramref name="maxHeight"/>.</summary>
    public static (int Width, int Height) FitSize(int width, int height, int maxWidth, int maxHeight)
    {
        double k = Math.Min((double)maxWidth / width, (double)maxHeight / height);
        return (Math.Max(1, (int)Math.Round(width * k)), Math.Max(1, (int)Math.Round(height * k)));
    }
}
