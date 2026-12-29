using System.Numerics;

namespace ThreeNet;

/// <summary>Spatial distribution strategy for <see cref="ProceduralInstancer"/>.</summary>
public enum ScatterDistribution
{
    /// <summary>Pure deterministic pseudo-random placement within the area.</summary>
    UniformRandom = 0,
    /// <summary>Jittered grid cells for fast, even coverage with organic randomness.</summary>
    StratifiedJitter = 1,
    /// <summary>Bridson Poisson-disk sampling guaranteeing <see cref="ProceduralScatterOptions.MinSpacing"/> between copies.</summary>
    PoissonDisk = 2,
    /// <summary>FBM noise-modulated clustering so grass, flowers and rocks form natural patches.</summary>
    Clustered = 3,
}

/// <summary>Surface height, normal and spawn density sampled at world XZ coordinates.</summary>
/// <param name="Height">World Y height of the terrain or floor.</param>
/// <param name="Normal">Unit surface normal (defaults to +Y when zero).</param>
/// <param name="Density">Spawn mask in 0..1 (0 excludes the location, e.g. on roads or water).</param>
public readonly record struct ScatterSurface(float Height, Vector3 Normal, float Density = 1f);

/// <summary>
/// Parameters controlling algorithmic placement, rotation, scale variation,
/// slope/altitude filtering and spatial chunking for procedural instancing.
/// </summary>
public struct ProceduralScatterOptions
{
    /// <summary>Deterministic RNG seed so the scattered world reproduces identically.</summary>
    public int Seed;
    /// <summary>Target number of instances to generate.</summary>
    public int Count;
    /// <summary>Minimum XZ world coordinates of the scatter region.</summary>
    public Vector2 AreaMin;
    /// <summary>Maximum XZ world coordinates of the scatter region.</summary>
    public Vector2 AreaMax;
    public ScatterDistribution Distribution;
    /// <summary>Minimum XZ distance between instances (used by <see cref="ScatterDistribution.PoissonDisk"/> and spacing rejection).</summary>
    public float MinSpacing;
    /// <summary>Minimum uniform base scale.</summary>
    public float ScaleMin;
    /// <summary>Maximum uniform base scale.</summary>
    public float ScaleMax;
    /// <summary>Additional random Y-axis stretch fraction (e.g. 0.25 varies height by ±25% independently of width).</summary>
    public float VerticalScaleVariance;
    /// <summary>Minimum yaw rotation in radians.</summary>
    public float YawMin;
    /// <summary>Maximum yaw rotation in radians.</summary>
    public float YawMax;
    /// <summary>Maximum random pitch/roll lean in radians so copies never stand identically rigid.</summary>
    public float TiltMax;
    /// <summary>How strongly instances align their up axis to the terrain normal (0 = vertical, 1 = full slope normal).</summary>
    public float AlignToNormal;
    /// <summary>Steepest surface slope allowed, in radians (default ~45 deg).</summary>
    public float MaxSlopeAngle;
    /// <summary>Lowest world Y altitude where instances may spawn.</summary>
    public float MinHeight;
    /// <summary>Highest world Y altitude where instances may spawn.</summary>
    public float MaxHeight;
    /// <summary>Vertical offset along the up axis (negative values sink roots/rocks slightly into slopes).</summary>
    public float VerticalOffset;
    /// <summary>Noise frequency for <see cref="ScatterDistribution.Clustered"/> mode.</summary>
    public float ClusterScale;
    /// <summary>Noise threshold (0..1) below which clusters thin out in <see cref="ScatterDistribution.Clustered"/> mode.</summary>
    public float ClusterThreshold;
    /// <summary>Spatial chunk columns along X for <see cref="ProceduralInstancer.PopulateChunked"/> (improves frustum culling).</summary>
    public int ChunkGridX;
    /// <summary>Spatial chunk rows along Z for <see cref="ProceduralInstancer.PopulateChunked"/>.</summary>
    public int ChunkGridZ;

    public static ProceduralScatterOptions Default => new();

    public ProceduralScatterOptions()
    {
        Seed = 1337;
        Count = 1000;
        AreaMin = new Vector2(-50f, -50f);
        AreaMax = new Vector2(50f, 50f);
        Distribution = ScatterDistribution.Clustered;
        MinSpacing = 0f;
        ScaleMin = 0.75f;
        ScaleMax = 1.35f;
        VerticalScaleVariance = 0.2f;
        YawMin = 0f;
        YawMax = MathF.Tau;
        TiltMax = 0.14f;
        AlignToNormal = 0.35f;
        MaxSlopeAngle = 0.78f;
        MinHeight = float.NegativeInfinity;
        MaxHeight = float.PositiveInfinity;
        VerticalOffset = -0.02f;
        ClusterScale = 0.06f;
        ClusterThreshold = 0.30f;
        ChunkGridX = 4;
        ChunkGridZ = 4;
    }
}

