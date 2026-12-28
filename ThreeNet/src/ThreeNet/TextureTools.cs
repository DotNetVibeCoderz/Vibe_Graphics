namespace ThreeNet;

/// <summary>
/// Helpers for preparing real-world photo textures and PBR maps: making photos
/// seamless/tileable, removing baked shadows (delighting), converting height
/// maps to tangent-space normal maps, and packing separate grayscale roughness /
/// metallic / occlusion textures into a single glTF-layout PBR texture.
/// </summary>
public static class TextureTools
{
    /// <summary>
    /// Converts an RGBA8 photo texture into a seamless, tileable texture by
    /// blending it with a half-period shifted copy across a smooth border margin.
    /// </summary>
    public static byte[] MakeSeamless(
        ReadOnlySpan<byte> rgba,
        int width,
        int height,
        float blendFraction = 0.25f)
    {
        ValidateRgba(rgba, width, height);
        float margin = Math.Clamp(blendFraction, 0.05f, 0.5f);
        byte[] output = new byte[width * height * 4];
        int halfW = width / 2;
        int halfH = height / 2;

        for (int y = 0; y < height; y++)
        {
            float vy = (y + 0.5f) / height;
            float wy = EdgeWeight(vy, margin);
            int sy = (y + halfH) % height;

            for (int x = 0; x < width; x++)
            {
                float vx = (x + 0.5f) / width;
                float wx = EdgeWeight(vx, margin);
                int sx = (x + halfW) % width;

                // Weight is 1 in the interior and falls smoothly to 0 along the borders
                // where the shifted copy sits cleanly in its interior.
                float w = wx * wy;
                int dst = ((y * width) + x) * 4;
                int shifted = ((sy * width) + sx) * 4;

                for (int c = 0; c < 4; c++)
                {
                    float a = rgba[dst + c];
                    float b = rgba[shifted + c];
                    output[dst + c] = (byte)Math.Clamp((int)MathF.Round((a * w) + (b * (1f - w))), 0, 255);
                }
            }
        }

        return output;
    }

    /// <summary>
    /// Reduces uneven baked shadows and directional highlights in a photo texture
    /// (delighting) by equalising low-frequency luminance variations while
    /// preserving local albedo hue and fine surface detail.
    /// </summary>
    public static byte[] Delight(
        ReadOnlySpan<byte> rgba,
        int width,
        int height,
        int radius = 16,
        float strength = 0.85f)
    {
        ValidateRgba(rgba, width, height);
        radius = Math.Clamp(radius, 1, Math.Max(1, Math.Min(width, height) / 2));
        strength = Math.Clamp(strength, 0f, 1f);

        int count = width * height;
        float[] luma = new float[count];
        double meanLuma = 0.0;
        for (int i = 0; i < count; i++)
        {
            int p = i * 4;
            float r = MathHelpers.SrgbToLinear(rgba[p] / 255f);
            float g = MathHelpers.SrgbToLinear(rgba[p + 1] / 255f);
            float b = MathHelpers.SrgbToLinear(rgba[p + 2] / 255f);
            float y = (0.2126f * r) + (0.7152f * g) + (0.0722f * b);
            luma[i] = y;
            meanLuma += y;
        }

        float targetLuma = Math.Max((float)(meanLuma / Math.Max(1, count)), 1e-4f);

        // Two-pass separable box blur extracts the low-frequency illumination field.
        float[] temp = new float[count];
        float[] lowFreq = new float[count];
        BoxBlurHorizontal(luma, temp, width, height, radius);
        BoxBlurVertical(temp, lowFreq, width, height, radius);

        byte[] output = new byte[count * 4];
        for (int i = 0; i < count; i++)
        {
            int p = i * 4;
            float local = Math.Max(lowFreq[i], 1e-4f);
            float gain = Math.Clamp(targetLuma / local, 0.1f, 16.0f);
            float factor = 1f + ((gain - 1f) * strength);

            float r = MathHelpers.SrgbToLinear(rgba[p] / 255f) * factor;
            float g = MathHelpers.SrgbToLinear(rgba[p + 1] / 255f) * factor;
            float b = MathHelpers.SrgbToLinear(rgba[p + 2] / 255f) * factor;

            output[p] = LinearToSrgbByte(r);
            output[p + 1] = LinearToSrgbByte(g);
            output[p + 2] = LinearToSrgbByte(b);
            output[p + 3] = rgba[p + 3];
        }

        return output;
    }

