using System.Numerics;
using Blitz.Net.Mathematics;

namespace Blitz.Net.Graphics.Lighting;

/// <summary>
/// Deferred 2D lighting. Draw the scene unlit, then call <see cref="Apply"/>: it accumulates every light
/// into a low-resolution HDR light map (float RGB, values may exceed 1), and multiplies the framebuffer by
/// it with bilinear upsampling.
///
/// Shadows use a 1D angular shadow map per light: each angle bin stores the distance to the nearest
/// occluder segment, so a pixel is lit when it is nearer than that distance. Sampling neighbouring bins
/// gives soft penumbrae. Cost is O(occluders × bins + lit pixels), independent of scene complexity.
/// </summary>
public sealed class LightingSystem
{
    public List<Light2D> Lights { get; } = [];
    public List<Occluder> Occluders { get; } = [];

    /// <summary>Light that reaches every pixel. Black means only lights illuminate the scene.</summary>
    public Color Ambient { get; set; } = new(40, 40, 60);
    public float AmbientIntensity { get; set; } = 1f;

    /// <summary>Light map resolution divisor. 2 means half resolution (a quarter of the pixels).</summary>
    public int Downscale { get; set; } = 2;

    /// <summary>Angular resolution of shadow maps.</summary>
    public int ShadowBins { get; set; } = 720;

    /// <summary>Penumbra width in bins; 0 gives hard shadows.</summary>
    public int ShadowSoftness { get; set; } = 3;

    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Optional renderer for the light map (for example the GPU lighting of Blitz.Net.Gpu). When it returns
    /// false, or is null, the CPU path below lights the target.
    /// </summary>
    public ILightingBackend? Backend { get; set; }

    /// <summary>Ambient plus all enabled directional lights, as linear multipliers (1 = unchanged).</summary>
    public Vector3 ResolveAmbient()
    {
        float ar = Ambient.R / 255f * AmbientIntensity, ag = Ambient.G / 255f * AmbientIntensity, ab = Ambient.B / 255f * AmbientIntensity;
        foreach (var l in Lights)
            if (l is DirectionalLight2D { Enabled: true } d)
            {
                ar += d.Color.R / 255f * d.Intensity; ag += d.Color.G / 255f * d.Intensity; ab += d.Color.B / 255f * d.Intensity;
            }
        return new Vector3(ar, ag, ab);
    }

    /// <summary>
    /// Resolves the visible point and spot lights exactly as <see cref="Apply"/> sees them (screen position and
    /// radius, flicker applied), so another renderer draws the same light map. Writes up to
    /// <paramref name="destination"/>.Length lights and returns how many there are in total (allocation-free).
    /// </summary>
    public int GatherLights(Camera2D camera, Span<ResolvedLight> destination)
    {
        Matrix3x2 view = camera.GetViewMatrix();
        float zoom = camera.Zoom;
        Rect visible = camera.VisibleBounds;
        int n = 0;
        foreach (var l in Lights)
        {
            if (!l.Enabled || l is DirectionalLight2D) continue;
            float radius = l switch { PointLight2D p => p.Radius, SpotLight2D s => s.Radius, _ => 0 };
            if (!Rect.FromCenter(l.Position, new Vector2(radius * 2)).Intersects(visible)) continue;
            if (n < destination.Length)
            {
                float flicker = l is PointLight2D pl ? pl.FlickerValue : 1f;
                var spot = l as SpotLight2D;
                destination[n] = new ResolvedLight
                {
                    IsSpot = spot != null,
                    WorldPosition = l.Position,
                    WorldRadius = radius,
                    ScreenPosition = Vector2.Transform(l.Position, view),
                    ScreenRadius = radius * zoom,
                    Color = new Vector3(l.Color.R / 255f, l.Color.G / 255f, l.Color.B / 255f) * (l.Intensity * flicker),
                    Falloff = l is PointLight2D pf ? pf.Falloff : spot!.Falloff,
                    Direction = spot?.Direction ?? 0f,
                    HalfCone = spot != null ? spot.ConeAngle * 0.5f : 0f,
                    EdgeSoftness = spot?.EdgeSoftness ?? 0f,
                    CastsShadows = l.CastShadows && Occluders.Count > 0,
                };
            }
            n++;
        }
        return n;
    }

    private float[] _map = [];
    private int _mw, _mh;
    private float _time;
    private FastRandom _rng = new(99);

    public void AddRectOccluder(Rect r)
    {
        Occluders.Add(new Occluder(new(r.X, r.Y), new(r.Right, r.Y)));
        Occluders.Add(new Occluder(new(r.Right, r.Y), new(r.Right, r.Bottom)));
        Occluders.Add(new Occluder(new(r.Right, r.Bottom), new(r.X, r.Bottom)));
        Occluders.Add(new Occluder(new(r.X, r.Bottom), new(r.X, r.Y)));
    }

    public void AddPolygonOccluder(ReadOnlySpan<Vector2> points)
    {
        for (int i = 0; i < points.Length; i++) Occluders.Add(new Occluder(points[i], points[(i + 1) % points.Length]));
    }

