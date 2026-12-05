using Blitz.Net.Mathematics;

namespace Blitz.Net.Graphics.PostProcessing;

/// <summary>A full-screen effect applied to a finished frame.</summary>
public interface IPostEffect
{
    bool Enabled { get; set; }
    void Apply(Texture2D frame);
}

/// <summary>Runs a chain of <see cref="IPostEffect"/>s in order.</summary>
public sealed class PostProcessor
{
    public List<IPostEffect> Effects { get; } = [];

    public T Add<T>(T effect) where T : IPostEffect { Effects.Add(effect); return effect; }

    /// <summary>
    /// Optional renderer for the effect chain (for example the GPU post effects of Blitz.Net.Gpu). When it
    /// returns false, or is null, every effect runs on the CPU.
    /// </summary>
    public IPostProcessBackend? Backend { get; set; }

    public void Apply(Texture2D frame)
    {
        if (Backend is { } backend && backend.Apply(this, frame)) { frame.MarkDirty(); return; }
        foreach (var e in Effects) if (e.Enabled) e.Apply(frame);
        frame.MarkDirty();
    }
}

/// <summary>
/// Runs a <see cref="PostProcessor"/>'s chain somewhere other than the CPU (see <see cref="PostProcessor.Backend"/>).
/// Implementations may hand effects they do not know back to <see cref="IPostEffect.Apply"/>.
/// </summary>
public interface IPostProcessBackend
{
    /// <summary>Applies every enabled effect, in order. Return false to let the CPU run the whole chain.</summary>
    bool Apply(PostProcessor processor, Texture2D frame);
}

/// <summary>
/// Bloom: extracts pixels brighter than <see cref="Threshold"/> at quarter resolution, blurs them with a
/// separable box blur run <see cref="Passes"/> times (approximating a Gaussian), and adds them back.
/// </summary>
public sealed class BloomEffect : IPostEffect
{
    public bool Enabled { get; set; } = true;
    public float Threshold { get; set; } = 0.7f;
    public float Intensity { get; set; } = 0.9f;
    public int Radius { get; set; } = 4;
    public int Passes { get; set; } = 2;

    private float[] _a = [], _b = [];

    public void Apply(Texture2D frame)
    {
        const int ds = 4;
        int w = frame.Width / ds, h = frame.Height / ds;
        if (w < 2 || h < 2) return;
        int n = w * h * 3;
        if (_a.Length != n) { _a = new float[n]; _b = new float[n]; }
        float thr = Threshold * 255f;

        // Downsample + bright pass.
        Jobs.JobScheduler.For(0, h, y =>
        {
            for (int x = 0; x < w; x++)
            {
                float r = 0, g = 0, b = 0;
                for (int sy = 0; sy < ds; sy++)
                for (int sx = 0; sx < ds; sx++)
                {
                    uint p = frame.Pixels[(y * ds + sy) * frame.Width + x * ds + sx];
                    r += p & 0xFF; g += (p >> 8) & 0xFF; b += (p >> 16) & 0xFF;
                }
                r /= ds * ds; g /= ds * ds; b /= ds * ds;
                float lum = r * 0.2126f + g * 0.7152f + b * 0.0722f;
                float k = lum > thr ? (lum - thr) / MathF.Max(1f, 255f - thr) : 0f;
                int o = (y * w + x) * 3;
                _a[o] = r * k; _a[o + 1] = g * k; _a[o + 2] = b * k;
            }
        });

        for (int p = 0; p < Passes; p++)
        {
            BoxBlur(_a, _b, w, h, Radius, horizontal: true);
            BoxBlur(_b, _a, w, h, Radius, horizontal: false);
        }

        float intensity = Intensity;
        var a = _a;
        Jobs.JobScheduler.For(0, frame.Height, y =>
        {
            var row = frame.GetRow(y);
            float fy = Math.Min(y / (float)ds, h - 1.001f);
            int by = (int)fy; float ty = fy - by; int by1 = Math.Min(by + 1, h - 1);
            for (int x = 0; x < frame.Width; x++)
            {
                float fx = Math.Min(x / (float)ds, w - 1.001f);
                int bx = (int)fx; float tx = fx - bx; int bx1 = Math.Min(bx + 1, w - 1);
                int i00 = (by * w + bx) * 3, i10 = (by * w + bx1) * 3, i01 = (by1 * w + bx) * 3, i11 = (by1 * w + bx1) * 3;
                float w00 = (1 - tx) * (1 - ty), w10 = tx * (1 - ty), w01 = (1 - tx) * ty, w11 = tx * ty;
                float br = (a[i00] * w00 + a[i10] * w10 + a[i01] * w01 + a[i11] * w11) * intensity;
                float bg = (a[i00 + 1] * w00 + a[i10 + 1] * w10 + a[i01 + 1] * w01 + a[i11 + 1] * w11) * intensity;
                float bb = (a[i00 + 2] * w00 + a[i10 + 2] * w10 + a[i01 + 2] * w01 + a[i11 + 2] * w11) * intensity;
                if (br + bg + bb < 0.5f) continue;
                uint px = row[x];
                uint r = (uint)MathF.Min(255f, (px & 0xFF) + br);
                uint g = (uint)MathF.Min(255f, ((px >> 8) & 0xFF) + bg);
                uint b = (uint)MathF.Min(255f, ((px >> 16) & 0xFF) + bb);
                row[x] = r | g << 8 | b << 16 | (px & 0xFF000000u);
            }
        });
    }