/// <summary>
/// Algorithmic generator for GPU instanced foliage, rocks, trees and props.
/// Computes varied, non-uniform transform matrices from deterministic rules
/// (Poisson-disk, clustered FBM noise, stratified jitter) and feeds them straight
/// into Three.Net's GPU instancing (<see cref="Node.SetInstances"/>) with optional
/// spatial chunking for frustum culling.
/// </summary>
public static class ProceduralInstancer
{
    /// <summary>
    /// Generates world-space instance transform matrices according to <paramref name="options"/>
    /// and an optional terrain <paramref name="surface"/> callback.
    /// </summary>
    public static Matrix4x4[] Generate(
        ProceduralScatterOptions options,
        Func<float, float, ScatterSurface>? surface = null)
    {
        int targetCount = Math.Max(0, options.Count);
        if (targetCount == 0)
        {
            return [];
        }

        Vector2 min = Vector2.Min(options.AreaMin, options.AreaMax);
        Vector2 max = Vector2.Max(options.AreaMin, options.AreaMax);
        Vector2 size = max - min;
        if (size.X <= 1e-4f || size.Y <= 1e-4f)
        {
            return [];
        }

        XorShift32 rng = new((uint)(options.Seed == 0 ? 1 : options.Seed));
        List<Vector2> candidates = options.Distribution switch
        {
            ScatterDistribution.PoissonDisk => GeneratePoisson(min, max, targetCount, options.MinSpacing, ref rng),
            ScatterDistribution.StratifiedJitter => GenerateStratified(min, max, targetCount, ref rng),
            _ => GenerateRandomCandidates(min, max, targetCount, options.Distribution == ScatterDistribution.Clustered, ref rng),
        };

        float minNormalY = MathF.Cos(Math.Clamp(options.MaxSlopeAngle, 0.01f, MathF.PI));
        float scaleMin = MathF.Max(0.001f, MathF.Min(options.ScaleMin, options.ScaleMax));
        float scaleMax = MathF.Max(scaleMin, MathF.Max(options.ScaleMin, options.ScaleMax));
        float verticalVar = Math.Clamp(options.VerticalScaleVariance, 0f, 0.9f);
        float align = Math.Clamp(options.AlignToNormal, 0f, 1f);
        float spacingSq = options.MinSpacing > 0f && options.Distribution != ScatterDistribution.PoissonDisk
            ? options.MinSpacing * options.MinSpacing
            : 0f;

        Dictionary<(int, int), List<Vector2>>? spacingGrid = spacingSq > 0f ? new() : null;
        float invCell = spacingSq > 0f ? 1f / MathF.Max(options.MinSpacing, 1e-3f) : 0f;

        List<Matrix4x4> matrices = new(Math.Min(targetCount, candidates.Count));
        foreach (Vector2 xz in candidates)
        {
            if (matrices.Count >= targetCount)
            {
                break;
            }

            if (options.Distribution == ScatterDistribution.Clustered)
            {
                float clump = Fbm2D(xz.X * options.ClusterScale, xz.Y * options.ClusterScale, options.Seed);
                if (clump < options.ClusterThreshold)
                {
                    // Soft fade near cluster borders rather than hard cutout lines.
                    float borderChance = Math.Clamp(clump / MathF.Max(options.ClusterThreshold, 1e-3f), 0f, 1f);
                    if (rng.NextFloat() > borderChance * borderChance * 0.35f)
                    {
                        continue;
                    }
                }
            }

            ScatterSurface sample = surface is not null
                ? surface(xz.X, xz.Y)
                : new ScatterSurface(0f, Vector3.UnitY, 1f);

            if (sample.Density <= 0.001f)
            {
                continue;
            }

            if (sample.Density < 0.999f && rng.NextFloat() > sample.Density)
            {
                continue;
            }

            if (sample.Height < options.MinHeight || sample.Height > options.MaxHeight)
            {
                continue;
            }

            Vector3 normal = sample.Normal.LengthSquared() > 1e-6f
                ? Vector3.Normalize(sample.Normal)
                : Vector3.UnitY;
            if (normal.Y < minNormalY)
            {
                continue;
            }

            if (spacingGrid is not null && IsTooClose(spacingGrid, xz, spacingSq, invCell))
            {
                continue;
            }

            if (spacingGrid is not null)
            {
                AddToGrid(spacingGrid, xz, invCell);
            }

            Vector3 up = align > 0.001f
                ? Vector3.Normalize(Vector3.Lerp(Vector3.UnitY, normal, align))
                : Vector3.UnitY;

            Quaternion alignRot = FromToRotation(Vector3.UnitY, up);
            float yaw = options.YawMin + (rng.NextFloat() * (options.YawMax - options.YawMin));
            float tiltX = (rng.NextFloat() * 2f - 1f) * options.TiltMax;
            float tiltZ = (rng.NextFloat() * 2f - 1f) * options.TiltMax;
            Quaternion rotation = Quaternion.Normalize(
                alignRot
                * Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw)
                * Quaternion.CreateFromAxisAngle(Vector3.UnitX, tiltX)
                * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, tiltZ));