    /// <summary>Animates light flicker. Call once per frame.</summary>
    public void Update(float dt)
    {
        _time += dt;
        foreach (var l in Lights)
            if (l is PointLight2D { Flicker: > 0 } p)
                p.FlickerValue = MathB.Damp(p.FlickerValue, 1f - p.Flicker * _rng.NextFloat(), 18f, dt);
    }

    /// <summary>Lights the target in place. <paramref name="camera"/> maps world to screen.</summary>
    public void Apply(Texture2D target, Camera2D camera)
    {
        if (!Enabled) return;
        if (Backend is { } backend && backend.Apply(this, target, camera)) { target.MarkDirty(); return; }
        int ds = Math.Max(1, Downscale);
        int mw = (target.Width + ds - 1) / ds + 1, mh = (target.Height + ds - 1) / ds + 1;
        if (_map.Length != mw * mh * 3) _map = new float[mw * mh * 3];
        _mw = mw; _mh = mh;

        // Ambient (+ directional lights, which are global).
        float ar = Ambient.R / 255f * AmbientIntensity, ag = Ambient.G / 255f * AmbientIntensity, ab = Ambient.B / 255f * AmbientIntensity;
        foreach (var l in Lights)
            if (l is DirectionalLight2D { Enabled: true } d)
            {
                ar += d.Color.R / 255f * d.Intensity; ag += d.Color.G / 255f * d.Intensity; ab += d.Color.B / 255f * d.Intensity;
            }
        for (int i = 0; i < mw * mh; i++) { _map[i * 3] = ar; _map[i * 3 + 1] = ag; _map[i * 3 + 2] = ab; }

        Matrix3x2 view = camera.GetViewMatrix();
        float zoom = camera.Zoom;
        Rect visible = camera.VisibleBounds;

        // Each light writes only to its own rows' region but lights overlap, so parallelise over rows instead.
        var active = new List<(Light2D light, float[]? shadow, Vector2 screen, float radius)>(Lights.Count);
        foreach (var l in Lights)
        {
            if (!l.Enabled || l is DirectionalLight2D) continue;
            float radius = l switch { PointLight2D p => p.Radius, SpotLight2D s => s.Radius, _ => 0 };
            if (!Rect.FromCenter(l.Position, new Vector2(radius * 2)).Intersects(visible)) continue;
            float[]? shadow = l.CastShadows && Occluders.Count > 0 ? BuildShadowMap(l.Position, radius) : null;
            active.Add((l, shadow, Vector2.Transform(l.Position, view), radius * zoom));
        }

        Jobs.JobScheduler.For(0, mh, my =>
        {
            int rowBase = my * mw * 3;
            for (int li = 0; li < active.Count; li++)
            {
                var (light, shadow, sp, sr) = active[li];
                float y = my * ds;
                if (y < sp.Y - sr || y > sp.Y + sr) continue;
                float dy = y - sp.Y;
                float halfW = MathF.Sqrt(MathF.Max(0, sr * sr - dy * dy));
                int x0 = Math.Max(0, (int)((sp.X - halfW) / ds)), x1 = Math.Min(mw - 1, (int)((sp.X + halfW) / ds) + 1);
                float cr = light.Color.R / 255f * light.Intensity, cg = light.Color.G / 255f * light.Intensity, cb = light.Color.B / 255f * light.Intensity;
                if (light is PointLight2D pl) { cr *= pl.FlickerValue; cg *= pl.FlickerValue; cb *= pl.FlickerValue; }
                for (int mx = x0; mx <= x1; mx++)
                {
                    float dx = mx * ds - sp.X;
                    float distScreen = MathF.Sqrt(dx * dx + dy * dy);
                    if (distScreen >= sr) continue;
                    float t = distScreen / sr;
                    float k;
                    if (light is SpotLight2D spot)
                    {
                        float ang = MathB.WrapAngle(MathF.Atan2(dy, dx) - spot.Direction + camera.Rotation);
                        float half = spot.ConeAngle * 0.5f;
                        float a = MathF.Abs(ang);
                        if (a > half) continue;
                        float edge = Math.Clamp((half - a) / MathF.Max(1e-4f, half * spot.EdgeSoftness), 0f, 1f);
                        k = MathF.Pow(1f - t, spot.Falloff) * edge;
                    }
                    else k = MathF.Pow(1f - t, ((PointLight2D)light).Falloff);
                    if (shadow != null) k *= ShadowFactor(shadow, MathF.Atan2(dy, dx) + camera.Rotation, distScreen / zoom);
                    if (k <= 0.001f) continue;
                    int o = rowBase + mx * 3;
                    _map[o] += cr * k; _map[o + 1] += cg * k; _map[o + 2] += cb * k;
                }
            }
        });

        Composite(target, ds);
    }