    /// <summary>
    /// Generates a tangent-space normal map (<see cref="TextureFormat.Rgba8Unorm"/>)
    /// from an RGBA8 height map (red channel) using a tileable Sobel filter.
    /// </summary>
    public static byte[] HeightToNormal(
        ReadOnlySpan<byte> heightRgba,
        int width,
        int height,
        float strength = 2f)
    {
        ValidateRgba(heightRgba, width, height);
        byte[] output = new byte[width * height * 4];

        static float Sample(ReadOnlySpan<byte> src, int w, int h, int x, int y)
        {
            int wx = ((x % w) + w) % w;
            int wy = ((y % h) + h) % h;
            return src[(((wy * w) + wx) * 4)] / 255f;
        }

        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                float tl = Sample(heightRgba, width, height, x - 1, y - 1);
                float t = Sample(heightRgba, width, height, x, y - 1);
                float tr = Sample(heightRgba, width, height, x + 1, y - 1);
                float l = Sample(heightRgba, width, height, x - 1, y);
                float r = Sample(heightRgba, width, height, x + 1, y);
                float bl = Sample(heightRgba, width, height, x - 1, y + 1);
                float b = Sample(heightRgba, width, height, x, y + 1);
                float br = Sample(heightRgba, width, height, x + 1, y + 1);

                float dx = ((tr + (2f * r) + br) - (tl + (2f * l) + bl)) * strength;
                float dy = ((bl + (2f * b) + br) - (tl + (2f * t) + tr)) * strength;

                float nx = -dx;
                float ny = -dy;
                float nz = 1f;
                float invLen = 1f / MathF.Sqrt((nx * nx) + (ny * ny) + (nz * nz));
                nx *= invLen;
                ny *= invLen;
                nz *= invLen;

                int p = ((y * width) + x) * 4;
                output[p] = (byte)Math.Clamp((int)MathF.Round(((nx * 0.5f) + 0.5f) * 255f), 0, 255);
                output[p + 1] = (byte)Math.Clamp((int)MathF.Round(((ny * 0.5f) + 0.5f) * 255f), 0, 255);
                output[p + 2] = (byte)Math.Clamp((int)MathF.Round(((nz * 0.5f) + 0.5f) * 255f), 0, 255);
                output[p + 3] = 255;
            }
        }

        return output;
    }

    /// <summary>
    /// Packs separate grayscale roughness, metallic and optional ambient occlusion
    /// maps into a single glTF-compatible RGBA8 texture (R = occlusion,
    /// G = roughness, B = metallic, A = 255). Each input span may be 1 byte per
    /// pixel (grayscale), 4 bytes per pixel (RGBA, reads red channel), or empty
    /// to use its constant fallback value.
    /// </summary>
    public static byte[] PackMetallicRoughness(
        int width,
        int height,
        ReadOnlySpan<byte> roughness = default,
        ReadOnlySpan<byte> metallic = default,
        ReadOnlySpan<byte> occlusion = default,
        byte defaultRoughness = 255,
        byte defaultMetallic = 0,
        byte defaultOcclusion = 255)
    {
        if (width <= 0 || height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "dimensions must be positive");
        }

        int count = width * height;
        int rStride = ValidateChannelSpan(roughness, count, nameof(roughness));
        int mStride = ValidateChannelSpan(metallic, count, nameof(metallic));
        int oStride = ValidateChannelSpan(occlusion, count, nameof(occlusion));

        byte[] output = new byte[count * 4];
        for (int i = 0; i < count; i++)
        {
            int p = i * 4;
            output[p] = oStride > 0 ? occlusion[i * oStride] : defaultOcclusion;
            output[p + 1] = rStride > 0 ? roughness[i * rStride] : defaultRoughness;
            output[p + 2] = mStride > 0 ? metallic[i * mStride] : defaultMetallic;
            output[p + 3] = 255;
        }

        return output;
    }

    private static int ValidateChannelSpan(ReadOnlySpan<byte> span, int pixelCount, string paramName)
    {
        if (span.IsEmpty)
        {
            return 0;
        }

        if (span.Length == pixelCount)
        {
            return 1;
        }

        if (span.Length == pixelCount * 4)
        {
            return 4;
        }

        throw new ArgumentException(
            $"expected {pixelCount} (grayscale) or {pixelCount * 4} (RGBA) bytes, got {span.Length}",
            paramName);
    }

    private static void ValidateRgba(ReadOnlySpan<byte> rgba, int width, int height)
    {
        if (width <= 0 || height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "dimensions must be positive");
        }

        int expected = width * height * 4;
        if (rgba.Length != expected)
        {
            throw new ArgumentException($"expected {expected} RGBA bytes, got {rgba.Length}", nameof(rgba));
        }
    }

    private static float EdgeWeight(float t, float margin)
    {
        float dist = MathF.Min(t, 1f - t);
        float u = Math.Clamp(dist / margin, 0f, 1f);
        // Smoothstep ramp from 0 at border to 1 inside the safe interior.
        return u * u * (3f - (2f * u));
    }

    private static void BoxBlurHorizontal(float[] src, float[] dst, int width, int height, int radius)
    {
        float invWindow = 1f / ((radius * 2) + 1);
        for (int y = 0; y < height; y++)
        {
            int row = y * width;
            float sum = 0f;
            for (int dx = -radius; dx <= radius; dx++)
            {
                int sx = Math.Clamp(dx, 0, width - 1);
                sum += src[row + sx];
            }

            for (int x = 0; x < width; x++)
            {
                dst[row + x] = sum * invWindow;
                int removeX = Math.Clamp(x - radius, 0, width - 1);
                int addX = Math.Clamp(x + radius + 1, 0, width - 1);
                sum += src[row + addX] - src[row + removeX];
            }
        }
    }

    private static void BoxBlurVertical(float[] src, float[] dst, int width, int height, int radius)
    {
        float invWindow = 1f / ((radius * 2) + 1);
        for (int x = 0; x < width; x++)
        {
            float sum = 0f;
            for (int dy = -radius; dy <= radius; dy++)
            {
                int sy = Math.Clamp(dy, 0, height - 1);
                sum += src[(sy * width) + x];
            }

            for (int y = 0; y < height; y++)
            {
                dst[(y * width) + x] = sum * invWindow;
                int removeY = Math.Clamp(y - radius, 0, height - 1);
                int addY = Math.Clamp(y + radius + 1, 0, height - 1);
                sum += src[(addY * width) + x] - src[(removeY * width) + x];
            }
        }
    }

    private static byte LinearToSrgbByte(float value)
    {
        float clamped = Math.Clamp(value, 0f, 1f);
        float srgb = MathHelpers.LinearToSrgb(clamped);
        return (byte)Math.Clamp((int)MathF.Round(srgb * 255f), 0, 255);
    }
}