            float baseScale = scaleMin + (rng.NextFloat() * (scaleMax - scaleMin));
            float yMul = 1f + ((rng.NextFloat() * 2f - 1f) * verticalVar);
            Vector3 scale = new(baseScale, MathF.Max(0.01f, baseScale * yMul), baseScale);
            Vector3 position = new Vector3(xz.X, sample.Height, xz.Y) + (up * options.VerticalOffset);

            // Standard TRS matrix in System.Numerics row-vector convention (matches Node.SetInstances).
            Matrix4x4 matrix = Matrix4x4.CreateScale(scale)
                * Matrix4x4.CreateFromQuaternion(rotation)
                * Matrix4x4.CreateTranslation(position);
            matrices.Add(matrix);
        }

        return [.. matrices];
    }

    /// <summary>
    /// Populates a single existing <paramref name="target"/> node with procedurally
    /// generated GPU instances. Returns how many instances were placed.
    /// </summary>
    public static int Populate(
        Node target,
        ProceduralScatterOptions options,
        Func<float, float, ScatterSurface>? surface = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        Matrix4x4[] matrices = Generate(options, surface);
        target.SetInstances(matrices);
        return matrices.Length;
    }

    /// <summary>
    /// Scatters instances across <paramref name="options"/> and splits them into
    /// a <c>ChunkGridX × ChunkGridZ</c> grid of instanced mesh nodes so Three.Net's
    /// frustum culling skips off-screen sectors automatically.
    /// </summary>
    public static IReadOnlyList<Node> PopulateChunked(
        Scene scene,
        Geometry geometry,
        Material material,
        ProceduralScatterOptions options,
        Func<float, float, ScatterSurface>? surface = null,
        Node? parent = null,
        string namePrefix = "scatter",
        bool castShadow = true,
        bool receiveShadow = true,
        IReadOnlyList<(Geometry? Geometry, float Distance)>? lods = null)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(geometry);
        ArgumentNullException.ThrowIfNull(material);

        Matrix4x4[] matrices = Generate(options, surface);
        if (matrices.Length == 0)
        {
            return [];
        }

        int gx = Math.Max(1, options.ChunkGridX);
        int gz = Math.Max(1, options.ChunkGridZ);
        if (gx == 1 && gz == 1)
        {
            Node single = CreateInstancedNode(scene, geometry, material, matrices, parent, namePrefix, castShadow, receiveShadow, lods);
            return [single];
        }

        Vector2 min = Vector2.Min(options.AreaMin, options.AreaMax);
        Vector2 max = Vector2.Max(options.AreaMin, options.AreaMax);
        Vector2 span = Vector2.Max(max - min, new Vector2(1e-3f));

        List<Matrix4x4>[] buckets = new List<Matrix4x4>[gx * gz];
        for (int i = 0; i < matrices.Length; i++)
        {
            Vector3 p = matrices[i].Translation;
            int cx = Math.Clamp((int)(((p.X - min.X) / span.X) * gx), 0, gx - 1);
            int cz = Math.Clamp((int)(((p.Z - min.Y) / span.Y) * gz), 0, gz - 1);
            int idx = (cz * gx) + cx;
            buckets[idx] ??= [];
            buckets[idx].Add(matrices[i]);
        }

        List<Node> nodes = [];
        for (int i = 0; i < buckets.Length; i++)
        {
            if (buckets[i] is not { Count: > 0 } chunk)
            {
                continue;
            }

            nodes.Add(CreateInstancedNode(
                scene,
                geometry,
                material,
                chunk.ToArray(),
                parent,
                $"{namePrefix}-{i}",
                castShadow,
                receiveShadow,
                lods));
        }

        return nodes;
    }

    private static Node CreateInstancedNode(
        Scene scene,
        Geometry geometry,
        Material material,
        ReadOnlySpan<Matrix4x4> matrices,
        Node? parent,
        string name,
        bool castShadow,
        bool receiveShadow,
        IReadOnlyList<(Geometry? Geometry, float Distance)>? lods)
    {
        Node node = scene.AddMesh(geometry, material, parent, name);
        node.CastShadow = castShadow;
        node.ReceiveShadow = receiveShadow;
        if (lods is { Count: > 0 })
        {
            node.SetLevelsOfDetail([.. lods]);
        }

        node.SetInstances(matrices);
        return node;
    }

    private static List<Vector2> GenerateRandomCandidates(
        Vector2 min,
        Vector2 max,
        int targetCount,
        bool clustered,
        ref XorShift32 rng)
    {
        // Oversample so density/slope/cluster filters still reach close to targetCount.
        int attempts = Math.Min(targetCount * (clustered ? 5 : 3), 250_000);
        List<Vector2> list = new(attempts);
        Vector2 span = max - min;
        for (int i = 0; i < attempts; i++)
        {
            list.Add(new Vector2(
                min.X + (rng.NextFloat() * span.X),
                min.Y + (rng.NextFloat() * span.Y)));
        }

        return list;
    }

    private static List<Vector2> GenerateStratified(
        Vector2 min,
        Vector2 max,
        int targetCount,
        ref XorShift32 rng)
    {
        Vector2 span = max - min;
        float aspect = span.X / MathF.Max(span.Y, 1e-4f);
        // Slightly oversample grid to account for masked-out areas (roads/water).
        int oversampled = Math.Min((int)(targetCount * 1.45f), 200_000);
        int cols = Math.Max(1, (int)MathF.Ceiling(MathF.Sqrt(oversampled * aspect)));
        int rows = Math.Max(1, (int)MathF.Ceiling(oversampled / (float)cols));
        float cellW = span.X / cols;
        float cellH = span.Y / rows;

        List<Vector2> list = new(cols * rows);
        for (int r = 0; r < rows; r++)
        {
            for (int c = 0; c < cols; c++)
            {
                list.Add(new Vector2(
                    min.X + ((c + rng.NextFloat()) * cellW),
                    min.Y + ((r + rng.NextFloat()) * cellH)));
            }
        }

        // Fisher-Yates shuffle so early termination spreads evenly across the whole area.
        for (int i = list.Count - 1; i > 0; i--)
        {
            int j = (int)(rng.NextUInt() % (uint)(i + 1));
            (list[i], list[j]) = (list[j], list[i]);
        }

        return list;
    }

    /// <summary>Bridson's O(N) fast Poisson-disk sampling in 2D.</summary>
    private static List<Vector2> GeneratePoisson(
        Vector2 min,
        Vector2 max,
        int targetCount,
        float requestedSpacing,
        ref XorShift32 rng)
    {
        Vector2 span = max - min;
        float area = span.X * span.Y;
        float spacing = requestedSpacing > 1e-3f
            ? requestedSpacing
            : MathF.Max(0.15f, MathF.Sqrt(area / MathF.Max(targetCount * 1.5f, 1f)) * 0.75f);
        float spacingSq = spacing * spacing;
        float cellSize = spacing / MathF.Sqrt(2f);
        int gridW = Math.Max(1, (int)MathF.Ceiling(span.X / cellSize));
        int gridH = Math.Max(1, (int)MathF.Ceiling(span.Y / cellSize));
        int[] grid = new int[gridW * gridH];
        Array.Fill(grid, -1);

        int maxPoints = Math.Min(targetCount * 3, 120_000);
        List<Vector2> points = new(Math.Min(maxPoints, 16_384));
        List<int> active = new(1024);

        Vector2 first = new(min.X + (rng.NextFloat() * span.X), min.Y + (rng.NextFloat() * span.Y));
        points.Add(first);
        active.Add(0);
        grid[(Math.Clamp((int)((first.Y - min.Y) / cellSize), 0, gridH - 1) * gridW)
            + Math.Clamp((int)((first.X - min.X) / cellSize), 0, gridW - 1)] = 0;

        const int k = 18;
        while (active.Count > 0 && points.Count < maxPoints)
        {
            int activeIdx = (int)(rng.NextUInt() % (uint)active.Count);
            Vector2 origin = points[active[activeIdx]];
            bool placed = false;

            for (int attempt = 0; attempt < k; attempt++)
            {
                float angle = rng.NextFloat() * MathF.Tau;
                float radius = spacing * (1f + rng.NextFloat());
                Vector2 candidate = origin + new Vector2(MathF.Cos(angle) * radius, MathF.Sin(angle) * radius);
                if (candidate.X < min.X || candidate.X > max.X || candidate.Y < min.Y || candidate.Y > max.Y)
                {
                    continue;
                }

                int cx = Math.Clamp((int)((candidate.X - min.X) / cellSize), 0, gridW - 1);
                int cz = Math.Clamp((int)((candidate.Y - min.Y) / cellSize), 0, gridH - 1);
                bool ok = true;
                for (int dz = -2; dz <= 2 && ok; dz++)
                {
                    int nz = cz + dz;
                    if (nz < 0 || nz >= gridH)
                    {
                        continue;
                    }

                    for (int dx = -2; dx <= 2; dx++)
                    {
                        int nx = cx + dx;
                        if (nx < 0 || nx >= gridW)
                        {
                            continue;
                        }

                        int existing = grid[(nz * gridW) + nx];
                        if (existing >= 0 && Vector2.DistanceSquared(candidate, points[existing]) < spacingSq)
                        {
                            ok = false;
                            break;
                        }
                    }
                }

                if (ok)
                {
                    int newIdx = points.Count;
                    points.Add(candidate);
                    active.Add(newIdx);
                    grid[(cz * gridW) + cx] = newIdx;
                    placed = true;
                    break;
                }
            }

            if (!placed)
            {
                active[activeIdx] = active[^1];
                active.RemoveAt(active.Count - 1);
            }
        }

        return points;
    }

    private static bool IsTooClose(
        Dictionary<(int, int), List<Vector2>> grid,
        Vector2 p,
        float spacingSq,
        float invCell)
    {
        int cx = (int)MathF.Floor(p.X * invCell);
        int cz = (int)MathF.Floor(p.Y * invCell);
        for (int dz = -1; dz <= 1; dz++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                if (!grid.TryGetValue((cx + dx, cz + dz), out List<Vector2>? cell))
                {
                    continue;
                }

                foreach (Vector2 other in cell)
                {
                    if (Vector2.DistanceSquared(p, other) < spacingSq)
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private static void AddToGrid(Dictionary<(int, int), List<Vector2>> grid, Vector2 p, float invCell)
    {
        (int, int) key = ((int)MathF.Floor(p.X * invCell), (int)MathF.Floor(p.Y * invCell));
        if (!grid.TryGetValue(key, out List<Vector2>? cell))
        {
            cell = [];
            grid[key] = cell;
        }

        cell.Add(p);
    }

    private static Quaternion FromToRotation(Vector3 from, Vector3 to)
    {
        float dot = Math.Clamp(Vector3.Dot(from, to), -1f, 1f);
        if (dot > 0.9999f)
        {
            return Quaternion.Identity;
        }

        if (dot < -0.9999f)
        {
            return Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI);
        }

        Vector3 axis = Vector3.Normalize(Vector3.Cross(from, to));
        return Quaternion.CreateFromAxisAngle(axis, MathF.Acos(dot));
    }

    private static float Fbm2D(float x, float z, int seed)
    {
        float sum = 0f;
        float amp = 0.5f;
        float freq = 1f;
        float norm = 0f;
        for (int o = 0; o < 3; o++)
        {
            sum += ValueNoise2D(x * freq, z * freq, seed + (o * 97)) * amp;
            norm += amp;
            amp *= 0.5f;
            freq *= 2.03f;
        }

        return sum / norm;
    }

    private static float ValueNoise2D(float x, float z, int seed)
    {
        int x0 = (int)MathF.Floor(x);
        int z0 = (int)MathF.Floor(z);
        float fx = x - x0;
        float fz = z - z0;
        float ux = fx * fx * (3f - (2f * fx));
        float uz = fz * fz * (3f - (2f * fz));

        float a = Hash2D(x0, z0, seed);
        float b = Hash2D(x0 + 1, z0, seed);
        float c = Hash2D(x0, z0 + 1, seed);
        float d = Hash2D(x0 + 1, z0 + 1, seed);
        return float.Lerp(float.Lerp(a, b, ux), float.Lerp(c, d, ux), uz);
    }

    private static float Hash2D(int x, int z, int seed)
    {
        uint h = (uint)x * 374761393u + (uint)z * 668265263u + (uint)seed * 1442695041u;
        h = (h ^ (h >> 13)) * 1274126177u;
        return (h ^ (h >> 16)) / (float)uint.MaxValue;
    }

    private struct XorShift32(uint state)
    {
        private uint _state = state == 0 ? 0x6D2B79F5u : state;

        public uint NextUInt()
        {
            uint x = _state;
            x ^= x << 13;
            x ^= x >> 17;
            x ^= x << 5;
            _state = x;
            return x;
        }

        public float NextFloat() => (NextUInt() >> 8) * (1f / 16_777_216f);
    }
}