    private static void BoxBlur(float[] src, float[] dst, int w, int h, int radius, bool horizontal)
    {
        int lines = horizontal ? h : w, len = horizontal ? w : h;
        float norm = 1f / (radius * 2 + 1);
        Jobs.JobScheduler.For(0, lines, line =>
        {
            for (int c = 0; c < 3; c++)
            {
                float acc = 0;
                for (int i = -radius; i <= radius; i++) acc += src[Idx(line, Math.Clamp(i, 0, len - 1), c)];
                for (int i = 0; i < len; i++)
                {
                    dst[Idx(line, i, c)] = acc * norm;
                    acc += src[Idx(line, Math.Min(i + radius + 1, len - 1), c)] - src[Idx(line, Math.Max(i - radius, 0), c)];
                }
            }
        });
        int Idx(int line, int i, int c) => (horizontal ? line * w + i : i * w + line) * 3 + c;
    }
}

/// <summary>Darkens the frame towards its corners.</summary>
public sealed class VignetteEffect : IPostEffect
{
    public bool Enabled { get; set; } = true;
    public float Strength { get; set; } = 0.45f;
    /// <summary>Normalised radius (0..1.5) where darkening starts.</summary>
    public float Radius { get; set; } = 0.75f;

    private byte[] _lut = [];
    private int _w, _h;
    private float _s, _r;

    public void Apply(Texture2D frame)
    {
        int w = frame.Width, h = frame.Height;
        if (_w != w || _h != h || _s != Strength || _r != Radius) BuildMask(w, h);
        Jobs.JobScheduler.For(0, h, y =>
        {
            var row = frame.GetRow(y);
            for (int x = 0; x < w; x++)
            {
                uint s = _lut[y * w + x];
                if (s != 255) row[x] = Px.Scale(row[x], s) | (row[x] & 0xFF000000u);
            }
        });
    }

    private void BuildMask(int w, int h)
    {
        _w = w; _h = h; _s = Strength; _r = Radius;
        _lut = new byte[w * h];
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            float dx = (x / (float)w - 0.5f) * 2f, dy = (y / (float)h - 0.5f) * 2f;
            float d = MathF.Sqrt(dx * dx + dy * dy) / 1.4142f;
            float k = Math.Clamp((d - Radius * 0.7071f) / (1f - Radius * 0.7071f), 0f, 1f);
            _lut[y * w + x] = (byte)(255 * (1f - Strength * k * k));
        }
    }
}

/// <summary>Brightness, contrast, saturation and tint grading via a per-channel lookup table.</summary>
public sealed class ColorGradeEffect : IPostEffect
{
    public bool Enabled { get; set; } = true;
    public float Brightness { get; set; }
    public float Contrast { get; set; } = 1f;
    public float Saturation { get; set; } = 1f;
    public Color Tint { get; set; } = Color.White;

    public void Apply(Texture2D frame)
    {
        Span<byte> lut = stackalloc byte[256];
        for (int i = 0; i < 256; i++)
            lut[i] = (byte)Math.Clamp((int)(((i / 255f - 0.5f) * Contrast + 0.5f + Brightness) * 255f), 0, 255);
        byte[] l = lut.ToArray();
        float sat = Saturation, tr = Tint.R / 255f, tg = Tint.G / 255f, tb = Tint.B / 255f;
        Jobs.JobScheduler.For(0, frame.Height, y =>
        {
            var row = frame.GetRow(y);
            for (int x = 0; x < row.Length; x++)
            {
                uint p = row[x];
                float r = l[p & 0xFF], g = l[(p >> 8) & 0xFF], b = l[(p >> 16) & 0xFF];
                if (sat != 1f)
                {
                    float lum = r * 0.299f + g * 0.587f + b * 0.114f;
                    r = lum + (r - lum) * sat; g = lum + (g - lum) * sat; b = lum + (b - lum) * sat;
                }
                row[x] = (uint)Math.Clamp(r * tr, 0, 255) | (uint)Math.Clamp(g * tg, 0, 255) << 8 |
                         (uint)Math.Clamp(b * tb, 0, 255) << 16 | (p & 0xFF000000u);
            }
        });
    }
}

/// <summary>Retro CRT look: darkened scanlines.</summary>
public sealed class ScanlineEffect : IPostEffect
{
    public bool Enabled { get; set; } = true;
    public float Strength { get; set; } = 0.25f;

    public void Apply(Texture2D frame)
    {
        uint s = (uint)(255 * (1 - Strength));
        for (int y = 1; y < frame.Height; y += 2)
        {
            var row = frame.GetRow(y);
            for (int x = 0; x < row.Length; x++) row[x] = Px.Scale(row[x], s) | (row[x] & 0xFF000000u);
        }
    }
}