    private float[] BuildShadowMap(Vector2 origin, float radius)
    {
        int bins = ShadowBins;
        var map = new float[bins];
        Array.Fill(map, radius * 2);
        float binSize = MathB.Tau / bins;
        foreach (var occ in Occluders)
        {
            Vector2 a = occ.A - origin, b = occ.B - origin;
            // Skip segments entirely out of range.
            if (DistanceToSegment(a, b) > radius) continue;
            float angA = MathF.Atan2(a.Y, a.X), angB = MathF.Atan2(b.Y, b.X);
            float span = MathB.WrapAngle(angB - angA);
            float start = span >= 0 ? angA : angB;
            int binStart = (int)MathF.Floor((start + MathF.PI) / binSize);
            int count = (int)MathF.Ceiling(MathF.Abs(span) / binSize) + 1;
            Vector2 e = b - a;
            for (int i = 0; i <= count; i++)
            {
                int bin = MathB.PositiveMod(binStart + i, bins);
                float ang = -MathF.PI + (bin + 0.5f) * binSize;
                Vector2 dir = new(MathF.Cos(ang), MathF.Sin(ang));
                // Ray-segment intersection: t * dir = a + s * e.
                float denom = MathB.Cross(dir, e);
                if (MathF.Abs(denom) < 1e-8f) continue;
                float t = MathB.Cross(a, e) / denom;
                float s = MathB.Cross(a, dir) / denom;
                if (t > 0 && s >= -0.001f && s <= 1.001f && t < map[bin]) map[bin] = t;
            }
        }
        return map;
    }

    private float ShadowFactor(float[] map, float angle, float dist)
    {
        int bins = map.Length;
        float f = (MathB.WrapAngle(angle) + MathF.PI) / MathB.Tau * bins;
        int bin = (int)f;
        int soft = ShadowSoftness;
        if (soft == 0) return dist <= map[MathB.PositiveMod(bin, bins)] ? 1f : 0f;
        float lit = 0;
        for (int i = -soft; i <= soft; i++)
            if (dist <= map[MathB.PositiveMod(bin + i, bins)] + 2f) lit++;
        return lit / (soft * 2 + 1);
    }

    private static float DistanceToSegment(Vector2 a, Vector2 b)
    {
        Vector2 ab = b - a;
        float t = Math.Clamp(-Vector2.Dot(a, ab) / MathF.Max(1e-8f, ab.LengthSquared()), 0f, 1f);
        return (a + ab * t).Length();
    }

    private void Composite(Texture2D target, int ds)
    {
        int w = target.Width, mw = _mw;
        float inv = 1f / ds;
        Jobs.JobScheduler.For(0, target.Height, y =>
        {
            float fy = y * inv;
            int my = Math.Min((int)fy, _mh - 2);
            float ty = fy - my;
            var row = target.GetRow(y);
            for (int x = 0; x < w; x++)
            {
                float fx = x * inv;
                int mx = Math.Min((int)fx, mw - 2);
                float tx = fx - mx;
                int i00 = (my * mw + mx) * 3, i10 = i00 + 3, i01 = i00 + mw * 3, i11 = i01 + 3;
                float w00 = (1 - tx) * (1 - ty), w10 = tx * (1 - ty), w01 = (1 - tx) * ty, w11 = tx * ty;
                float lr = _map[i00] * w00 + _map[i10] * w10 + _map[i01] * w01 + _map[i11] * w11;
                float lg = _map[i00 + 1] * w00 + _map[i10 + 1] * w10 + _map[i01 + 1] * w01 + _map[i11 + 1] * w11;
                float lb = _map[i00 + 2] * w00 + _map[i10 + 2] * w10 + _map[i01 + 2] * w01 + _map[i11 + 2] * w11;
                uint p = row[x];
                uint r = (uint)MathF.Min(255f, (p & 0xFF) * lr);
                uint g = (uint)MathF.Min(255f, ((p >> 8) & 0xFF) * lg);
                uint b = (uint)MathF.Min(255f, ((p >> 16) & 0xFF) * lb);
                row[x] = r | g << 8 | b << 16 | (p & 0xFF000000u);
            }
        });
        target.MarkDirty();
    }
}

/// <summary>
/// Renders a <see cref="LightingSystem"/>'s light map somewhere other than the CPU (see
/// <see cref="LightingSystem.Backend"/>). Use <see cref="LightingSystem.ResolveAmbient"/>,
/// <see cref="LightingSystem.GatherLights"/> and <see cref="LightingSystem.Occluders"/> to read the same data.
/// </summary>
public interface ILightingBackend
{
    /// <summary>Lights <paramref name="target"/> in place. Return false to let the CPU path do it.</summary>
    bool Apply(LightingSystem lighting, Texture2D target, Camera2D camera);
}

/// <summary>A point or spot light resolved for one frame by <see cref="LightingSystem.GatherLights"/>.</summary>
public struct ResolvedLight
{
    public bool IsSpot;
    public bool CastsShadows;
    public Vector2 WorldPosition;
    public float WorldRadius;
    public Vector2 ScreenPosition;
    public float ScreenRadius;
    /// <summary>Linear color with intensity and flicker applied.</summary>
    public Vector3 Color;
    public float Falloff;
    /// <summary>Spot direction in world radians (the camera rotation is applied by the shader, as on the CPU).</summary>
    public float Direction;
    public float HalfCone;
    public float EdgeSoftness;
}
