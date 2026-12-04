namespace Blitz.Net.Audio;

/// <summary>In-place iterative radix-2 complex FFT. Small and dependency free; good enough for visualisers.</summary>
public static class Fft
{
    /// <summary>
    /// Forward FFT of (<paramref name="real"/>, <paramref name="imag"/>) in place. Length must be a power of two.
    /// </summary>
    public static void Forward(Span<float> real, Span<float> imag)
    {
        int n = real.Length;
        if (n != imag.Length) throw new ArgumentException("real and imag must have the same length.");
        if (n < 2 || (n & (n - 1)) != 0) throw new ArgumentException("Length must be a power of two >= 2.");

        // Bit reversal permutation.
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j)
            {
                (real[i], real[j]) = (real[j], real[i]);
                (imag[i], imag[j]) = (imag[j], imag[i]);
            }
        }
        for (int len = 2; len <= n; len <<= 1)
        {
            double ang = -2 * Math.PI / len;
            float wr = (float)Math.Cos(ang), wi = (float)Math.Sin(ang);
            int half = len >> 1;
            for (int i = 0; i < n; i += len)
            {
                float cr = 1, ci = 0;
                for (int k = 0; k < half; k++)
                {
                    int a = i + k, b = a + half;
                    float tr = real[b] * cr - imag[b] * ci;
                    float ti = real[b] * ci + imag[b] * cr;
                    real[b] = real[a] - tr; imag[b] = imag[a] - ti;
                    real[a] += tr; imag[a] += ti;
                    float ncr = cr * wr - ci * wi;
                    ci = cr * wi + ci * wr;
                    cr = ncr;
                }
            }
        }
    }
}

/// <summary>
/// Preallocated spectrum analyser: Hann-windowed FFT of the latest scope samples, producing magnitude bins and
/// log-spaced bands for bar displays. Call from the game/UI thread; never allocates after construction.
/// </summary>
public sealed class SpectrumAnalyzer
{
    private readonly float[] _re, _im, _window, _mag;

    /// <summary>Creates an analyser with an FFT of <paramref name="size"/> points (power of two).</summary>
    public SpectrumAnalyzer(int size = 1024)
    {
        if (size < 16 || (size & (size - 1)) != 0) throw new ArgumentException("Size must be a power of two >= 16.", nameof(size));
        Size = size;
        _re = new float[size]; _im = new float[size]; _window = new float[size]; _mag = new float[size / 2];
        for (int i = 0; i < size; i++) _window[i] = 0.5f - 0.5f * MathF.Cos(2 * MathF.PI * i / (size - 1));
    }

    /// <summary>FFT size.</summary>
    public int Size { get; }

    /// <summary>Linear magnitudes (0..~1 for a full-scale sine) of the last analysis, Size/2 bins.</summary>
    public ReadOnlySpan<float> Magnitudes => _mag;

    /// <summary>Frequency of bin <paramref name="bin"/> at <paramref name="sampleRate"/>.</summary>
    public float BinFrequency(int bin, int sampleRate) => bin * (float)sampleRate / Size;

    /// <summary>Analyses the latest samples from a scope.</summary>
    public ReadOnlySpan<float> Analyze(AudioScope scope)
    {
        scope.CopyLatest(_re);
        return AnalyzeLoaded();
    }

    /// <summary>Analyses the first Size samples of <paramref name="samples"/> (zero padded if shorter).</summary>
    public ReadOnlySpan<float> Analyze(ReadOnlySpan<float> samples)
    {
        int n = Math.Min(samples.Length, Size);
        samples[..n].CopyTo(_re);
        _re.AsSpan(n).Clear();
        return AnalyzeLoaded();
    }

    private ReadOnlySpan<float> AnalyzeLoaded()
    {
        for (int i = 0; i < Size; i++) { _re[i] *= _window[i]; _im[i] = 0; }
        Fft.Forward(_re, _im);
        // Hann window coherent gain is 0.5, and a real sine splits its energy across +/- bins: scale by 4/N.
        float scale = 4f / Size;
        for (int i = 0; i < _mag.Length; i++) _mag[i] = MathF.Sqrt(_re[i] * _re[i] + _im[i] * _im[i]) * scale;
        return _mag;
    }

    /// <summary>
    /// Groups the last magnitudes into <c>bands.Length</c> logarithmically spaced bands between
    /// <paramref name="minHz"/> and <paramref name="maxHz"/> (max magnitude per band) — ideal for bar visualisers.
    /// </summary>
    public void GetBands(Span<float> bands, int sampleRate, float minHz = 40f, float maxHz = 16000f)
    {
        if (bands.Length == 0) return;
        float logMin = MathF.Log(minHz), logMax = MathF.Log(MathF.Min(maxHz, sampleRate / 2f));
        for (int b = 0; b < bands.Length; b++)
        {
            float f0 = MathF.Exp(logMin + (logMax - logMin) * b / bands.Length);
            float f1 = MathF.Exp(logMin + (logMax - logMin) * (b + 1) / bands.Length);
            int i0 = Math.Clamp((int)(f0 * Size / sampleRate), 0, _mag.Length - 1);
            int i1 = Math.Clamp((int)MathF.Ceiling(f1 * Size / sampleRate), i0 + 1, _mag.Length);
            float m = 0;
            for (int i = i0; i < i1; i++) m = MathF.Max(m, _mag[i]);
            bands[b] = m;
        }
    }
}
